"""Widen a trained commander network (hidden_units N → k·N) WITHOUT losing what it learned (08.10).

THE PROBLEM. `network_settings.hidden_units` fixes the shape of every hidden weight matrix. Changing it in the config
makes the saved checkpoint unloadable — and ML-Agents does not fail loudly: `TorchModelSaver._load_model` loads with
`strict=False`, catches the size-mismatch RuntimeError, logs "Failed to load for module …. Initializing" and trains
from RANDOM weights. So a widened run must start from a checkpoint whose every tensor already has the new shape.

THE METHOD — function-preserving widening (Net2WiderNet, Chen et al. 2016):
  • every hidden unit j of the old network becomes k units in the new one, at positions k·j … k·j+k−1
    (INTERLEAVED, not appended — see the attention note); their incoming weights and biases are COPIED,
    so each copy computes exactly the old unit's activation;
  • every layer that READS a widened vector splits each old input column over its k copies with weights that sum
    to the original (1/k each plus a small random ± that cancels within the group), so it computes exactly the
    same pre-activation. The random split breaks the symmetry between copies — with an even split they would get
    identical gradients forever and the extra width would never be used;
  • element-wise activations (Swish) and ML-Agents' parameter-free LayerNorm see the old values repeated k times:
    the mean and the variance are unchanged, so they are exact too;
  • multi-head attention (POCA critic, 4 heads) divides q·k by √(embedding_size), not by √(head_size). Interleaving
    keeps old head h inside new head h; each head's dot product then sums k copies (× k) and the divisor grows by
    √k, so the scores would grow by √k. The query projection is scaled by 1/√k to cancel it exactly.
  The widened network therefore makes the SAME decisions and value estimates as the trained one on its first step
  (verified to float precision by `verify`), and training can then use the new width.

WHAT CHANGES WIDTH. Only modules sized by hidden_units: the actor body (2 layers) and the 4 action heads; in the
POCA critic the two entity encoders, the agent self-attention block, the 2-layer body and the value head (whose last
input, the agent count, is not a hidden unit and is carried over unchanged). The observation encoders (entity
attention over armies/zones, fixed 128 wide by ML-Agents) are untouched.

WHAT IS DROPPED. The Adam optimizer state (moments of 256-wide tensors). ML-Agents starts a fresh optimizer when the
key is absent; the first updates are therefore slightly less smoothed, nothing learned is lost.

UNDO. The source checkpoint is never modified. A run at the old width resumes from it with
`train --from-checkpoint RUN@STEP` (a run without a widening keeps the config's hidden_units).
"""
from __future__ import annotations

import math
from pathlib import Path

import torch

# Largest output difference (action probability or value) that still counts as "the same network". Float32 noise
# is ~1e-7; a real mistake (e.g. no query scaling) shows up as ~1e-2.
TOLERANCE = 1e-4

# Tensors to widen, by name. "out": rows are hidden units (copy); "in": columns read hidden units (split);
# "in_keep_last": like "in", but the last column is not a hidden unit (value head: agent count) and is copied as is.
ACTOR_RULES = [
    ("network_body._body_endoder.seq_layers.0.", {"out"}),
    ("network_body._body_endoder.seq_layers.2.", {"in", "out"}),
    ("action_model._discrete_distribution.branches.", {"in"}),
]
CRITIC_RULES = [
    ("network_body.obs_encoder.self_ent_encoder.seq_layers.0.", {"out"}),
    ("network_body.obs_action_encoder.self_ent_encoder.seq_layers.0.", {"out"}),
    ("network_body.self_attn.fc_q.", {"in", "out", "q_scale"}),
    ("network_body.self_attn.fc_k.", {"in", "out"}),
    ("network_body.self_attn.fc_v.", {"in", "out"}),
    ("network_body.self_attn.fc_out.", {"in", "out"}),
    ("network_body.linear_encoder.seq_layers.0.", {"in", "out"}),
    ("network_body.linear_encoder.seq_layers.2.", {"in", "out"}),
    ("value_heads.value_heads.", {"in_keep_last"}),
]


def _split_weights(old: int, k: int, gen: torch.Generator, noise: float) -> torch.Tensor:
    """(old, k) shares per old input: 1/k ± noise, each row summing to exactly 1."""
    s = torch.full((old, k), 1.0 / k, dtype=torch.float64)
    if noise > 0 and k > 1:
        r = (torch.rand((old, k), generator=gen, dtype=torch.float64) - 0.5) * 2 * noise
        s += r - r.mean(dim=1, keepdim=True)          # zero-sum per row: the total stays 1
    return s


def _widen_tensor(name: str, t: torch.Tensor, rules: set, old: int, k: int, gen, noise: float) -> torch.Tensor:
    new = old * k
    is_weight = name.endswith("weight")
    x = t.detach().to(torch.float64)
    if "out" in rules:                                  # rows (dim 0) are hidden units → repeat each k times
        assert x.shape[0] == old, f"{name}: expected {old} rows, got {tuple(x.shape)}"
        x = x.repeat_interleave(k, dim=0)
        if "q_scale" in rules:
            x = x / math.sqrt(k)
    if is_weight and ("in" in rules or "in_keep_last" in rules):
        keep_last = "in_keep_last" in rules
        n_in = x.shape[1] - (1 if keep_last else 0)
        assert n_in == old, f"{name}: expected {old} hidden input columns, got {x.shape[1]}"
        hidden = x[:, :old]
        shares = _split_weights(old, k, gen, noise)                         # (old, k)
        widened = (hidden.unsqueeze(2) * shares.unsqueeze(0)).reshape(x.shape[0], new)   # column j → k·j…k·j+k−1
        x = torch.cat([widened, x[:, old:]], dim=1) if keep_last else widened
    return x.to(t.dtype)


def widen_state(state: dict, rules: list, old: int, k: int, gen, noise: float) -> tuple[dict, list[str]]:
    out, touched = {}, []
    for name, t in state.items():
        rule = next((r for prefix, r in rules if name.startswith(prefix)), None)
        if rule is None or not torch.is_tensor(t):
            out[name] = t
            continue
        out[name] = _widen_tensor(name, t, rule, old, k, gen, noise)
        touched.append(f"{name}: {tuple(t.shape)} → {tuple(out[name].shape)}")
    return out, touched


def widen_checkpoint(src: Path, dst: Path, old: int, new: int, seed: int = 20261009, noise: float = 0.1) -> list[str]:
    """Write a widened copy of the ML-Agents checkpoint `src` to `dst`. `src` is only read."""
    if new % old:
        raise ValueError(f"new width {new} must be a multiple of {old}")
    k = new // old
    ck = torch.load(src, map_location="cpu", weights_only=False)
    gen = torch.Generator().manual_seed(seed)
    out = dict(ck)
    out["Policy"], a = widen_state(ck["Policy"], ACTOR_RULES, old, k, gen, noise)
    out["Optimizer:critic"], c = widen_state(ck["Optimizer:critic"], CRITIC_RULES, old, k, gen, noise)
    out.pop("Optimizer:adam", None)                     # 256-shaped Adam moments; a fresh optimizer starts instead
    # Every remaining tensor that still has a dimension == old would be a module this script does not know about.
    for mod in ("Policy", "Optimizer:critic"):
        for n, t in out[mod].items():
            if torch.is_tensor(t) and old in t.shape and old != 128:
                raise RuntimeError(f"{mod}.{n} still has width {old} {tuple(t.shape)} — unknown module, refusing.")
    dst.parent.mkdir(parents=True, exist_ok=True)
    torch.save(out, dst)
    return a + c


# ------------------------------------------------------------------ verification against real ML-Agents modules

def _build(spec, hidden: int):
    from mlagents.trainers.settings import NetworkSettings
    from mlagents.trainers.torch_entities.networks import SimpleActor
    from mlagents.trainers.poca.optimizer_torch import TorchPOCAOptimizer
    ns = NetworkSettings(normalize=False, hidden_units=hidden, num_layers=2)
    actor = SimpleActor(spec.observation_specs, ns, spec.action_spec)
    critic = TorchPOCAOptimizer.POCAValueNetwork(["extrinsic"], spec.observation_specs, ns, spec.action_spec)
    return actor, critic


def _load_strict(module, state: dict) -> None:
    module.load_state_dict({k: v for k, v in state.items()}, strict=True)


def verify(src: Path, dst: Path, demo_file: Path, old: int, new: int, samples: int = 256) -> dict:
    """Load both checkpoints into the REAL ML-Agents actor and POCA critic with strict=True (any shape mismatch
    raises) and compare their outputs on recorded observations. Returns the largest differences."""
    from mlagents.trainers.demo_loader import demo_to_buffer
    from mlagents.trainers.trajectory import ObsUtil
    from mlagents.trainers.torch_entities.utils import ModelUtils
    from mlagents.trainers.torch_entities.agent_action import AgentAction

    spec, buf = demo_to_buffer(str(demo_file), sequence_length=1)
    n = min(samples, buf.num_experiences)
    obs = [ModelUtils.list_to_tensor(buf[ObsUtil.get_name_at(i)][:n]) for i in range(len(spec.observation_specs))]

    a_old, c_old = _build(spec, old)
    a_new, c_new = _build(spec, new)
    s, d = torch.load(src, map_location="cpu", weights_only=False), torch.load(dst, map_location="cpu", weights_only=False)
    _load_strict(a_old, s["Policy"]); _load_strict(a_new, d["Policy"])
    _load_strict(c_old, s["Optimizer:critic"]); _load_strict(c_new, d["Optimizer:critic"])
    for m in (a_old, a_new, c_old, c_new):
        m.eval()

    res = {}
    with torch.no_grad():
        # Actor: action probabilities for every branch.
        e_old, _ = a_old.network_body(obs)
        e_new, _ = a_new.network_body(obs)
        from mlagents.trainers.buffer import BufferKey
        masks = (ModelUtils.list_to_tensor(buf[BufferKey.ACTION_MASK][:n]) if BufferKey.ACTION_MASK in buf
                 else torch.ones((n, sum(spec.action_spec.discrete_branches))))
        d_old = a_old.action_model._get_dists(e_old, masks)
        d_new = a_new.action_model._get_dists(e_new, masks)
        res["actor_max_abs_prob_diff"] = max(float((x.probs - y.probs).abs().max())
                                             for x, y in zip(d_old.discrete, d_new.discrete))
        # Critic, value pass: a team of 3 agents, the last one absent (NaN = masked, as POCA pads teams).
        team = [obs, [o.flip(0) for o in obs], [torch.full_like(o, float("nan")) for o in obs]]
        v_old, _ = c_old.critic_pass(team)
        v_new, _ = c_new.critic_pass(team)
        res["critic_value_max_abs_diff"] = float((v_old["extrinsic"] - v_new["extrinsic"]).abs().max())
        # Critic, baseline pass (obs_action_encoder): self with its action, two teammates without.
        acts = AgentAction.from_buffer(buf.make_mini_batch(0, n)) if hasattr(AgentAction, "from_buffer") else None
        if acts is not None:
            if acts.continuous_tensor is None:                 # discrete-only: to_flat still concatenates it
                acts = acts._replace(continuous_tensor=torch.zeros((n, 0)))   # a NamedTuple
            b_old, _ = c_old.baseline(obs, ([team[1], team[2]], [acts, acts]))
            b_new, _ = c_new.baseline(obs, ([team[1], team[2]], [acts, acts]))
            res["critic_baseline_max_abs_diff"] = float((b_old["extrinsic"] - b_new["extrinsic"]).abs().max())
        res["value_range"] = (float(v_old["extrinsic"].min()), float(v_old["extrinsic"].max()))
    res["samples"] = n
    return res
