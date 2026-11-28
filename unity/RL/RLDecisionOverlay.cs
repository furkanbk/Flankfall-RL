using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// RLDecisionOverlay — a presentation-only view of what the RL commander decides, for screenshots and the
/// pitch-deck "watch it decide" video. Drop it in the RLTraining scene (or a copy) and press Play in
/// <see cref="RLMode.Watch"/>.
///
/// WHAT IT SHOWS (Game view, so Unity Recorder captures it):
///   • the focus army's 61-hex decision disc (<see cref="CommanderObsLayout.Disc"/>) at the moment it decided:
///     legal cells tinted gold, masked cells (off-map / unwalkable — exactly the agent's action mask) greyed,
///     the chosen target filled solid with a line from the army to it;
///   (the whole gameplay hex "board" is HexGrid's own runtime overlay — HexGrid.runtimeOverlay);
///   • a caption with the focus army's latest decision and a rolling log of every army's decisions.
///
/// HOW IT HOOKS IN: it only listens to <see cref="CommanderAgent.Decided"/>. Nothing in the simulation reads it,
/// so it cannot change play, rewards or any hash. With <see cref="WatchWithTrainedModel"/> on, Watch mode runs the
/// trained play model on BOTH sides (see <see cref="MatchRunner"/>) so the video shows the policy, not the teacher.
/// </summary>
public class RLDecisionOverlay : MonoBehaviour
{
    [Header("Match")]
    [Tooltip("Watch mode runs RLTrainingSettings.playModel on both sides instead of the scripted commander.")]
    [SerializeField] private bool watchWithTrainedModel = true;
    public bool WatchWithTrainedModel => watchWithTrainedModel;
    [Tooltip("Zones per match in the showcase (0 = the normal random count). More zones = more contested ground.")]
    [SerializeField] private int zoneCount = 5;
    public int ZoneCount => zoneCount;

    [Header("What to draw")]
    [SerializeField] private TeamType focusTeam = TeamType.Red;
    [SerializeField] private bool drawDisc = true;
    [SerializeField] private bool showCaptions = true;
    [SerializeField] private float lineLift = 0.6f;

    [Header("Camera")]
    [SerializeField] private bool followFocusArmy = true;
    [SerializeField] private float cameraHeight = 95f;
    [SerializeField] private float cameraBack = 70f;
    [SerializeField] private float cameraSmoothing = 2.5f;
    [Tooltip("Hide the game's own HUD canvases so the frame shows only the battlefield and this overlay.")]
    [SerializeField] private bool hideGameHud = true;

    [Header("Colours")]
    [SerializeField] private Color legalFill = new Color(0.95f, 0.75f, 0.30f, 0.20f);
    [SerializeField] private Color legalEdge = new Color(1.00f, 0.85f, 0.45f, 0.85f);
    [SerializeField] private Color maskedFill = new Color(0.10f, 0.10f, 0.10f, 0.45f);
    [SerializeField] private Color targetFill = new Color(1.00f, 0.72f, 0.15f, 0.75f);
    [SerializeField] private Color selfEdge = new Color(1f, 1f, 1f, 0.95f);

    // ------------------------------------------------------------------ state

    private struct Decision
    {
        public float Time;
        public TeamType Team;
        public int ArmyId;
        public HexCoord Hex;
        public int Type, Cell, Formation, Purchase;
        public bool[] Legal;
    }

    [Tooltip("Hand the camera to another acting army after the focus army has held this many decisions in a row.")]
    [SerializeField] private int handOverAfterHolds = 3;
    [Tooltip("Only follow armies of at least this many units (a lone commander or gun is hard to see).")]
    [SerializeField] private int minFocusArmySize = 5;
    [Tooltip("Draw the battlefield without the fog-of-war darkening (presentation only: spotting rules still apply).")]
    [SerializeField] private bool hideFogVisuals = true;

    [Header("Director (event shots)")]
    [Tooltip("Cut the camera to interesting moments: a zone being RE-captured from the enemy, and cavalry attacking an " +
             "enemy army in its flank while that army is already fighting. Each moment is logged to ShowcaseEvents.")]
    [SerializeField] private bool director = false;
    [SerializeField] private float shotHoldSeconds = 10f;
    [SerializeField] private float shotCameraHeight = 70f;
    [SerializeField] private float shotCameraBack = 50f;

    /// <summary>Moments the director caught, as "t=SECONDS kind text" (game time) — used to cut clips afterwards.</summary>
    public static readonly List<string> ShowcaseEvents = new List<string>();

    private enum Shot { None, Recapture, Flank }
    private Shot _shot;
    private float _shotUntil;
    private CaptureZone _shotZone;
    private AIArmy _shotCav, _shotVictim;
    private Text _banner;
    private Canvas _canvas;
    private readonly Dictionary<CaptureZone, int> _lastOwner = new Dictionary<CaptureZone, int>();

    private int _focusHolds;
    private CommanderAgent _focus;
    private Decision _focusDecision;
    private bool _hasFocusDecision;
    private readonly List<Decision> _log = new List<Decision>(8);
    private Material _mat;
    private Text _caption, _logText, _title;
    private readonly Vector3[] _corners = new Vector3[6];

    void OnEnable() => CommanderAgent.Decided += OnDecided;
    void OnDisable() => CommanderAgent.Decided -= OnDecided;

    // ------------------------------------------------------------------ decisions

    void OnDecided(CommanderAgent agent, HexCoord hex, int[] a)
    {
        var runner = FindAnyObjectByType<MatchRunner>();
        if (runner == null || agent.Army == null) return;

        var d = new Decision
        {
            Time = Time.time, Team = agent.Team, ArmyId = agent.Army.Id, Hex = hex,
            Type = a[0], Cell = a[1], Formation = a[2], Purchase = a[3],
        };

        // Focus: an army of the focus team that is doing something. Keep it while it lives and keeps acting; after
        // `handOverAfterHolds` holds in a row, hand the camera to the next focus-team army that issues an order.
        bool acting = d.Type != (int)CommanderObsLayout.ActionType.Hold;
        if (agent == _focus) _focusHolds = acting ? 0 : _focusHolds + 1;
        bool focusDead = _focus == null || _focus.Army == null || !_focus.Army.IsAlive;
        bool bigEnough = agent.Army.Count >= minFocusArmySize;
        if (director) TryStartFlankShot(agent, hex, a);
        bool shotOwnsFocus = director && _shot != Shot.None;
        if (!shotOwnsFocus && agent.Team == focusTeam && acting && bigEnough && agent != _focus && (focusDead || _focusHolds >= handOverAfterHolds))
        {
            _focus = agent;
            _focusHolds = 0;
        }

        if (agent == _focus)
        {
            HexCoord[] disc = CommanderObsLayout.Disc;
            d.Legal = new bool[disc.Length];
            for (int i = 0; i < disc.Length; i++)
            {
                var abs = new HexCoord(hex.q + disc[i].q, hex.r + disc[i].r);
                d.Legal[i] = i == CommanderObsLayout.SelfCellIndex || (runner.Grid.Contains(abs) && runner.Map.Walkable(abs));
            }
            _focusDecision = d;
            _hasFocusDecision = true;
        }

        // The log keeps decisions that change something (holding every second would drown it).
        if (d.Type != (int)CommanderObsLayout.ActionType.Hold || d.Purchase > 0)
        {
            _log.Add(d);
            if (_log.Count > 6) _log.RemoveAt(0);
        }
        RefreshText();
    }

    // ------------------------------------------------------------------ camera

    void LateUpdate()
    {
        if (hideGameHud && Time.frameCount % 15 == 0) HideHud();
        if (hideFogVisuals)
        {
            Shader.SetGlobalFloat("_FogOfWarEnabled", 0f);
            if (VisibilitySystem.Instance != null) VisibilitySystem.Instance.HideUnseenEnemies = false;
        }
        if (hideGameHud && _tookCamera) DisableCameraRigs();   // a new match re-enables them
        if (director) UpdateDirector();
        if (_canvas != null && (_canvas.worldCamera == null || !_canvas.worldCamera.isActiveAndEnabled))
            _canvas.worldCamera = GameViewCamera();

        Vector3 target;
        float height = cameraHeight, back = cameraBack;
        if (director && _shot == Shot.Recapture && _shotZone != null)
        {
            target = _shotZone.transform.position; height = shotCameraHeight; back = shotCameraBack;
        }
        else if (director && _shot == Shot.Flank && _shotCav != null && _shotCav.IsAlive && _shotVictim != null && _shotVictim.IsAlive)
        {
            target = (_shotCav.Center + _shotVictim.Center) * 0.5f; height = shotCameraHeight; back = shotCameraBack;
        }
        else
        {
            if (!followFocusArmy || _focus == null || _focus.Army == null || !_focus.Army.IsAlive) return;
            target = _focus.Army.Center;
        }
        Camera cam = GameViewCamera();
        if (cam == null) return;
        if (!_tookCamera)
        {
            // The player camera rigs move the camera every frame; the overlay owns it while following.
            DisableCameraRigs();
            _tookCamera = true;
        }
        Vector3 want = target + new Vector3(0f, height, -back);
        cam.transform.position = Vector3.Lerp(cam.transform.position, want, 1f - Mathf.Exp(-cameraSmoothing * Time.deltaTime));
        cam.transform.rotation = Quaternion.Slerp(cam.transform.rotation,
            Quaternion.LookRotation(target - want, Vector3.up), 1f - Mathf.Exp(-cameraSmoothing * Time.deltaTime));
    }

    private bool _tookCamera;

    // ------------------------------------------------------------------ director

    void UpdateDirector()
    {
        // Zones: a zone owned by one side with the OTHER side's capture bar rising = a recapture in progress.
        foreach (CaptureZone z in CaptureZoneRegistry.All)
        {
            if (z == null) continue;
            int owner = z.OwnerRaw;
            if (_lastOwner.TryGetValue(z, out int before) && before != owner && before >= 0 && owner >= 0)
            {
                string text = $"{TeamName((TeamType)owner)} recaptured zone {z.Label} from {TeamName((TeamType)before)}";
                LogEvent("recapture", text);
                if (_shot == Shot.Recapture && _shotZone == z) { SetBanner(text); _shotUntil = Time.time + 4f; }
            }
            _lastOwner[z] = owner;

            bool retaking = z.HasOwner && z.HasProgress && z.ProgressTeam != z.Owner && z.Progress > 0.05f;
            if (retaking && _shot == Shot.None)
            {
                _shot = Shot.Recapture; _shotZone = z; _shotUntil = Time.time + shotHoldSeconds;
                _focus = NearestAgent(z.ProgressTeam, z.transform.position) ?? _focus;
                SetBanner($"{TeamName(z.ProgressTeam)} is retaking zone {z.Label} from {TeamName(z.Owner)}");
                LogEvent("recapture_start", $"zone {z.Label} {TeamName(z.Owner)} -> {TeamName(z.ProgressTeam)}");
            }
            if (_shot == Shot.Recapture && _shotZone == z && retaking) _shotUntil = Mathf.Max(_shotUntil, Time.time + 2f);
        }

        if (_shot == Shot.Flank && _shotCav != null && _shotCav.AnyInCombat) _shotUntil = Mathf.Max(_shotUntil, Time.time + 2f);
        if (_shot != Shot.None && Time.time > _shotUntil) { _shot = Shot.None; SetBanner(""); }
    }

    /// <summary>Cavalry ordered to attack an enemy army that is already fighting, from its side or rear.</summary>
    void TryStartFlankShot(CommanderAgent agent, HexCoord hex, int[] a)
    {
        if (_shot == Shot.Flank || a[0] != (int)CommanderObsLayout.ActionType.Attack) return;
        AIArmy cav = agent.Army;
        if (cav == null || !cav.IsAlive || !IsCavalry(cav)) return;
        HexCoord off = CommanderObsLayout.Disc[Mathf.Clamp(a[1], 0, CommanderObsLayout.Disc.Length - 1)];
        Vector3 aim = HexGrid.Instance.HexToWorld(new HexCoord(hex.q + off.q, hex.r + off.r));
        AIArmy victim = null; float best = float.MaxValue;
        foreach (AIArmy e in ArmyRegistry.Armies)
        {
            if (e.Team == cav.Team || !e.IsAlive) continue;
            float dd = (e.Center - aim).sqrMagnitude;
            if (dd < best) { best = dd; victim = e; }
        }
        if (victim == null || !victim.AnyInCombat) return;
        Vector3 facing = Vector3.zero;
        foreach (UnitController u in victim.Units) if (u != null) facing += u.transform.forward;
        Vector3 toCav = cav.Center - victim.Center; toCav.y = 0f; facing.y = 0f;
        if (facing.sqrMagnitude < 1e-4f || toCav.sqrMagnitude < 1e-4f) return;
        float frontness = Vector3.Dot(facing.normalized, toCav.normalized);   // 1 = head-on, <0.4 = side or rear
        if (frontness > 0.4f) return;

        _shot = Shot.Flank; _shotCav = cav; _shotVictim = victim; _shotUntil = Time.time + shotHoldSeconds;
        _focus = agent;
        string text = $"{TeamName(cav.Team)} cavalry hits {TeamName(victim.Team)} army {victim.Id} in the " +
                      (frontness < -0.4f ? "rear" : "flank") + " while it fights";
        SetBanner(text);
        LogEvent("flank", text);
    }

    static bool IsCavalry(AIArmy army)
    {
        int cav = 0, n = 0;
        foreach (UnitController u in army.Units) { if (u == null) continue; n++; if (u.Class == UnitClass.Cavalry) cav++; }
        return n > 0 && cav * 2 >= n;
    }

    CommanderAgent NearestAgent(TeamType team, Vector3 p)
    {
        CommanderAgent best = null; float bd = float.MaxValue;
        foreach (CommanderAgent ag in FindObjectsByType<CommanderAgent>(FindObjectsSortMode.None))
        {
            if (ag.Team != team || ag.Army == null || !ag.Army.IsAlive) continue;
            float d = (ag.Army.Center - p).sqrMagnitude;
            if (d < bd) { bd = d; best = ag; }
        }
        return best;
    }

    static string TeamName(TeamType t) => t == TeamType.Red ? "RED" : "BLUE";

    static void LogEvent(string kind, string text)
    {
        string line = $"t={Time.time:0.00} {kind} {text}";
        ShowcaseEvents.Add(line);
        Debug.Log("[Showcase] " + line);
    }

    void SetBanner(string text)
    {
        if (_banner == null) return;
        _banner.text = text;
    }

    /// <summary>The camera that draws the Game view: enabled, on screen, highest depth.</summary>
    static Camera GameViewCamera()
    {
        Camera best = null;
        foreach (Camera c in Camera.allCameras)
            if (c.targetTexture == null && (best == null || c.depth > best.depth)) best = c;
        return best;
    }

    static void DisableCameraRigs()
    {
        foreach (var c in FindObjectsByType<RTSCameraController>(FindObjectsSortMode.None)) if (c.enabled) c.enabled = false;
        foreach (var c in FindObjectsByType<TeamCameraRig>(FindObjectsSortMode.None)) if (c.enabled) c.enabled = false;
    }

    void HideHud()
    {
        foreach (Canvas c in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            if (c.isRootCanvas && !c.transform.IsChildOf(transform)) c.enabled = false;
        // Its IMGUI "Playing: Blue — switch (Tab)" label is not a canvas.
        foreach (PlayerViewManager p in FindObjectsByType<PlayerViewManager>(FindObjectsSortMode.None)) p.enabled = false;
    }

    // ------------------------------------------------------------------ drawing

    void OnRenderObject()
    {
        HexGrid grid = HexGrid.Instance;
        if (!Application.isPlaying || grid == null) return;
        EnsureMaterial();
        float size = grid.GameplayHexSize;

        if (!drawDisc || !_hasFocusDecision) return;
        HexCoord[] disc = CommanderObsLayout.Disc;
        HexCoord at = _focusDecision.Hex;

        _mat.SetPass(0);
        GL.PushMatrix();
        GL.Begin(GL.TRIANGLES);
        for (int i = 0; i < disc.Length; i++)
        {
            var abs = new HexCoord(at.q + disc[i].q, at.r + disc[i].r);
            Color fill = i == _focusDecision.Cell ? targetFill : _focusDecision.Legal[i] ? legalFill : maskedFill;
            Fill(grid, abs, size * 0.97f, fill);
        }
        GL.End();

        GL.Begin(GL.LINES);
        for (int i = 0; i < disc.Length; i++)
        {
            var abs = new HexCoord(at.q + disc[i].q, at.r + disc[i].r);
            if (!_focusDecision.Legal[i]) continue;
            GL.Color(i == CommanderObsLayout.SelfCellIndex ? selfEdge : legalEdge);
            Outline(grid, abs, size);
        }
        // Army → chosen cell.
        if (_focusDecision.Cell != CommanderObsLayout.SelfCellIndex && _focus != null && _focus.Army != null && _focus.Army.IsAlive)
        {
            HexCoord t = new HexCoord(at.q + disc[_focusDecision.Cell].q, at.r + disc[_focusDecision.Cell].r);
            GL.Color(targetFill);
            Vector3 a = Lift(_focus.Army.Center), b = Lift(Center(grid, t));
            GL.Vertex(a); GL.Vertex(b);
        }
        GL.End();
        GL.PopMatrix();
    }

    Vector3 Center(HexGrid grid, HexCoord c) => grid.TryGetTile(c, out HexTile t) ? t.Center : grid.HexToWorld(c);

    Vector3 Lift(Vector3 p) { p.y += lineLift; return p; }

    void Outline(HexGrid grid, HexCoord c, float size)
    {
        HexGrid.HexCorners(Lift(Center(grid, c)), size, _corners);
        for (int k = 0; k < 6; k++) { GL.Vertex(_corners[k]); GL.Vertex(_corners[(k + 1) % 6]); }
    }

    void Fill(HexGrid grid, HexCoord c, float size, Color col)
    {
        Vector3 centre = Lift(Center(grid, c));
        HexGrid.HexCorners(centre, size, _corners);
        GL.Color(col);
        for (int k = 0; k < 6; k++) { GL.Vertex(centre); GL.Vertex(_corners[k]); GL.Vertex(_corners[(k + 1) % 6]); }
    }

    void EnsureMaterial()
    {
        if (_mat != null) return;
        _mat = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
        _mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        _mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
        _mat.SetInt("_ZWrite", 0);
        _mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
    }

    // ------------------------------------------------------------------ captions

    void Start()
    {
        if (!showCaptions) return;
        var canvasGo = new GameObject("RLDecisionOverlay Canvas", typeof(Canvas), typeof(CanvasScaler));
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.GetComponent<Canvas>();
        // Screen Space - CAMERA, not Overlay: Unity Recorder's camera input renders at full output resolution but
        // cannot capture Overlay canvases under URP, so the captions are drawn through the camera instead.
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = GameViewCamera();
        canvas.planeDistance = 1f;
        canvas.sortingOrder = 500;
        _canvas = canvas;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);

        _title = MakeText(canvas.transform, new Vector2(0, 1), new Vector2(40, -36), new Vector2(900, 60), 34, TextAnchor.UpperLeft);
        _title.text = "INSIDE THE AI  ·  one decision per army, every second";
        _caption = MakeText(canvas.transform, new Vector2(0.5f, 0), new Vector2(0, 60), new Vector2(1500, 110), 36, TextAnchor.LowerCenter);
        _logText = MakeText(canvas.transform, new Vector2(1, 1), new Vector2(-40, -36), new Vector2(620, 330), 24, TextAnchor.UpperRight);
        _banner = MakeText(canvas.transform, new Vector2(0.5f, 1), new Vector2(0, -110), new Vector2(1500, 70), 44, TextAnchor.UpperCenter);
        _banner.color = new Color(1f, 0.82f, 0.35f);
        _banner.text = "";
        RefreshText();
    }

    Text MakeText(Transform parent, Vector2 anchor, Vector2 pos, Vector2 size, int fontSize, TextAnchor align)
    {
        var go = new GameObject("Text", typeof(RectTransform), typeof(Text), typeof(Outline));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = anchor;
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        var t = go.GetComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = fontSize;
        t.alignment = align;
        t.color = new Color(1f, 0.93f, 0.78f);
        t.supportRichText = true;
        var o = go.GetComponent<Outline>();
        o.effectColor = new Color(0, 0, 0, 0.85f);
        o.effectDistance = new Vector2(2, -2);
        return t;
    }

    void RefreshText()
    {
        if (_caption != null)
            _caption.text = _hasFocusDecision ? Describe(_focusDecision, true) : "waiting for the first decision…";
        if (_logText != null)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = _log.Count - 1; i >= 0; i--) sb.AppendLine(Describe(_log[i], false));
            _logText.text = sb.ToString();
        }
    }

    static string Describe(Decision d, bool full)
    {
        HexCoord off = CommanderObsLayout.Disc[Mathf.Clamp(d.Cell, 0, CommanderObsLayout.Disc.Length - 1)];
        string team = d.Team == TeamType.Red ? "<color=#ff8a7a>RED</color>" : "<color=#8ab8ff>BLUE</color>";
        string type = CommanderObsLayout.ActionTypeKeys[Mathf.Clamp(d.Type, 0, CommanderObsLayout.ActionTypeCount - 1)].ToUpperInvariant();
        string form = CommanderObsLayout.FormationKeys[Mathf.Clamp(d.Formation, 0, CommanderObsLayout.FormationCount - 1)];
        string target = d.Cell == CommanderObsLayout.SelfCellIndex ? "here" : $"hex ({off.q:+0;-0;0}, {off.r:+0;-0;0})";
        string buy = d.Purchase > 0 ? $"  ·  buy card {d.Purchase}" : "";
        if (!full) return $"{d.Time:0.0}s  {team} army {d.ArmyId}  {type} → {target}{buy}";
        int legal = 0;
        if (d.Legal != null) foreach (bool l in d.Legal) if (l) legal++;
        return $"{team} army {d.ArmyId}:  <b>{type}</b> → {target}  ·  formation {form}{buy}\n" +
               $"<size=26>chosen from {legal} legal of 61 hexes  ·  4 × 61 × 4 × 5 = 4,880 possible orders</size>";
    }
}
