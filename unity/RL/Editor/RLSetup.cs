using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// RLSetup — Tools ▸ RL ▸ Create Training Assets: creates (only what is missing) the settings asset and
/// the RLTraining bootstrap scene. Idempotent; safe to run again.
///
/// The scene is created ADDITIVELY and closed again, so the scene you have open — even with unsaved
/// changes — is never touched, saved or prompted about.
/// </summary>
public static class RLSetup
{
    [MenuItem("Tools/RL/Create Training Assets")]
    public static void CreateAssets()
    {
        RLTrainingSettings settings = EnsureSettings();
        EnsureTrainingScene(settings);
        AssetDatabase.SaveAssets();
        Debug.Log("[RLSetup] Training assets ready: " + RLFingerprintBuilder.RLSettingsPath + ", " + RLFingerprintBuilder.TrainingScenePath);
    }

    static RLTrainingSettings EnsureSettings()
    {
        var settings = AssetDatabase.LoadAssetAtPath<RLTrainingSettings>(RLFingerprintBuilder.RLSettingsPath);
        if (settings != null) return settings;

        Directory.CreateDirectory(Path.GetDirectoryName(RLFingerprintBuilder.RLSettingsPath));
        settings = ScriptableObject.CreateInstance<RLTrainingSettings>();
        AssetDatabase.CreateAsset(settings, RLFingerprintBuilder.RLSettingsPath);
        return settings;
    }

    /// <summary>
    /// Tools ▸ RL ▸ Update Play Model From Latest Checkpoint — copies the most recently written
    /// Commander.onnx out of Training/results/&lt;run&gt;/ (skipping eval runs) into the project as a
    /// ModelAsset and assigns it to RLTrainingSettings.playModel, so RLMode.Play always has something
    /// to test against without hand-wiring an asset reference after every training session.
    /// </summary>
    [MenuItem("Tools/RL/Update Play Model From Latest Checkpoint")]
    public static void UpdatePlayModel()
    {
        RLTrainingSettings settings = AssetDatabase.LoadAssetAtPath<RLTrainingSettings>(RLFingerprintBuilder.RLSettingsPath);
        if (settings == null)
        {
            Debug.LogError("[RLSetup] No RLTrainingSettings asset. Run Tools ▸ RL ▸ Create Training Assets first.");
            return;
        }

        string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;
        string resultsDir = Path.Combine(projectRoot, "Training", "results");
        string source = FindLatestCheckpoint(resultsDir);
        if (source == null)
        {
            Debug.LogError($"[RLSetup] No Commander.onnx found under {resultsDir}. Train at least one checkpoint first.");
            return;
        }

        const string destDir = "Assets/Data/RL/TrainedModels";
        const string destPath = destDir + "/CommanderPlay.onnx";
        Directory.CreateDirectory(destDir);
        File.Copy(source, destPath, overwrite: true);
        AssetDatabase.ImportAsset(destPath, ImportAssetOptions.ForceUpdate);

        var model = AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>(destPath);
        if (model == null)
        {
            Debug.LogError($"[RLSetup] Copied {source} to {destPath} but Unity did not import it as a ModelAsset.");
            return;
        }

        var so = new SerializedObject(settings);
        so.FindProperty("playModel").objectReferenceValue = model;
        so.ApplyModifiedProperties();
        AssetDatabase.SaveAssets();
        Debug.Log($"[RLSetup] Play model updated from {source}.");
    }

    /// <summary>Newest Commander.onnx directly under a run folder (not results/eval/...-eval-...), by file write time.</summary>
    static string FindLatestCheckpoint(string resultsDir)
    {
        if (!Directory.Exists(resultsDir)) return null;
        string best = null;
        System.DateTime bestTime = System.DateTime.MinValue;
        foreach (string runDir in Directory.GetDirectories(resultsDir))
        {
            if (Path.GetFileName(runDir).Contains("-eval-")) continue;
            string onnx = Path.Combine(runDir, "Commander.onnx");
            if (!File.Exists(onnx)) continue;
            System.DateTime t = File.GetLastWriteTimeUtc(onnx);
            if (t > bestTime) { bestTime = t; best = onnx; }
        }
        return best;
    }

    static void EnsureTrainingScene(RLTrainingSettings settings)
    {
        string path = RLFingerprintBuilder.TrainingScenePath;
        if (File.Exists(path)) return;

        Directory.CreateDirectory(Path.GetDirectoryName(path));
        Scene previousActive = SceneManager.GetActiveScene();
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

        var go = new GameObject("RLTraining");
        SceneManager.MoveGameObjectToScene(go, scene);
        var boot = go.AddComponent<TrainingBootstrap>();
        var so = new SerializedObject(boot);
        so.FindProperty("settings").objectReferenceValue = settings;
        so.ApplyModifiedPropertiesWithoutUndo();

        EditorSceneManager.SaveScene(scene, path);
        EditorSceneManager.CloseScene(scene, true);
        if (previousActive.IsValid()) SceneManager.SetActiveScene(previousActive);
    }
}
