"""Build fingerprints and the resume-vs-new-run decision (RL-DESIGN §9).

A build carries <build>/fingerprint.json, written by the Unity editor at build time (RLBuild): sim_hash
(gameplay code), rules_hash (gameplay data), obs_hash + obs_shape (what the policy sees and does), and the
full values behind the hashes so a change can be SHOWN, not just detected (§9.6).
"""
from __future__ import annotations

import json
from dataclasses import dataclass, field
from pathlib import Path

from rl import paths


def load(path: Path) -> dict:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def latest_build() -> dict | None:
    """The newest training build (Training/builds/latest.json), with its full fingerprint attached."""
    p = paths.BUILDS / "latest.json"
    if not p.exists():
        return None
    latest = load(p)
    build_dir = Path(latest["build_dir"])
    fp_file = build_dir / "fingerprint.json"
    if not fp_file.exists() or not (build_dir / paths.EXE_NAME).exists():
        return None
    latest["fingerprint"] = load(fp_file)
    return latest


def build_fingerprint(build_dir: str | Path) -> dict:
    return load(Path(build_dir) / "fingerprint.json")


def short(h: str | None) -> str:
    return (h or "")[:12]


@dataclass
class Verdict:
    """How a new build relates to the build a run was trained on."""
    sim_changed: bool
    rules_changed: bool
    obs_changed: bool
    obs_shape_same: bool
    lines: list[str] = field(default_factory=list)

    @property
    def identical(self) -> bool:
        return not (self.sim_changed or self.rules_changed or self.obs_changed)

    @property
    def can_initialize_from(self) -> bool:
        """--initialize-from needs the network's input/output SHAPE to match (§9.8: padding slots)."""
        return self.obs_shape_same


def compare(old: dict, new: dict, limit: int = 40) -> Verdict:
    v = Verdict(
        sim_changed=old.get("sim_hash") != new.get("sim_hash"),
        rules_changed=old.get("rules_hash") != new.get("rules_hash"),
        obs_changed=old.get("obs_hash") != new.get("obs_hash"),
        obs_shape_same=old.get("obs_shape") == new.get("obs_shape"),
    )
    v.lines = diff_lines(old, new, limit)
    return v


def diff_lines(old: dict, new: dict, limit: int = 40) -> list[str]:
    """Human-readable differences: rule values (old → new), changed code files, observation layout."""
    out: list[str] = []
    ov, nv = old.get("rules_values", {}), new.get("rules_values", {})
    for key in sorted(set(ov) | set(nv)):
        a, b = ov.get(key), nv.get(key)
        if a == b:
            continue
        if a is None:
            out.append(f"  + {key} = {_val(b)}")
        elif b is None:
            out.append(f"  - {key} (was {_val(a)})")
        elif _is_hash(a) and _is_hash(b):
            out.append(f"  ~ {key} changed")
        else:
            out.append(f"  ~ {key}: {_val(a)} → {_val(b)}")

    of, nf = old.get("sim_files", {}), new.get("sim_files", {})
    for key in sorted(set(of) | set(nf)):
        if of.get(key) == nf.get(key):
            continue
        state = "added" if key not in of else "removed" if key not in nf else "changed"
        if key.startswith("~"):
            out.append(f"  code: {key[1:]} {of.get(key, '-')} → {nf.get(key, '-')}" if not _is_hash(nf.get(key, "")) else f"  code: {key[1:]} changed")
        else:
            out.append(f"  code: {key} {state}")

    if old.get("obs_hash") != new.get("obs_hash"):
        same = old.get("obs_shape") == new.get("obs_shape")
        out.append(f"  observation layout changed ({'same shape — old weights still load' if same else 'SHAPE changed: ' + str(old.get('obs_shape')) + ' → ' + str(new.get('obs_shape'))})")

    if len(out) > limit:
        out = out[:limit] + [f"  … and {len(out) - limit} more"]
    return out


def _is_hash(s: str) -> bool:
    return isinstance(s, str) and len(s) == 64 and all(c in "0123456789abcdef" for c in s)


def _val(s: str) -> str:
    s = str(s)
    return s if len(s) <= 60 else s[:57] + "…"
