using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// TrainingProfile — turns the real battle level into a training arena: fixed-step fast clock, no
/// player input, and (headless) none of the presentation (RL-DESIGN §2.4).
///
/// THE CLOCK. <see cref="Time.captureDeltaTime"/> = 1/ticksPerSecond makes every frame advance the
/// simulation by exactly that much game time, however fast or slow the machine renders, and Unity then
/// runs frames as fast as the CPU allows. That is the speed-up — NOT Time.timeScale. The game's movement
/// code caps one step at 1/30 s (<c>UnitController.MoveDeltaTime</c>), so a large timeScale would make
/// units move SLOWER relative to the match clock and silently change the game being learned. With a
/// fixed 1/30 s step the policy trains on exactly the game a player plays. The trainer's
/// engine_settings (time_scale 1, capture_frame_rate = ticksPerSecond) say the same thing, and
/// <see cref="EnforceClock"/> corrects the engine if the trainer's side channel ever disagrees.
///
/// WHAT IS REMOVED — never anything the simulation reads:
///   always   : player input (SelectionManager, UnitPlacer) — except in RLMode.Play, where the human's
///              side keeps SelectionManager so it can be driven by hand — the scene's own Utility AI and
///              AI-experiment tooling (the runner drives both sides);
///   headless : cameras, audio, HUD, minimap, post-processing, terrain detail, and per unit: animators,
///              riders, slope tilt, markers, archer shot presenters, renderers.
///
/// FOG OF WAR STAYS (<see cref="RLTrainingSettings.fogOfWar"/>). A commander must learn the game a player
/// plays: it observes only what its side has SPOTTED. The VisibilitySystem keeps running — headless it only
/// computes (no fog texture, nothing shown), and it is ticked by the runner once per decision instead of
/// every 0.5 s. Bushes and per-unit concealment are GAMEPLAY (they hide units from spotting), so they are
/// never stripped while fog is on. With fog off the system is disabled and everything reads visible.
/// Logging drops to warnings in players: Health logs four lines per death, which at unthrottled speed
/// would make the player log the bottleneck.
/// </summary>
public static class TrainingProfile
{
    private static int _tps = 30;
    private static bool _realtime;
    private static bool _warnedClock;
    private static bool _fog = true;

    public static void ApplyGlobal(RLTrainingSettings s, RLRuntimeConfig cfg, bool headless)
    {
        _tps = Mathf.Max(1, s.ticksPerSecond);
        // Play mode is a human at the controls — it must run at real time regardless of editorWatchRealtime.
        _realtime = Application.isEditor && ((cfg.Mode == RLMode.Watch && s.editorWatchRealtime) || cfg.Mode == RLMode.Play);

        Application.runInBackground = true;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = _realtime ? _tps : -1;
        EnforceClock();

        if (!Application.isEditor) Debug.unityLogger.filterLogType = LogType.Warning;
        if (headless)
        {
            AudioListener.volume = 0f;
            AudioListener.pause = true;
        }
        if (!s.fogOfWar) Shader.SetGlobalFloat("_FogOfWarEnabled", 0f);
    }

    /// <summary>Re-assert the fixed-step clock (the trainer's engine side channel may have changed it).</summary>
    public static void EnforceClock()
    {
        float want = 1f / _tps;
        bool wrong = !Mathf.Approximately(Time.timeScale, 1f) || !Mathf.Approximately(Time.captureDeltaTime, want);
        if (!wrong) return;
        if (!_warnedClock && Time.frameCount > 5)
        {
            Debug.LogWarning($"[TrainingProfile] Clock was timeScale={Time.timeScale}, captureDeltaTime={Time.captureDeltaTime}; " +
                             $"forcing 1 and 1/{_tps}. Set engine_settings time_scale: 1, capture_frame_rate: {_tps} in the trainer YAML.");
            _warnedClock = true;
        }
        Time.timeScale = 1f;
        Time.captureDeltaTime = want;
    }

    // ------------------------------------------------------------------ scene

    public static void StripScene(Scene level, bool headless, bool humanPlay = false, bool fogOfWar = true)
    {
        _fog = fogOfWar;
        var roots = level.GetRootGameObjects();
        foreach (GameObject root in roots)
        {
            // ---- always: nothing but the runner gives orders (Play mode is the one exception — the
            // human's side needs the same input path the production game uses).
            if (!humanPlay) DisableAll<SelectionManager>(root);
            DisableAll<UnitPlacer>(root);
            DisableAll<UtilityAIController>(root);
            DisableAll<GameAIExperimentManager>(root);
            DisableAll<ArmyDeploymentPlacer>(root);
            DisableAll<ArmyGroupTester>(root);
            if (!fogOfWar) DisableAll<VisibilitySystem>(root);
            else
            {
                // Human play keeps the normal 0.5 s self-tick and drawn fog; every other mode is ticked once
                // per decision by the runner, and a headless build draws nothing.
                foreach (VisibilitySystem v in root.GetComponentsInChildren<VisibilitySystem>(true))
                    v.ConfigureForTraining(present: !headless, manualTick: !humanPlay);
            }

            if (!headless) continue;

            // ---- headless: presentation
            DisableAll<Camera>(root);
            DisableAll<AudioListener>(root);
            DisableAll<AudioSource>(root);
            DisableAll<BattleSoundscape>(root);
            DisableAll<AudioStarter>(root);
            DisableAll<CursorManager>(root);
            DisableAll<FormationPreview>(root);
            DisableAll<PathDrawPreview>(root);
            DisableAll<PlayerViewManager>(root);
            DisableAll<RTSCameraController>(root);
            DisableAll<TeamCameraRig>(root);
            DisableAll<MinimapController>(root);
            DisableAll<MinimapViewIndicator>(root);
            DisableAll<Canvas>(root);
            DisableAll<UnityEngine.EventSystems.EventSystem>(root);
            DisableAll<UnityEngine.Rendering.Volume>(root);

            foreach (Terrain t in root.GetComponentsInChildren<Terrain>(true))
            {
                t.drawTreesAndFoliage = false;
                t.detailObjectDistance = 0f;
            }
            // Bushes and woods hide units from spotting — gameplay, not decoration — so they stay while fog is on.
            if (!fogOfWar)
            {
                foreach (BushVolume b in root.GetComponentsInChildren<BushVolume>(true)) b.gameObject.SetActive(false);
                foreach (ConcealZoneMap m in root.GetComponentsInChildren<ConcealZoneMap>(true)) m.enabled = false;
            }
        }
    }

    // ------------------------------------------------------------------ units

    /// <summary>
    /// Strip one unit's view components. Must run a couple of frames after spawning: UnitController
    /// adds several of them itself in Start.
    /// </summary>
    public static void StripUnit(UnitController u, bool headless)
    {
        if (u == null || !headless) return;
        Disable<UnitAnimator>(u);
        Disable<Animator>(u);
        Disable<MountedRider>(u);
        Disable<UnitSlopeAlign>(u);
        Disable<SelectionIndicator>(u);
        Disable<RulerHeadMark>(u);
        Disable<ReloadIndicator>(u);
        // Archers: the shot's look (clip + visual arrows). The hit is ProjectileScheduler's, so the sim never needs it.
        Disable<ArcherShotPresenter>(u);
        if (!_fog) Disable<UnitConcealment>(u);   // concealment feeds spotting while fog is on
        Disable<AudioSource>(u);
        foreach (Renderer r in u.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
    }

    static void Disable<T>(UnitController u) where T : Component
    {
        foreach (Component c in u.GetComponentsInChildren<T>(true)) SetEnabled(c, false);
    }

    static void DisableAll<T>(GameObject root) where T : Component
    {
        foreach (T c in root.GetComponentsInChildren<T>(true)) SetEnabled(c, false);
    }

    static void SetEnabled(Component c, bool on)
    {
        switch (c)
        {
            case Behaviour b: b.enabled = on; break;
            case Renderer r: r.enabled = on; break;
            case Collider col: col.enabled = on; break;
        }
    }
}
