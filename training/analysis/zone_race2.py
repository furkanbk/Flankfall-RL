"""Second cut: which zone (near / middle / far relative to each side's spawn) each side scores from over time,
split by match result, plus where the policy's armies stand while the scripted side takes its second zone."""
import json, sys, glob, os, math, collections, statistics as st

LOGDIR, EVALS = sys.argv[1], sys.argv[2].split(",")
TPS = 30
cut = float(os.environ.get("SINCE_EPOCH", "0"))  # optional: skip log files older than this (speed)

files = collections.defaultdict(list)
for p in glob.glob(os.path.join(LOGDIR, "*.ndjson")):
    if os.path.getmtime(p) < cut:
        continue
    with open(p, encoding="utf-8") as f:
        rid = json.loads(f.readline())["p"].get("run_id")
    if rid in EVALS:
        files[rid].append(p)

for rid in EVALS:
    by = collections.defaultdict(lambda: collections.defaultdict(list))  # (res, window) -> key -> values
    middle_first = collections.Counter()
    mid_time = {"pol": [], "scr": []}
    near_time = {"pol": [], "scr": []}
    for p in files[rid]:
        ev = [json.loads(l) for l in open(p, encoding="utf-8")]
        start = ev[0]["p"]
        pol = "red" if start["controllers"]["red"] == "policy" else "blue"
        scr = "blue" if pol == "red" else "red"
        end = next((e for e in ev if e["e"] == "match_end"), None)
        if not end or end["p"].get("aborted"):
            continue
        res = "W" if end["p"]["winner"] == pol else "L"
        zones = start["layout"]["zones"]
        snaps = [e for e in ev if e["e"] == "snapshot"]
        # spawn centre of each side = mean army position in the first snapshot
        def centre(side):
            a = [x["xz"] for x in snaps[0]["p"]["armies"] if x["team"] == side]
            return (st.mean(v[0] for v in a), st.mean(v[1] for v in a))
        rel = {}
        for side in (pol, scr):
            c = centre(side)
            order = sorted(zones, key=lambda z: math.dist(c, z["xz"]))
            rel[side] = {order[0]["label"]: "near", order[1]["label"]: "middle", order[2]["label"]: "far"}
        # first capture of the middle zone (both sides agree it is the middle one when the map is symmetric)
        mid_label = [l for l, r in rel[pol].items() if r == "middle"][0]
        flips = [e for e in ev if e["e"] == "zone_flip" and e["p"]["zone"] == mid_label and e["p"]["to"]]
        middle_first[("policy" if flips and flips[0]["p"]["to"] == pol else "scripted" if flips else "nobody", res)] += 1
        for side, key in ((pol, "pol"), (scr, "scr")):
            f = [e["t"] / TPS for e in ev if e["e"] == "zone_flip" and e["p"]["to"] == side and rel[side][e["p"]["zone"]] == "middle"]
            mid_time[key].append(f[0] if f else None)
            f = [e["t"] / TPS for e in ev if e["e"] == "zone_flip" and e["p"]["to"] == side and rel[side][e["p"]["zone"]] == "near"]
            near_time[key].append(f[0] if f else None)
        for s in snaps:
            t = s["t"] / TPS
            if not 40 <= t < 90:
                continue
            for z in s["p"]["zones"]:
                for side, key in ((pol, "pol"), (scr, "scr")):
                    by[res][f"{key}_scores_{rel[side][z['label']]}"].append(1 if (z["owner"] == side and z["scoring"]) else 0)
            # policy army placement 40-90 s: share of units nearest to each zone type, and in combat
            units = [a for a in s["p"]["armies"] if a["team"] == pol and a["units"] > 1]
            tot = sum(a["units"] for a in units) or 1
            for a in units:
                zl = min(zones, key=lambda z: math.dist(a["xz"], z["xz"]))
                d = math.dist(a["xz"], zl["xz"])
                where = rel[pol][zl["label"]] + ("_on" if d <= zl["r"] + 5 else "_away")
                by[res]["pol_units_" + where].append(a["units"] / tot)
    print("=" * 70); print(rid)
    print("  middle zone captured first by:", dict(middle_first))
    for key in ("pol", "scr"):
        mt = [x for x in mid_time[key] if x is not None]; nt = [x for x in near_time[key] if x is not None]
        print(f"  {key}: near zone taken in {len(nt)}/{len(near_time[key])} matches, mean {st.mean(nt):.0f}s | "
              f"middle taken in {len(mt)}/{len(mid_time[key])}, mean {st.mean(mt):.0f}s" if mt else f"  {key}: middle never")
    for res in ("W", "L"):
        d = by[res]
        print(f"  [{res}] 40-90 s, share of time scoring each zone:",
              {k: round(st.mean(v), 2) for k, v in sorted(d.items()) if "_scores_" in k})
        # placement: sum per snapshot is 1, so mean of per-army shares * armies; report total share per bucket
        tot = collections.Counter()
        for k, v in d.items():
            if k.startswith("pol_units_"):
                tot[k[10:]] += sum(v)
        s = sum(tot.values()) or 1
        print(f"  [{res}] 40-90 s, policy units by location:", {k: f"{100 * v / s:.0f}%" for k, v in sorted(tot.items())})
