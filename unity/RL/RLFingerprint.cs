using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

/// <summary>
/// RLFingerprint — the four hashes that say which GAME a training match was played in (RL-DESIGN §9):
///
///   sim_hash    gameplay CODE      (build time — source files, Unity version, package lock)
///   rules_hash  gameplay DATA      (build time — ScriptableObjects, unit prefabs, zone prefab, project
///                                   physics/time settings, the dynamics part of the RL settings)
///   obs_hash    what the policy sees and does (<see cref="CommanderObsLayout.Describe"/>)
///   map_hash    the level's static layout (runtime — reachable hexes, bases, authored zones)
///
/// sim and rules are computed by the editor (RLFingerprintBuilder) because only the editor can read
/// source files and assets. A BUILD carries them in StreamingAssets/rl_fingerprint.json, written at
/// build time; the launcher reads the same file to decide resume vs. new run. In EDITOR play there is
/// no build, so the editor registers <see cref="EditorProvider"/> to compute them live.
///
/// No version number is ever bumped by hand.
/// </summary>
public static class RLFingerprint
{
    public const string FileName = "rl_fingerprint.json";

    [Serializable]
    private class Header
    {
        public string sim_hash;
        public string rules_hash;
        public string obs_hash;
        public string obs_shape;
    }

    /// <summary>Set by the editor assembly: returns the fingerprint JSON for the current project.</summary>
    public static Func<string> EditorProvider;

    private static bool _loaded;
    private static string _sim = "unknown", _rules = "unknown";

    public static string SimHash { get { Load(); return _sim; } }
    public static string RulesHash { get { Load(); return _rules; } }
    public static string ObsHash => Sha256(CommanderObsLayout.Describe());
    public static string ObsShape => CommanderObsLayout.ShapeKey();

    static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            string json = null;
            string path = Path.Combine(Application.streamingAssetsPath, FileName);
            if (Application.isEditor && EditorProvider != null) json = EditorProvider();
            else if (File.Exists(path)) json = File.ReadAllText(path);
            if (string.IsNullOrEmpty(json))
            {
                Debug.LogWarning("[RLFingerprint] No fingerprint available — telemetry will say 'unknown'. Build with Tools ▸ RL ▸ Build Training Player.");
                return;
            }
            Header h = JsonUtility.FromJson<Header>(json);
            if (!string.IsNullOrEmpty(h.sim_hash)) _sim = h.sim_hash;
            if (!string.IsNullOrEmpty(h.rules_hash)) _rules = h.rules_hash;
            if (!string.IsNullOrEmpty(h.obs_hash) && h.obs_hash != ObsHash)
                Debug.LogError($"[RLFingerprint] Build says obs_hash {Short(h.obs_hash)} but this code computes {Short(ObsHash)} — the build is stale.");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[RLFingerprint] " + e.Message);
        }
    }

    public static string Sha256(string text)
    {
        using (var sha = SHA256.Create())
        {
            byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    public static string Short(string hash) => string.IsNullOrEmpty(hash) || hash.Length < 12 ? hash : hash.Substring(0, 12);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        _loaded = false;
        _sim = _rules = "unknown";
    }
}
