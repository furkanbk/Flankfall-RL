"""Fix the one-step action offset in ML-Agents demonstrations before behaviour cloning reads them.

THE BUG (found 28.09, runs/DECISIONS.md). `Agent.SendInfoToBrain` (com.unity.ml-agents Runtime/Agent.cs) copies the
agent's `StoredActions` into the AgentInfo and hands that to the DemonstrationRecorder BEFORE `DecideAction` runs. So
every recorded pair is (observation at step t, action decided at step t-1). mlagents' `demo_loader.make_demo_buffer`
keeps that pairing as is, so behaviour cloning learns "repeat your last order" instead of "do what the teacher does
here". Measured on 22,869 scripted demo steps: at match start (army standing) the recorded label was HOLD 100% while
the teacher actually MOVEd 144/145 times — and the shifted label is MOVE 100%. The averages barely change (it is only
a shift), which is why the imitation loss looked healthy while every cloning run (commander_004…008) learned to hold.

THE FIX. Re-pair each step with the NEXT record's stored action — the action the teacher decided at that step — per
.demo file and never across an episode end. A terminal record keeps its own (unused) action; the last record of a file
that is not terminal has no known action and is dropped. Installed by `rl.mlagents_entry` before mlagents-learn starts,
so every behaviour-cloning session (and anything else calling `demo_to_buffer`) reads corrected pairs. The .demo files
on disk stay untouched.
"""
from __future__ import annotations

from typing import List

_installed = False


def shift_pairs(pairs: List) -> List:
    """(obs_t, action_{t-1}) → (obs_t, action_t) for one file's records, in order."""
    from mlagents_envs.communicator_objects.agent_info_action_pair_pb2 import AgentInfoActionPairProto

    out = []
    for i, cur in enumerate(pairs):
        if cur.agent_info.done:
            out.append(cur)                                   # terminal: its action is never trained on
            continue
        if i + 1 >= len(pairs):
            break                                             # no later record → action unknown → drop
        fixed = AgentInfoActionPairProto()
        fixed.agent_info.CopyFrom(cur.agent_info)
        fixed.action_info.CopyFrom(pairs[i + 1].action_info)  # stored at t+1 = decided at t
        out.append(fixed)
    return out


# Vector slots read by the check below — keep in step with Assets/Scripts/RL/CommanderObsLayout.cs
# (self block: 3 = moving; global block starts at SelfSize 27, elapsed_frac is its 11th entry → 37).
_VEC_MOVING, _VEC_ELAPSED = 3, 37
_MOVE = 1


def start_move_share(demo_dir: str) -> tuple[int, float]:
    """Regression check for the offset: share of MOVE labels at match start (army standing, <2% of the clock gone).

    The scripted teacher walks every army out on its first order, so aligned labels read ~100% MOVE there; the
    unfixed pairing reads 0% (the "previous action" of a fresh agent is HOLD). Returns (samples, share).
    """
    import numpy as np
    install()
    from mlagents.trainers.demo_loader import demo_to_buffer
    from mlagents.trainers.buffer import BufferKey, ObservationKeyPrefix

    spec, buf = demo_to_buffer(demo_dir, 1)
    vec_i = next(i for i, o in enumerate(spec.observation_specs) if len(o.shape) == 1)
    v = np.asarray(buf[(ObservationKeyPrefix.OBSERVATION, vec_i)])
    a = np.asarray(buf[BufferKey.DISCRETE_ACTION]).astype(int)[:, 0]
    start = (v[:, _VEC_ELAPSED] < 0.02) & (v[:, _VEC_MOVING] < 0.5)
    n = int(start.sum())
    return n, float((a[start] == _MOVE).mean()) if n else 0.0


def install() -> None:
    """Patch mlagents' demo loader so every caller gets action-aligned pairs. Idempotent."""
    global _installed
    if _installed:
        return
    from mlagents.trainers import demo_loader

    original = demo_loader.load_demonstration

    def load_demonstration_aligned(file_path: str):
        spec, total = None, 0
        pairs: List = []
        for f in demo_loader.get_demo_files(file_path):
            s, p, n = original(f)                             # one file at a time: never shift across files
            spec = spec or s
            pairs.extend(shift_pairs(p))
            total += n
        return spec, pairs, len(pairs)

    demo_loader.load_demonstration = load_demonstration_aligned
    _installed = True
