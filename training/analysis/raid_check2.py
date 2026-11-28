"""Raider diagnosis per zone count: contest share, and where the side's FASTEST multi-unit army spends its time
(nearest zone: own-held / enemy-held / neutral, and inside or not)."""
import json, sys, glob, os, math, collections
d, tag = sys.argv[1], sys.argv[2]
agg = collections.defaultdict(lambda: collections.defaultdict(list))
for p in glob.glob(os.path.join(d, "*.ndjson")):
    if os.path.getmtime(p) < float(os.environ.get("SINCE_EPOCH", "0")): continue
    with open(p, encoding="utf-8") as f: head = json.loads(f.readline())
    if not head["p"].get("run_id", "").startswith(tag): continue
    ev = [json.loads(l) for l in open(p, encoding="utf-8")]
    st = ev[0]["p"]; zones = {z["label"]: z for z in st["layout"]["zones"]}; nz = len(zones)
    side = "red" if st["controllers"]["red"] == "scripted:raider" else "blue"
    other = "blue" if side == "red" else "red"
    spawn = [e for e in ev if e["e"] == "army_spawned" and e["team"] == side]
    cav = [e["p"]["army"] for e in spawn if e["p"].get("unit_type", "").lower().startswith("cav")]
    where = collections.Counter(); dec = collections.Counter()
    for s in (e for e in ev if e["e"] == "snapshot"):
        owner = {z["label"]: z["owner"] for z in s["p"]["zones"]}
        for a in s["p"]["armies"]:
            if a["id"] not in cav: continue
            z = min(zones.values(), key=lambda z: math.dist(a["xz"], z["xz"]))
            o = owner[z["label"]]; o = "own" if o == side else ("enemy" if o == other else "neutral")
            where[o + ("_in" if math.dist(a["xz"], z["xz"]) <= z["r"] else "_out")] += 1
    for e in ev:
        if e["e"] == "decision" and e["team"] == side and e["p"]["army"] in cav: dec[e["p"]["action"]] += 1
    tot = sum(where.values()) or 1; dt = sum(dec.values()) or 1
    agg[nz]["n"].append(1)
    for k in ("own_in", "own_out", "enemy_in", "enemy_out", "neutral_in", "neutral_out"): agg[nz]["cav_" + k].append(where[k] / tot)
    for k in ("move", "hold", "attack", "retreat"): agg[nz]["dec_" + k].append(dec[k] / dt)
    agg[nz]["has_cav"].append(1 if cav else 0)
for nz in sorted(agg):
    v = agg[nz]; print(f"{nz} zones, {len(v['n'])} matches:", {k: round(sum(x) / len(x), 2) for k, x in v.items() if k != "n"})
