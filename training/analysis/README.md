# Match-log analyses

One-off analyses behind training decisions (`Training/runs/DECISIONS.md`). They read the per-match NDJSON logs
(`Training/logs/matches/`, ingested ones under `ingested/`) and print summaries. Run with the project venv's python:

| Script | Question | Example |
|---|---|---|
| `zone_race.py` | How does the race unfold? Scoring zones per side over time, first capture, zones lost, units on zones, decisions | `python zone_race.py ../logs/matches/ingested commander_022-eval-20261014-1303 out.json` |
| `zone_race2.py` | Which zone (near / middle / far from each spawn) decides it, split by won/lost | `python zone_race2.py ../logs/matches/ingested commander_022-eval-20261014-1303` |
| `raid_check.py` | Does a scripted style contest the enemy's zones? (duel logs) | `python raid_check.py ../logs/matches duel-raider` |
| `raid_check2.py` | Where the Raider's cavalry spends its time, per zone count | `python raid_check2.py ../logs/matches duel-raider-vs-rush` |

Several eval ids can be passed comma-separated. Late-match timelines are survivor-biased (only matches still running
are counted), so read the first ~90 s.
Set `SINCE_EPOCH` (Unix seconds) to skip older log files; the ingested folder holds tens of thousands.
