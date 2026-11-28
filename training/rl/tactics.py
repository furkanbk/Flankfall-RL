"""Tactics summary — what the commander DOES, not only whether it wins.

Every match_end carries "tactics": {"red": {...}, "blue": {...}} (Unity: RL/Telemetry/TacticsTracker.cs): army-seconds,
of them concealed in bushes, seconds blocking a zone unseen, attack orders and those launched from cover, FLANKED /
SURROUNDED shocks inflicted, the ones caused by 2+ armies (pincers), and how many own armies pile into one zone.
`tactics_summary` turns a list of those into per-side rates; in an evaluation the policy is RED and the scripted
commander BLUE, so the two columns compare the policy with its teacher on the same matches.
"""
from __future__ import annotations

KEYS = ("army_s", "concealed_army_s", "hidden_block_s", "attack_orders", "ambush_attacks", "flanks", "surrounds",
        "pincers", "pileup_samples", "pileup_sum")


def _rates(tot: dict, n: int) -> dict:
    def div(a, b):
        return a / b if b else 0.0
    return {
        "hidden_pct": round(100 * div(tot["concealed_army_s"], tot["army_s"]), 1),
        "hidden_block_s_per_match": round(div(tot["hidden_block_s"], n), 1),
        "ambush_attack_pct": round(100 * div(tot["ambush_attacks"], tot["attack_orders"]), 1),
        "attack_orders_per_match": round(div(tot["attack_orders"], n), 1),
        "flanks_per_match": round(div(tot["flanks"], n), 2),
        "surrounds_per_match": round(div(tot["surrounds"], n), 2),
        "pincers_per_match": round(div(tot["pincers"], n), 2),
        "zone_pileup": round(div(tot["pileup_sum"], tot["pileup_samples"]), 2),
    }


def tactics_summary(rows: list[dict], policy_team: str = "red") -> dict | None:
    """Per-side rates over matches. `policy_team` is the side the evaluated policy played (eval: red)."""
    if not rows:
        return None
    other = "blue" if policy_team == "red" else "red"
    out = {}
    for label, team in (("policy", policy_team), ("scripted", other)):
        tot = {k: 0.0 for k in KEYS}
        for r in rows:
            side = r.get(team) or {}
            for k in KEYS:
                tot[k] += float(side.get(k, 0) or 0)
        out[label] = _rates(tot, len(rows))
    return out


LABELS = (
    ("hidden_pct", "army time hidden in bushes", "%"),
    ("hidden_block_s_per_match", "zone blocked unseen (s/match)", ""),
    ("ambush_attack_pct", "attacks launched from cover", "%"),
    ("attack_orders_per_match", "attack orders / match", ""),
    ("flanks_per_match", "FLANKED inflicted / match", ""),
    ("surrounds_per_match", "SURROUNDED inflicted / match", ""),
    ("pincers_per_match", "  of them by 2+ armies / match", ""),
    ("zone_pileup", "own armies per occupied zone", ""),
)


def format_tactics(summary: dict, n_matches: int, columns: tuple[str, str] = ("policy", "scripted")) -> str:
    """Two columns: summary["policy"] (the red side) and summary["scripted"] (blue), headed by `columns`."""
    lines = [f"{f'Tactics over {n_matches} matches':<36}{columns[0]:>7}  {columns[1]:>8}"]
    for key, label, unit in LABELS:
        p, s = summary["policy"][key], summary["scripted"][key]
        lines.append(f"  {label:<34}{p:>7}{unit:<2}{s:>8}{unit}")
    return "\n".join(lines)
