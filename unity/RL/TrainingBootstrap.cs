using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// TrainingBootstrap — the only object in the RLTraining scene. It loads the REAL battle level
/// additively, turns it into a training arena (<see cref="TrainingProfile"/>) and hands it to a
/// <see cref="MatchRunner"/>.
///
/// WHY LOAD THE REAL LEVEL INSTEAD OF A TRAINING COPY. A copy of the level drifts the moment the level is
/// edited, and the policy would silently train on last month's map. Loading the level itself means a
/// training build always contains the current map — and when the map changes, map_hash changes with it
/// (which never blocks a resume: maps are variety, RL-DESIGN §8.6).
///
/// HEADLESS is decided by the graphics device, not by the mode: a player started with -nographics has
/// no device and gets every presentation system stripped; the editor and a windowed player keep their
/// visuals so a human can watch.
/// </summary>
public class TrainingBootstrap : MonoBehaviour
{
    [SerializeField] private RLTrainingSettings settings;

    IEnumerator Start()
    {
        if (settings == null)
        {
            Debug.LogError("[TrainingBootstrap] No RLTrainingSettings assigned. Run Tools ▸ RL ▸ Create Training Assets.");
            yield break;
        }

        RLRuntimeConfig config = RLRuntimeConfig.FromEnvironment(settings);
        bool headless = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;
        TrainingProfile.ApplyGlobal(settings, config, headless);

        AsyncOperation load = SceneManager.LoadSceneAsync(settings.levelScene, LoadSceneMode.Additive);
        if (load == null)
        {
            Debug.LogError($"[TrainingBootstrap] Could not load '{settings.levelScene}'. It must be in the build's scene list.");
            yield break;
        }
        yield return load;

        Scene level = SceneManager.GetSceneByName(settings.levelScene);
        SceneManager.SetActiveScene(level);   // spawned units and cloned zones belong to the level
        TrainingProfile.StripScene(level, headless, humanPlay: config.Mode == RLMode.Play,
                                   fogOfWar: settings.fogOfWar);

        // One frame for the level's own Start() calls (HexGrid bake, economy, spawner no-op).
        yield return null;

        var runner = gameObject.AddComponent<MatchRunner>();
        runner.Initialize(settings, config, headless);
    }
}
