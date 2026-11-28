"""Where does the policy lose the points race? Reads eval match logs (ndjson) and compares policy vs scripted
over time: scoring zones held, first capture, zones lost, army placement and decisions."""
import json, sys, glob, os, math, collections, statistics as st

LOGDIR = sys.argv[1]
EVALS = sys.argv[2].split(",")
OUT = sys.argv[3]
BINS = [(0, 30), (30, 60), (60, 90), (90, 120), (120, 600)]
TPS = 30

def load(path):
    ev = []
    with open(path, encoding="utf-8") as f:
        for line in f:
            ev.append(json.loads(line))
    return ev

files = collections.defaultdict(list)
cut = float(os.environ.get("SINCE_EPOCH", "0"))  # optional: skip log files older than this (speed)
for p in glob.glob(os.path.join(LOGDIR, "*.ndjson")):
    if os.path.getmtime(p) < cut:
        continue
    with open(p, encoding="utf-8") as f:
        head = json.loads(f.readline())
    rid = head["p"].get("run_id")
    if rid in EVALS:
        files[rid].append(p)

report = {}
for rid in EVALS:
    agg = collections.defaultdict(list)
    per_bin = {k: {"pol": [], "scr": []} for k in BINS}
    timeline = collections.defaultdict(lambda: {"pol": [], "scr": []})
    for p in files[rid]:
        ev = load(p)
        start = ev[0]["p"]
        ctrl = start["controllers"]
        pol = "red" if ctrl["red"] == "policy" else "blue"
        scr = "blue" if pol == "red" else "red"
        zones = {z["label"]: z for z in start["layout"]["zones"]}
        end = next((e for e in ev if e["e"] == "match_end"), None)
        if not end or end["p"].get("aborted"):
            continue
        won = end["p"]["winner"] == pol
        res = "W" if won else ("D" if end["p"]["is_draw"] else "L")
        agg["result"].append(res)
        agg["reason"].append(end["p"]["reason"])
        # first capture time
        first = {pol: None, scr: None}
        lost = {pol: 0, scr: 0}
        for e in ev:
            if e["e"] == "zone_flip":
                to, frm = e["p"]["to"], e["p"]["from"]
                if to in first and first[to] is None:
                    first[to] = e["t"] / TPS
                if frm in lost:
                    lost[frm] += 1
        agg["first_pol"].append(first[pol]); agg["first_scr"].append(first[scr])
        agg["lost_pol"].append(lost[pol]); agg["lost_scr"].append(lost[scr])
        # snapshots
        snaps = [e for e in ev if e["e"] == "snapshot"]
        in_zone = {pol: [], scr: []}; combat = {pol: [], scr: []}; idle_owned = []
        for s in snaps:
            t = s["t"] / TPS
            sc = {pol: 0, scr: 0}
            owned_unscored = 0
            for z in s["p"]["zones"]:
                if z["owner"] in sc and z["scoring"]:
                    sc[z["owner"]] += 1
                if z["owner"] == pol and not z["scoring"]:
                    owned_unscored += 1
            idle_owned.append(owned_unscored)
            for (a, b) in BINS:
                if a <= t < b:
                    per_bin[(a, b)]["pol"].append(sc[pol]); per_bin[(a, b)]["scr"].append(sc[scr])
            tb = int(t // 10) * 10
            timeline[tb]["pol"].append(sc[pol]); timeline[tb]["scr"].append(sc[scr])
            # unit placement
            for side in (pol, scr):
                units = [a for a in s["p"]["armies"] if a["team"] == side and a["units"] > 1]
                tot = sum(a["units"] for a in units) or 1
                inz = sum(a["units"] for a in units
                          if any(math.dist(a["xz"], z["xz"]) <= z["r"] + 5 for z in zones.values()))
                cb = sum(a["units"] for a in units if a["combat"])
                in_zone[side].append(inz / tot); combat[side].append(cb / tot)
        agg["inzone_pol"].append(st.mean(in_zone[pol]) if in_zone[pol] else 0)
        agg["inzone_scr"].append(st.mean(in_zone[scr]) if in_zone[scr] else 0)
        agg["combat_pol"].append(st.mean(combat[pol]) if combat[pol] else 0)
        agg["combat_scr"].append(st.mean(combat[scr]) if combat[scr] else 0)
        # decisions
        dec = collections.Counter(e["p"]["action"] for e in ev if e["e"] == "decision" and e["team"] == pol)
        decs = collections.Counter(e["p"]["action"] for e in ev if e["e"] == "decision" and e["team"] == scr)
        for k, v in dec.items(): agg["dec_pol_" + k].append(v)
        for k, v in decs.items(): agg["dec_scr_" + k].append(v)
        agg["seconds"].append(end["p"]["seconds"])

    def m(xs):
        xs = [x for x in xs if x is not None]
        return round(st.mean(xs), 2) if xs else None

    n = len(agg["result"])
    R = {"matches": n, "wins": agg["result"].count("W"),
         "first_capture_s": {"policy": m(agg["first_pol"]), "scripted": m(agg["first_scr"]),
                              "policy_first_pct": round(100 * sum(1 for a, b in zip(agg["first_pol"], agg["first_scr"])
                                                                  if a is not None and (b is None or a < b)) / n)},
         "zones_lost_per_match": {"policy": m(agg["lost_pol"]), "scripted": m(agg["lost_scr"])},
         "scoring_zones_by_time": {f"{a}-{b}s": {"policy": m(per_bin[(a, b)]["pol"]), "scripted": m(per_bin[(a, b)]["scr"])}
                                   for (a, b) in BINS},
         "timeline_10s": {k: (m(v["pol"]), m(v["scr"])) for k, v in sorted(timeline.items()) if k <= 200},
         "units_in_zones_pct": {"policy": round(100 * m(agg["inzone_pol"])), "scripted": round(100 * m(agg["inzone_scr"]))},
         "units_in_combat_pct": {"policy": round(100 * m(agg["combat_pol"])), "scripted": round(100 * m(agg["combat_scr"]))},
         "decisions_per_match": {k: m(v) for k, v in sorted(agg.items()) if k.startswith("dec_")},
         "avg_seconds": m(agg["seconds"])}
    report[rid] = R

json.dump(report, open(OUT, "w"), indent=1)
for rid, R in report.items():
    print("=" * 70); print(rid, f"{R['wins']}/{R['matches']}", "avg", R["avg_seconds"], "s")
    for k, v in R.items():
        if k not in ("matches", "wins", "avg_seconds", "timeline_10s"):
            print(" ", k, v)
    print("  timeline (scoring zones policy, scripted):", R["timeline_10s"])
