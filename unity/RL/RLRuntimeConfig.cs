using System;
using System.IO;
using UnityEngine;

/// <summary>
/// RLRuntimeConfig — what THIS player process was asked to do, read once from the command line.
///
/// The Python launcher starts every headless player with a few <c>--rl-*</c> arguments (mlagents-learn
/// forwards them via <c>--env-args</c>). In the editor there is no command line, so the defaults come
/// from <see cref="RLTrainingSettings"/>. Everything downstream reads this object, never the raw args.
///
///   --rl-mode selfplay|eval|record|canary|watch
///   --rl-matches N        quit after N matches (0 = never; record/canary/eval need it)
///   --rl-seed S           base seed; match k uses S + k (default: time-based, logged either way)
///   --rl-log-root PATH    where match logs, trajectories, demos and canary results are written
///   --rl-run-id ID        training run the matches belong to (telemetry only)
///   --rl-layout random|authored   zone layout policy (eval defaults to authored = the held-out map)
///   --rl-traj-rate F      override the self-play trajectory sample rate
///   --rl-match-seconds N / --rl-budget N / --rl-zones N
///                         fixed episode settings for the non-curriculum modes (record/eval/canary/watch): lets
///                         demonstrations be recorded at each curriculum STAGE the policy actually trains on
///   --rl-red-style S / --rl-blue-style S   rush|bait|raider — force that side's scripted STYLE (duel, eval, record);
///                         otherwise styles are rolled per match from RLTrainingSettings.scriptedStyleWeights
///   --rl-red-buy artillery / --rl-blue-buy artillery   that side's scripted commander buys ONLY artillery (saving
///                         up for it), instead of its balanced mix — a balance experiment for duels (19.10)
/// </summary>
public sealed class RLRuntimeConfig
{
    public RLMode Mode;
    public int MatchLimit;
    public int BaseSeed;
    public bool SeedGiven;
    public string LogRoot;
    public string RunId;
    public bool ForceAuthoredLayout;
    public bool ForceRandomLayout;
    public float TrajectorySampleRate;
    /// <summary>Episode overrides for non-curriculum modes (-1 = use the defaults). See --rl-match-seconds etc.</summary>
    public int MatchSecondsOverride = -1, BudgetOverride = -1, ZoneCountOverride = -1;
    public TeamType PlayHumanTeam;

    /// <summary>A scripted style forced per side from the command line (null = not forced).</summary>
    public readonly ScriptedStyle?[] ForcedStyle = new ScriptedStyle?[2];
    /// <summary>Per side: the scripted commander buys only artillery (--rl-red-buy / --rl-blue-buy artillery).</summary>
    public readonly bool[] ArtilleryOnlyBuy = new bool[2];
    /// <summary>The scripted style each side plays in the CURRENT match (set by MatchRunner at match start).</summary>
    public readonly ScriptedStyle[] StyleThisMatch = { ScriptedStyle.Rush, ScriptedStyle.Rush };
    public ScriptedStyle StyleOf(TeamType team) => StyleThisMatch[(int)team];
    public static readonly string[] StyleKeys = { "rush", "bait", "raider" };

    /// <summary>Self-play: the side the scripted commander plays in the CURRENT match (null = pure self-play).
    /// Set by <see cref="MatchRunner"/> at match start (<see cref="RLTrainingSettings.scriptedOpponentFraction"/>).</summary>
    public TeamType? ScriptedSideThisMatch;

    /// <summary>True when the scripted commander drives this team (no trainer involved).</summary>
    public bool IsScripted(TeamType team) => Mode switch
    {
        RLMode.SelfPlay => ScriptedSideThisMatch.HasValue && ScriptedSideThisMatch.Value == team,
        RLMode.Eval => team == TeamType.Blue,
        RLMode.Play => false,
        RLMode.Watch => !WatchWithModel,
        _ => true
    };

    /// <summary>Watch mode only: both sides run the trained play model instead of the scripted commander.
    /// Set by <see cref="MatchRunner"/> when the scene holds an <see cref="RLDecisionOverlay"/> asking for it
    /// (the showcase / recording setup) — never from the command line, so training runs are unaffected.</summary>
    public bool WatchWithModel;

    /// <summary>True for the team a human plays in <see cref="RLMode.Play"/> — it gets no agent at all;
    /// normal SelectionManager/CommandBus input drives it, same as the production game.</summary>
    public bool IsHuman(TeamType team) => Mode == RLMode.Play && team == PlayHumanTeam;

    public bool RecordsDemonstrations => Mode == RLMode.Record;

    public static RLRuntimeConfig FromEnvironment(RLTrainingSettings settings)
    {
        var c = new RLRuntimeConfig
        {
            Mode = Application.isEditor ? settings.editorMode : RLMode.SelfPlay,
            TrajectorySampleRate = settings.trajectorySampleRate,
            LogRoot = DefaultLogRoot(),
            RunId = string.Empty,
            PlayHumanTeam = settings.playHumanTeam,
        };

        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string next = i + 1 < args.Length ? args[i + 1] : null;
            switch (a)
            {
                case "--rl-mode":
                    if (next != null && TryParseMode(next, out RLMode m)) { c.Mode = m; i++; }
                    break;
                case "--rl-matches":
                    if (int.TryParse(next, out int n)) { c.MatchLimit = Mathf.Max(0, n); i++; }
                    break;
                case "--rl-seed":
                    if (int.TryParse(next, out int s)) { c.BaseSeed = s; c.SeedGiven = true; i++; }
                    break;
                case "--rl-log-root":
                    if (!string.IsNullOrEmpty(next)) { c.LogRoot = next; i++; }
                    break;
                case "--rl-run-id":
                    if (!string.IsNullOrEmpty(next)) { c.RunId = next; i++; }
                    break;
                case "--rl-layout":
                    if (next == "authored") c.ForceAuthoredLayout = true;
                    else if (next == "random") c.ForceRandomLayout = true;
                    i++;
                    break;
                case "--rl-match-seconds":
                    if (int.TryParse(next, out int ms)) { c.MatchSecondsOverride = Mathf.Max(10, ms); i++; }
                    break;
                case "--rl-budget":
                    if (int.TryParse(next, out int b)) { c.BudgetOverride = Mathf.Max(1, b); i++; }
                    break;
                case "--rl-zones":
                    if (int.TryParse(next, out int z)) { c.ZoneCountOverride = Mathf.Max(0, z); i++; }
                    break;
                case "--rl-red-style":
                case "--rl-blue-style":
                    if (TryParseStyle(next, out ScriptedStyle st)) { c.ForcedStyle[a == "--rl-red-style" ? 0 : 1] = st; i++; }
                    break;
                case "--rl-red-buy":
                case "--rl-blue-buy":
                    if (next == "artillery") { c.ArtilleryOnlyBuy[a == "--rl-red-buy" ? 0 : 1] = true; i++; }
                    else if (next == "balanced") i++;
                    break;
                case "--rl-traj-rate":
                    if (float.TryParse(next, System.Globalization.NumberStyles.Float,
                                       System.Globalization.CultureInfo.InvariantCulture, out float r))
                    { c.TrajectorySampleRate = Mathf.Clamp01(r); i++; }
                    break;
            }
        }

        if (!c.SeedGiven)
            c.BaseSeed = c.Mode == RLMode.Canary ? 12345 : (int)(DateTime.UtcNow.Ticks & 0x7FFFFFFF) ^ System.Diagnostics.Process.GetCurrentProcess().Id;
        if ((c.Mode == RLMode.Eval || c.Mode == RLMode.Play) && !c.ForceRandomLayout) c.ForceAuthoredLayout = true;
        return c;
    }

    static bool TryParseMode(string s, out RLMode mode)
    {
        switch (s.ToLowerInvariant())
        {
            case "selfplay": mode = RLMode.SelfPlay; return true;
            case "eval":     mode = RLMode.Eval;     return true;
            case "record":   mode = RLMode.Record;   return true;
            case "canary":   mode = RLMode.Canary;   return true;
            case "watch":    mode = RLMode.Watch;    return true;
            case "play":     mode = RLMode.Play;     return true;
            case "duel":     mode = RLMode.Duel;     return true;
        }
        mode = RLMode.SelfPlay;
        return false;
    }

    static bool TryParseStyle(string s, out ScriptedStyle style)
    {
        int i = s == null ? -1 : System.Array.IndexOf(StyleKeys, s.ToLowerInvariant());
        style = i >= 0 ? (ScriptedStyle)i : ScriptedStyle.Rush;
        return i >= 0;
    }

    /// <summary>
    /// Editor: &lt;project&gt;/Training/logs. Build: next to the player (the launcher always passes
    /// --rl-log-root, so this is only a fallback for a hand-started player).
    /// </summary>
    static string DefaultLogRoot()
    {
        string projectOrPlayer = Directory.GetParent(Application.dataPath)?.FullName ?? ".";
        return Application.isEditor
            ? Path.Combine(projectOrPlayer, "Training", "logs")
            : Path.Combine(projectOrPlayer, "rl_logs");
    }

    public static string ModeKey(RLMode mode) => mode switch
    {
        RLMode.SelfPlay => "selfplay",
        RLMode.Eval => "eval",
        RLMode.Record => "record",
        RLMode.Canary => "canary",
        RLMode.Play => "play",
        RLMode.Duel => "duel",
        _ => "watch"
    };
}
