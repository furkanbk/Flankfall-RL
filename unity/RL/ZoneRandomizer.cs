using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// ZoneRandomizer — lays out the pressure zones afresh for every training match: how many, where,
/// and how big (RL-DESIGN §8.3). Without it the policy memorises one map ("go north-east") instead
/// of learning to go to the zones.
///
/// SENSIBLE PLACEMENT — every zone must pass ALL of these, or it is not placed:
///   1. REACHABLE: its centre hex has a complete NavMesh path from BOTH deployment centres
///      (<see cref="MapAnalysis"/>). No islands, no far bank without a bridge, no cliff tops.
///   2. MOSTLY WALKABLE: at least <see cref="ZoneRandomizationSettings.walkableCoverage"/> of sample
///      points spread over the whole circle (centre + three rings) are on the NavMesh. A zone may
///      touch a riverbank; it may not sit in the sea or hang off a cliff, and a small zone is not
///      exempt just because its centre is dry.
///   3. NO OVERLAP: circles keep <see cref="ZoneRandomizationSettings.minGapBetweenZones"/> of clear
///      ground between their edges.
///   4. NOT AT A BASE: the circle's edge stays <see cref="ZoneRandomizationSettings.minDistanceFromBase"/>
///      from both deployment centres — no zone captured just by spawning on it.
///   5. INSIDE THE PLAY AREA with a margin.
///   6. FAIR AS A SET: the two bases' total walking distances to all zones differ by at most
///      <see cref="ZoneRandomizationSettings.fairnessTolerance"/>; otherwise the whole layout is redrawn.
///
/// SIZE VARIES per zone per match, uniformly in [minRadius, maxRadius]. The prefab's radius is only the
/// authored reference — the placement tests use the drawn radius, so a big zone must fit on land too.
///
/// COUNT is odd (1, 3, 5 …) from the settings or the curriculum's zone_count; extra zones are clones of
/// the level's own zone objects (identical rules and visuals), spare ones are disabled, which removes
/// them from <see cref="CaptureZoneRegistry"/> — the HUD, the income and the win check all follow.
///
/// If no valid layout is found within <see cref="ZoneRandomizationSettings.maxAttempts"/>, the level's
/// AUTHORED layout is used and the match log says so — a match is never skipped and never played on a
/// broken layout.
///
/// Deterministic for a given seed: the same seed reproduces the same layout (it is logged per match).
/// Cost: a few hundred cheap NavMesh samples per match; no path queries (those were precomputed).
/// </summary>
public sealed class ZoneRandomizer
{
    public struct PlacedZone
    {
        public string Label;
        public Vector3 Position;
        public float Radius;
    }

    public sealed class Layout
    {
        public string Source;                 // "random" | "authored" | "authored_fallback"
        public int Attempts;
        public float Fairness;                // |Σred − Σblue| / (Σred + Σblue)
        public readonly List<PlacedZone> Zones = new List<PlacedZone>();
    }

    private readonly MapAnalysis _map;
    private readonly ZoneRandomizationSettings _s;
    private readonly List<CaptureZone> _pool = new List<CaptureZone>();
    private readonly List<Vector3> _authoredPos = new List<Vector3>();
    private readonly List<float> _authoredRadius = new List<float>();
    private readonly Transform _cloneParent;

    private readonly List<Vector3> _pos = new List<Vector3>(8);
    private readonly List<float> _rad = new List<float>(8);
    private readonly List<HexCoord> _hex = new List<HexCoord>(8);

    /// <summary>Remembers the level's authored zones (the held-out layout) and uses them as the pool.</summary>
    public ZoneRandomizer(MapAnalysis map, ZoneRandomizationSettings settings)
    {
        _map = map;
        _s = settings;
        foreach (CaptureZone z in Object.FindObjectsByType<CaptureZone>(FindObjectsInactive.Include))
        {
            _pool.Add(z);
            _authoredPos.Add(z.transform.position);
            _authoredRadius.Add(z.Radius);
        }
        // Order the authored set by position (the registry's letter order) so "authored" is stable.
        SortPoolByPosition();
        _cloneParent = _pool.Count > 0 ? _pool[0].transform.parent : null;
    }

    public int AuthoredCount => _authoredPos.Count;

    /// <summary>Place <paramref name="count"/> zones (odd) at random, or the authored layout when asked.</summary>
    public Layout Apply(System.Random rng, int count, bool authored)
    {
        if (_pool.Count == 0) return new Layout { Source = "none" };

        if (authored || rng.NextDouble() < _s.authoredLayoutProbability)
            return ApplyAuthored("authored");

        count = Mathf.Max(1, count | 1);   // force odd
        for (int attempt = 1; attempt <= _s.maxAttempts; attempt++)
        {
            if (!TryDraw(rng, count)) continue;
            float fairness = Fairness();
            if (fairness > _s.fairnessTolerance) continue;

            EnsurePool(count);
            var layout = new Layout { Source = "random", Attempts = attempt, Fairness = fairness };
            for (int i = 0; i < _pool.Count; i++)
            {
                bool used = i < count;
                if (used)
                {
                    if (!_pool[i].gameObject.activeSelf) _pool[i].gameObject.SetActive(true);
                    _pool[i].Place(_pos[i], _rad[i]);
                    _pool[i].ResetState();
                }
                else if (_pool[i].gameObject.activeSelf) _pool[i].gameObject.SetActive(false);
            }
            CaptureZoneRegistry.Resort();
            Describe(layout);
            return layout;
        }

        Debug.LogWarning($"[ZoneRandomizer] No valid {count}-zone layout in {_s.maxAttempts} attempts; using the authored layout.");
        return ApplyAuthored("authored_fallback");
    }

    Layout ApplyAuthored(string source)
    {
        for (int i = 0; i < _pool.Count; i++)
        {
            bool used = i < _authoredPos.Count;
            if (used)
            {
                if (!_pool[i].gameObject.activeSelf) _pool[i].gameObject.SetActive(true);
                _pool[i].Place(_authoredPos[i], _authoredRadius[i]);
                _pool[i].ResetState();
            }
            else if (_pool[i].gameObject.activeSelf) _pool[i].gameObject.SetActive(false);
        }
        CaptureZoneRegistry.Resort();

        _pos.Clear(); _rad.Clear(); _hex.Clear();
        for (int i = 0; i < _authoredPos.Count; i++)
        {
            _pos.Add(_authoredPos[i]); _rad.Add(_authoredRadius[i]); _hex.Add(_map.Grid.WorldToHex(_authoredPos[i]));
        }
        var layout = new Layout { Source = source, Fairness = Fairness() };
        Describe(layout);
        return layout;
    }

    // ------------------------------------------------------------------ drawing

    bool TryDraw(System.Random rng, int count)
    {
        _pos.Clear(); _rad.Clear(); _hex.Clear();
        IReadOnlyList<HexTile> candidates = _map.ReachableTiles;
        if (candidates.Count == 0) return false;

        float hex = _map.Grid.GameplayHexSize;
        // Each zone gets several tries inside one attempt before the attempt is abandoned.
        for (int z = 0; z < count; z++)
        {
            bool placed = false;
            for (int tries = 0; tries < 40 && !placed; tries++)
            {
                HexTile tile = candidates[rng.Next(candidates.Count)];
                float radius = Mathf.Lerp(_s.minRadius, _s.maxRadius, (float)rng.NextDouble());
                // Jitter inside the hex so zones are not locked to the lattice.
                float jx = ((float)rng.NextDouble() - 0.5f) * hex * 0.6f;
                float jz = ((float)rng.NextDouble() - 0.5f) * hex * 0.6f;
                Vector3 c = tile.Center + new Vector3(jx, 0f, jz);

                if (!InsideArea(c, radius)) continue;
                if (!FarFromBases(c, radius)) continue;
                if (!ClearOfOthers(c, radius)) continue;
                if (!MostlyWalkable(c, radius, out Vector3 grounded)) continue;

                _pos.Add(grounded);
                _rad.Add(radius);
                _hex.Add(tile.Coord);
                placed = true;
            }
            if (!placed) return false;
        }
        return true;
    }

    bool InsideArea(Vector3 c, float r)
    {
        Rect a = _map.Area;
        float m = r + _s.edgeMargin;
        return c.x - m >= a.xMin && c.x + m <= a.xMax && c.z - m >= a.yMin && c.z + m <= a.yMax;
    }

    bool FarFromBases(Vector3 c, float r)
        => Flat(c, _map.RedBase) - r >= _s.minDistanceFromBase && Flat(c, _map.BlueBase) - r >= _s.minDistanceFromBase;

    bool ClearOfOthers(Vector3 c, float r)
    {
        for (int i = 0; i < _pos.Count; i++)
            if (Flat(c, _pos[i]) < r + _rad[i] + _s.minGapBetweenZones) return false;
        return true;
    }

    /// <summary>Centre + three rings of samples; the required share must land on the NavMesh.</summary>
    bool MostlyWalkable(Vector3 c, float r, out Vector3 grounded)
    {
        grounded = c;
        int total = Mathf.Max(9, _s.coverageSamples);
        int perRing = Mathf.Max(4, (total - 1) / 3);
        int onMesh = 0, sampled = 0;

        if (!Sample(c, out Vector3 centreHit)) return false;   // the flag itself must stand on walkable ground
        grounded = centreHit;
        onMesh++; sampled++;

        float[] rings = { 0.35f, 0.7f, 0.95f };
        for (int ring = 0; ring < rings.Length; ring++)
        {
            float rr = r * rings[ring];
            float phase = ring * 0.5f;   // stagger rings so samples do not line up radially
            for (int i = 0; i < perRing; i++)
            {
                float a = (i + phase) / perRing * Mathf.PI * 2f;
                var p = new Vector3(c.x + Mathf.Sin(a) * rr, c.y, c.z + Mathf.Cos(a) * rr);
                sampled++;
                if (Sample(p, out _)) onMesh++;
            }
        }
        return onMesh >= Mathf.CeilToInt(sampled * _s.walkableCoverage);
    }

    static bool Sample(Vector3 p, out Vector3 hitPos)
    {
        p.y = FormationGrounding.SampleGroundY(p, 1 << 6);
        if (NavMesh.SamplePosition(p, out NavMeshHit hit, 2f, NavMesh.AllAreas))
        {
            float dx = hit.position.x - p.x, dz = hit.position.z - p.z;
            if (dx * dx + dz * dz <= 1.5f * 1.5f) { hitPos = hit.position; return true; }
        }
        hitPos = p;
        return false;
    }

    /// <summary>|Σ path(red base → zone) − Σ path(blue base → zone)| / (Σ + Σ). 0 = perfectly fair.</summary>
    float Fairness()
    {
        float red = 0f, blue = 0f;
        for (int i = 0; i < _hex.Count; i++)
        {
            if (_map.TryPathLengths(_hex[i], out float r, out float b)) { red += r; blue += b; }
            else { red += Flat(_pos[i], _map.RedBase); blue += Flat(_pos[i], _map.BlueBase); }
        }
        float sum = red + blue;
        return sum > 1e-3f ? Mathf.Abs(red - blue) / sum : 0f;
    }

    // ------------------------------------------------------------------ pool

    void EnsurePool(int count)
    {
        while (_pool.Count < count)
        {
            CaptureZone template = _pool[0];
            GameObject clone = Object.Instantiate(template.gameObject, _cloneParent);
            clone.name = template.gameObject.name.Split('_')[0] + "_RL" + _pool.Count;
            _pool.Add(clone.GetComponent<CaptureZone>());
        }
    }

    void SortPoolByPosition()
    {
        var idx = new List<int>();
        for (int i = 0; i < _pool.Count; i++) idx.Add(i);
        idx.Sort((a, b) =>
        {
            int byX = _authoredPos[a].x.CompareTo(_authoredPos[b].x);
            return byX != 0 ? byX : _authoredPos[a].z.CompareTo(_authoredPos[b].z);
        });
        var pool = new List<CaptureZone>(); var pos = new List<Vector3>(); var rad = new List<float>();
        foreach (int i in idx) { pool.Add(_pool[i]); pos.Add(_authoredPos[i]); rad.Add(_authoredRadius[i]); }
        _pool.Clear(); _pool.AddRange(pool);
        _authoredPos.Clear(); _authoredPos.AddRange(pos);
        _authoredRadius.Clear(); _authoredRadius.AddRange(rad);
    }

    void Describe(Layout layout)
    {
        IReadOnlyList<CaptureZone> zones = CaptureZoneRegistry.All;
        for (int i = 0; i < zones.Count; i++)
        {
            CaptureZone z = zones[i];
            layout.Zones.Add(new PlacedZone { Label = CaptureZoneRegistry.LabelAt(i), Position = z.transform.position, Radius = z.Radius });
        }
    }

    /// <summary>The authored layout as text — part of map_hash.</summary>
    public string DescribeAuthored()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < _authoredPos.Count; i++)
            sb.Append(_authoredPos[i].x.ToString("F1")).Append(',').Append(_authoredPos[i].z.ToString("F1"))
              .Append(" r").Append(_authoredRadius[i].ToString("F1")).Append(';');
        return sb.ToString();
    }

    static float Flat(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }
}
