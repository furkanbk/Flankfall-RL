using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// RLBuild — builds the headless training player (Tools ▸ RL ▸ Build Training Player).
///
/// IMMUTABLE BUILDS (RL-DESIGN §10.6). Output goes to Training/builds/&lt;sim12&gt;-&lt;rules12&gt;/ and an
/// existing folder is never overwritten: a training run resumes against the exact build it was started
/// with, and building a new version of the game never disturbs a run in progress. If the fingerprint
/// is unchanged the build is skipped (the existing one IS this game).
///
/// The build contains two scenes — the RLTraining bootstrap and the real level it loads — and carries
/// its fingerprint twice: in &lt;exe&gt;_Data/StreamingAssets/rl_fingerprint.json (the player logs it with
/// every match) and in &lt;build&gt;/fingerprint.json (the launcher reads it to decide resume vs new run).
/// Training/builds/latest.json points at the newest build.
/// </summary>
public static class RLBuild
{
    public const string ExeName = "StrategyRL";

    static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;
    public static string BuildsRoot => Path.Combine(ProjectRoot, "Training", "builds");

    [MenuItem("Tools/RL/Build Training Player")]
    public static void BuildMenu() => Build(force: false);

    [MenuItem("Tools/RL/Build Training Player (force rebuild)")]
    public static void BuildForceMenu() => Build(force: true);

    public static string Build(bool force)
    {
        RLFingerprintBuilder.Result fp = RLFingerprintBuilder.Compute();
        if (fp.Settings == null)
        {
            Debug.LogError("[RLBuild] No RLTrainingSettings asset. Run Tools ▸ RL ▸ Create Training Assets first.");
            return null;
        }
        if (fp.LevelScenePath == null)
        {
            Debug.LogError($"[RLBuild] Level scene '{fp.Settings.levelScene}' not found.");
            return null;
        }
        if (!File.Exists(Path.Combine(ProjectRoot, RLFingerprintBuilder.TrainingScenePath)))
        {
            Debug.LogError("[RLBuild] Training scene missing. Run Tools ▸ RL ▸ Create Training Assets first.");
            return null;
        }

        // sim + rules identify the GAME; the level hash distinguishes map edits (same game, new map → new
        // build, and the launcher still resumes: maps are variety, RL-DESIGN §8.6).
        string folder = RLFingerprint.Short(fp.SimHash) + "-" + RLFingerprint.Short(fp.RulesHash) + "-" +
                        (string.IsNullOrEmpty(fp.LevelHash) ? "nolevel" : fp.LevelHash.Substring(0, 8));
        string outDir = Path.Combine(BuildsRoot, folder);
        string exe = Path.Combine(outDir, ExeName + ".exe");
        string json = fp.ToJson();

        if (Directory.Exists(outDir) && File.Exists(exe) && !force)
        {
            Debug.Log($"[RLBuild] Build for this fingerprint already exists: {outDir} (use 'force rebuild' to replace).");
            WriteLatest(outDir, fp);
            return outDir;
        }
        if (Directory.Exists(outDir) && force) Directory.Delete(outDir, true);

        var options = new BuildPlayerOptions
        {
            scenes = new[] { RLFingerprintBuilder.TrainingScenePath, fp.LevelScenePath },
            locationPathName = exe,
            target = BuildTarget.StandaloneWindows64,
            targetGroup = BuildTargetGroup.Standalone,
            options = BuildOptions.None,
        };

        Debug.Log($"[RLBuild] Building training player → {outDir}");
        // Training players never contain the multiplayer ring (Multiplayer/03 §2.1): GAME_NET is stripped for
        // the build, and the result is checked — a leak fails the build rather than training on it.
        BuildReport report = NetDefines.WithoutDirtyScenes(() => NetDefines.BuildWithoutNet(() => BuildPipeline.BuildPlayer(options)));
        if (report.summary.result != BuildResult.Succeeded)
        {
            Debug.LogError($"[RLBuild] Build {report.summary.result}: {report.summary.totalErrors} errors.");
            return null;
        }
        int scrubbed = NetDefines.ScrubNetArtifacts(exe);
        if (scrubbed > 0) Debug.Log($"[RLBuild] Removed {scrubbed} inert networking file(s) (native Steam lib, analyzer, build markers).");
        string leaks = NetDefines.FindNetLeaks(exe);
        if (leaks.Length > 0)
        {
            Debug.LogError($"[RLBuild] Training build contains networking code ({leaks}) — deleting it: {outDir}");
            Directory.Delete(outDir, true);
            return null;
        }

        string streaming = Path.Combine(outDir, ExeName + "_Data", "StreamingAssets");
        Directory.CreateDirectory(streaming);
        File.WriteAllText(Path.Combine(streaming, RLFingerprint.FileName), json);
        File.WriteAllText(Path.Combine(outDir, "fingerprint.json"), json);
        WriteLatest(outDir, fp);

        Debug.Log($"[RLBuild] Done in {report.summary.totalTime.TotalSeconds:F0}s, {report.summary.totalSize / (1024 * 1024)} MB: {outDir}");
        return outDir;
    }

    static void WriteLatest(string outDir, RLFingerprintBuilder.Result fp)
    {
        var sb = new StringBuilder();
        sb.Append("{\n");
        JsonText.KV(sb, "build_dir", outDir.Replace('\\', '/')).Append(",\n");
        JsonText.KV(sb, "exe", Path.Combine(outDir, ExeName + ".exe").Replace('\\', '/')).Append(",\n");
        JsonText.KV(sb, "sim_hash", fp.SimHash).Append(",\n");
        JsonText.KV(sb, "rules_hash", fp.RulesHash).Append(",\n");
        JsonText.KV(sb, "obs_hash", fp.ObsHash).Append(",\n");
        JsonText.KV(sb, "obs_shape", fp.ObsShape).Append(",\n");
        JsonText.KV(sb, "level_hash", fp.LevelHash ?? string.Empty).Append(",\n");
        JsonText.KV(sb, "built_at", DateTime.UtcNow.ToString("o")).Append('\n');
        sb.Append("}\n");
        Directory.CreateDirectory(BuildsRoot);
        File.WriteAllText(Path.Combine(BuildsRoot, "latest.json"), sb.ToString());
    }
}
