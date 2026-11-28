"""Does the Raider raid? For duel logs: share of snapshots in which each side has an army inside a zone the OTHER side
owns (contesting it), and enemy-owned zones taken over, per match."""
import json, sys, glob, os, math, collections
d, tag = sys.argv[1], sys.argv[2]
stats = collections.defaultdict(lambda: collections.defaultdict(list))
for p in glob.glob(os.path.join(d, "*.ndjson")):
    if os.path.getmtime(p) < float(os.environ.get("SINCE_EPOCH", "0")): continue
    with open(p, encoding="utf-8") as f: head = json.loads(f.readline())
    rid = head["p"].get("run_id", "")
    if not rid.startswith(tag): continue
    ev = [json.loads(l) for l in open(p, encoding="utf-8")]
    st = ev[0]["p"]; zones = {z["label"]: z for z in st["layout"]["zones"]}
    style = {"red": st["controllers"]["red"], "blue": st["controllers"]["blue"]}
    snaps = [e for e in ev if e["e"] == "snapshot"]
    for side, other in (("red", "blue"), ("blue", "red")):
        contest = 0
        for s in snaps:
            owned = [zones[z["label"]] for z in s["p"]["zones"] if z["owner"] == other]
            if any(a["team"] == side and a["units"] > 1 and math.dist(a["xz"], z["xz"]) <= z["r"]
                   for a in s["p"]["armies"] for z in owned):
                contest += 1
        took = sum(1 for e in ev if e["e"] == "zone_flip" and e["p"]["to"] == side and e["p"]["from"] == other)
        stats[rid][style[side] + "_contest_share"].append(contest / max(1, len(snaps)))
        stats[rid][style[side] + "_retakes"].append(took)
for rid, v in stats.items():
    print(rid, {k: round(sum(x) / len(x), 3) for k, x in sorted(v.items())}, "matches", len(next(iter(v.values()))))
