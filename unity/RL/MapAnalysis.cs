using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// MapAnalysis — static facts about the loaded level that the RL environment asks every decision,
/// computed ONCE per process and cached: which hexes are walkable, how much of each is bush cover,
/// which can be reached from both bases (and how far that walk is), and where the bases are.
///
/// WHY PRECOMPUTE. The terrain window in every observation asks "is this hex walkable?" for 61 hexes
/// per army per decision, and the zone randomiser asks "can both armies actually walk here?" for
/// hundreds of candidates per match. NavMesh queries are cheap but not free, and path queries are
/// not cheap at all; the answers never change during a process (the map is static), so they are
/// computed on the first match and read from dictionaries afterwards.
///
/// "REACHABLE" IS A REAL PATH, not a sample: a hex counts only if <see cref="NavMesh.CalculatePath"/>
/// from BOTH deployment centres ends there complete. That is what rules out islands, the far side of
/// water with no bridge, and cliff tops — the "zones armies can't reach" the randomiser must never pick.
/// </summary>
public sealed class MapAnalysis
{
    public readonly HexGrid Grid;
    public readonly Vector3 RedBase, BlueBase;       // the PAINTED deployment centres (swap-independent)
    public readonly Rect Area;                       // play area, XZ

    private readonly Dictionary<HexCoord, bool> _walkable = new Dictionary<HexCoord, bool>();
    private readonly Dictionary<HexCoord, float> _bushCover = new Dictionary<HexCoord, float>();
    private int _bushVolumes, _woods;
    private readonly Dictionary<HexCoord, float> _pathFromRed = new Dictionary<HexCoord, float>();
    private readonly Dictionary<HexCoord, float> _pathFromBlue = new Dictionary<HexCoord, float>();
    private readonly List<HexTile> _reachable = new List<HexTile>();

    /// <summary>Hexes whose centre is walkable AND reachable from both bases — zone-centre candidates.</summary>
    public IReadOnlyList<HexTile> ReachableTiles => _reachable;

    /// <param name="bushesConceal">False when fog of war is off: bushes are then switched off headless and hide
    /// nobody, so every hex reads as no cover.</param>
    public MapAnalysis(HexGrid grid, DeploymentZones zones, bool bushesConceal)
    {
        Grid = grid;
        var pa = PlayArea.Current;
        Area = pa != null ? new Rect(pa.Min.x, pa.Min.y, pa.Size.x, pa.Size.y) : new Rect(-1e5f, -1e5f, 2e5f, 2e5f);

        var path = new NavMeshPath();
        var walkableTiles = new List<HexTile>();
        var onMeshOf = new Dictionary<HexCoord, Vector3>();
        foreach (HexTile t in grid.Tiles)
        {
            bool walk = IsWalkable(t.Center, grid.GameplayHexSize, out Vector3 onMesh);
            _walkable[t.Coord] = walk;
            if (!walk) continue;
            walkableTiles.Add(t);
            onMeshOf[t.Coord] = onMesh;
        }
        walkableTiles.Sort((a, b) => a.Coord.q != b.Coord.q ? a.Coord.q.CompareTo(b.Coord.q) : a.Coord.r.CompareTo(b.Coord.r));

        bool swapped = zones != null && zones.SidesSwapped;
        if (zones != null) zones.SidesSwapped = false;   // analyse the PAINTED bases
        RedBase = BaseAnchor(zones, TeamType.Red, grid, walkableTiles, onMeshOf, path);
        BlueBase = BaseAnchor(zones, TeamType.Blue, grid, walkableTiles, onMeshOf, path);
        if (zones != null) zones.SidesSwapped = swapped;

        foreach (HexTile t in walkableTiles)
        {
            Vector3 onMesh = onMeshOf[t.Coord];
            if (!Area.Contains(new Vector2(t.Center.x, t.Center.z))) continue;

            float dRed = PathLength(RedBase, onMesh, path);
            float dBlue = PathLength(BlueBase, onMesh, path);
            if (dRed < 0f || dBlue < 0f) continue;
            _pathFromRed[t.Coord] = dRed;
            _pathFromBlue[t.Coord] = dBlue;
            _reachable.Add(t);
        }
        // Stable order (Dictionary enumeration is not guaranteed): seeded draws must be reproducible.
        _reachable.Sort((a, b) => a.Coord.q != b.Coord.q ? a.Coord.q.CompareTo(b.Coord.q) : a.Coord.r.CompareTo(b.Coord.r));

        if (bushesConceal) AnalyseBushes(grid);
    }

    public bool Walkable(HexCoord c) => _walkable.TryGetValue(c, out bool w) && w;

    /// <summary>Fraction of the hex covered by bushes (0..1). Static level data: bushes never move.</summary>
    public float BushCover(HexCoord c) => _bushCover.TryGetValue(c, out float f) ? f : 0f;

    public bool TryPathLengths(HexCoord c, out float fromRed, out float fromBlue)
    {
        fromBlue = 0f;
        return _pathFromRed.TryGetValue(c, out fromRed) && _pathFromBlue.TryGetValue(c, out fromBlue);
    }

    /// <summary>Base of this side as currently deployed (respects <see cref="DeploymentZones.SidesSwapped"/>).</summary>
    public Vector3 BaseOf(TeamType team)
    {
        bool swapped = DeploymentZones.Instance != null && DeploymentZones.Instance.SidesSwapped;
        bool red = (team == TeamType.Red) != swapped;
        return red ? RedBase : BlueBase;
    }

    /// <summary>Stable text of the level's static layout — part of map_hash at runtime.</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.Append("hex=").Append(Grid.GameplayHexSize).Append(" tiles=").Append(Grid.TileCount)
          .Append(" reachable=").Append(_reachable.Count).Append(" bush_volumes=").Append(_bushVolumes);
        if (_woods > 0) sb.Append(" woods=").Append(_woods);   // only when present: a bush-only level keeps its map_hash
        sb.Append(" bush_hexes=").Append(_bushCover.Count).Append('\n');
        sb.Append("red_base=").Append(RedBase.x.ToString("F1")).Append(',').Append(RedBase.z.ToString("F1"))
          .Append(" blue_base=").Append(BlueBase.x.ToString("F1")).Append(',').Append(BlueBase.z.ToString("F1")).Append('\n');
        foreach (HexTile t in _reachable) sb.Append(t.Coord.q).Append(',').Append(t.Coord.r).Append(';');
        return sb.ToString();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Bush cover per hex: the share of 7 sample points (centre + six at half the hex size) that fall inside an
    /// active <see cref="BushVolume"/> box, in plan view, or inside a wood (<see cref="ConcealZone"/>). Done once per process, like walkability, so the
    /// terrain window reads a dictionary instead of touching physics every decision.
    /// </summary>
    void AnalyseBushes(HexGrid grid)
    {
        var boxes = new List<BoxCollider>();
        foreach (BushVolume b in Object.FindObjectsByType<BushVolume>(FindObjectsInactive.Exclude))
            if (b.TryGetComponent(out BoxCollider box) && box.enabled) boxes.Add(box);
        // Woods (ConcealZone polygons) are cover too; their map answers a point with one array read.
        ConcealZoneMap woods = ConcealZoneMap.Instance != null && ConcealZoneMap.Instance.isActiveAndEnabled
            ? ConcealZoneMap.Instance : null;
        _bushVolumes = boxes.Count;
        _woods = woods != null ? woods.ZoneCount : 0;
        if (boxes.Count == 0 && _woods == 0) return;

        float r = grid.GameplayHexSize * 0.5f;
        var samples = new Vector3[7];
        samples[0] = Vector3.zero;
        for (int k = 0; k < 6; k++)
        {
            float a = Mathf.PI / 3f * k;
            samples[k + 1] = new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
        }

        foreach (HexTile t in grid.Tiles)
        {
            int inside = 0;
            for (int s = 0; s < samples.Length; s++)
            {
                Vector3 p = t.Center + samples[s];
                if (_woods > 0 && woods.ZoneAt(p) != 0) { inside++; continue; }
                for (int b = 0; b < boxes.Count; b++)
                    if (InsideInPlan(boxes[b], p)) { inside++; break; }
            }
            if (inside > 0) _bushCover[t.Coord] = inside / (float)samples.Length;
        }
    }

    /// <summary>Is the point inside the box seen from above (height ignored — bush boxes are yaw-only)?</summary>
    static bool InsideInPlan(BoxCollider box, Vector3 world)
    {
        Bounds wb = box.bounds;
        if (world.x < wb.min.x || world.x > wb.max.x || world.z < wb.min.z || world.z > wb.max.z) return false;
        Vector3 local = box.transform.InverseTransformPoint(world) - box.center;
        Vector3 half = box.size * 0.5f;
        return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.z) <= half.z;
    }

    /// <summary>Same rule the spawner uses: the NavMesh within 0.35 of a hex of its centre.</summary>
    public static bool IsWalkable(Vector3 centre, float hexSize, out Vector3 onMesh)
    {
        onMesh = centre;
        if (!NavMesh.SamplePosition(centre, out NavMeshHit hit, hexSize * 0.5f, NavMesh.AllAreas)) return false;
        float dx = hit.position.x - centre.x, dz = hit.position.z - centre.z;
        onMesh = hit.position;
        return dx * dx + dz * dz <= hexSize * hexSize * 0.1225f;
    }

    /// <summary>Walked length of a complete NavMesh path, or −1 if there is none.</summary>
    public static float PathLength(Vector3 from, Vector3 to, NavMeshPath path)
    {
        if (!NavMesh.CalculatePath(from, to, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            return -1f;
        Vector3[] c = path.corners;
        float len = 0f;
        for (int i = 1; i < c.Length; i++) len += Vector3.Distance(c[i - 1], c[i]);
        return len;
    }

    /// <summary>
    /// The point a side's base is measured from: the walkable DEPLOYMENT hex that is best connected to
    /// the rest of the map (ties → nearest the painted centre).
    ///
    /// WHY NOT SIMPLY THE PAINTED CENTRE. Measured on the current level: the centre of a painted zone
    /// snapped to the nearest NavMesh point lands on a small disconnected island (a castle wall top), from
    /// which EVERY path is partial — the whole map read as unreachable. One deployment hex out of twelve
    /// is such an island too. Scoring candidates by how many probe hexes they can actually reach picks a
    /// hex on the main ground, and it is also where "retreat to base" should lead.
    /// </summary>
    static Vector3 BaseAnchor(DeploymentZones zones, TeamType team, HexGrid grid, List<HexTile> walkable,
                              Dictionary<HexCoord, Vector3> onMeshOf, NavMeshPath path)
    {
        var deploy = new List<HexTile>();
        Vector3 centre;
        if (zones != null)
        {
            zones.CollectZone(team, deploy);
            if (!zones.TryGetZoneCenter(team, out centre)) centre = Vector3.zero;
        }
        else
        {
            grid.CollectHomeEdgeRows(team, 2, deploy);
            centre = Vector3.zero;
            foreach (HexTile t in deploy) centre += t.Center;
            if (deploy.Count > 0) centre /= deploy.Count;
        }

        // Probe set: up to 24 walkable hexes spread evenly over the map (stable order → reproducible).
        var probes = new List<Vector3>(24);
        int stride = Mathf.Max(1, walkable.Count / 24);
        for (int i = 0; i < walkable.Count && probes.Count < 24; i += stride) probes.Add(onMeshOf[walkable[i].Coord]);

        Vector3 best = centre;
        int bestScore = -1;
        float bestDist = float.MaxValue;
        foreach (HexTile t in deploy)
        {
            if (!onMeshOf.TryGetValue(t.Coord, out Vector3 p)) continue;   // not walkable
            int score = 0;
            foreach (Vector3 probe in probes)
                if (NavMesh.CalculatePath(p, probe, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete) score++;
            float d = (p.x - centre.x) * (p.x - centre.x) + (p.z - centre.z) * (p.z - centre.z);
            if (score > bestScore || (score == bestScore && d < bestDist))
            {
                best = p; bestScore = score; bestDist = d;
            }
        }
        if (bestScore <= 0)
            Debug.LogWarning($"[MapAnalysis] No deployment hex of {team} connects to the map; zones may not be reachable from its base.");
        return best;
    }
}
