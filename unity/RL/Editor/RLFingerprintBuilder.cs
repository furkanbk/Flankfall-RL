using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// RLFingerprintBuilder — computes sim_hash and rules_hash for the project as it is on disk
/// (RL-DESIGN §9.3–9.6) and writes them into every training build.
///
/// THE PRINCIPLE: ERR TOWARDS FALSE POSITIVES (§9.2). A false positive costs a new run label
/// (the launcher offers --initialize-from, nothing learned is lost); a false negative silently trains
/// the policy on a different game. So everything is INCLUDED BY DEFAULT and only a short, explicit list
/// of view-only code is excluded (§9.4) — a new gameplay field or script is covered the day it is written.
///
/// sim_hash (gameplay CODE): every .cs under Assets/Scripts except Editor/ and UI/ folders, the
///   view-only files in <see cref="ViewOnlyScripts"/>, the Audio/, Net/ and Ranking/ folders and RL/Telemetry (writes files, never read by the
///   sim) — content-hashed with line endings normalised (a CRLF change is not a game change) — plus the
///   Unity version and Packages/packages-lock.json. CONTENT, not a Plastic changeset: uncommitted
///   edits are exactly the "tweaked it, rebuilt, resumed" changes that matter (§9.5).
///
/// rules_hash (gameplay DATA), as a flat key → value map so the launcher can show a DIFF (§9.6):
///   • every ScriptableObject asset whose type is defined under Assets/Scripts (unit types, effects,
///     cards, roster …) — all serialized fields;
///   • every unit prefab the roster can field (cards + kings) and the capture-zone prefab — every
///     gameplay component's serialized fields, plus colliders, rigidbodies and scale (body size is a
///     rule: see the Health/UnitType maxHealth split noted in TODO — hashing prefabs catches it);
///   • the level scene's gameplay components (BattleOutcome, MatchTimer, economy, hex grid, spawner,
///     zone overrides) read from the scene FILE, i.e. what a build contains;
///   • ProjectSettings/TimeManager, DynamicsManager, NavMeshAreas;
///   • the DYNAMICS part of RLTrainingSettings (clock, match, zones) — not the reward weights, which
///     are potential-based and may be retuned mid-run (§7.3).
/// </summary>
[InitializeOnLoad]
public static class RLFingerprintBuilder
{
    static RLFingerprintBuilder()
    {
        // Editor play mode has no build, so the runtime asks the editor directly.
        RLFingerprint.EditorProvider = () => Compute().ToJson();
    }

    /// <summary>Root-level scripts that only draw, sound or take input — excluded from sim_hash.</summary>
    static readonly HashSet<string> ViewOnlyScripts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SelectionIndicator.cs", "UnitSelectionHighlight.cs", "MoveOrderMarker.cs", "CommandFeedbackConfig.cs", "ArmyGroupFlags.cs", "MinimapController.cs", "MinimapViewIndicator.cs",
        "RTSCameraController.cs", "TeamCameraRig.cs", "PlayerViewManager.cs", "RangeOverlay.cs",
        "CursorManage.cs", "FormationPreview.cs", "PathDrawPreview.cs", "RulerHeadMark.cs",
        "ReloadIndicator.cs", "UnitSlopeAlign.cs", "MountedRider.cs", "UnitAnimator.cs", "GroundCursor.cs",
        "SettingsMenu.cs", "AudioStarter.cs", "ArmyGroupTester.cs", "UnitPlacer.cs",
        "ZoneRingRenderer.cs", "ZoneMinimapMarker.cs", "ZoneFlagTint.cs",
        "MinimapArmyMarkers.cs", "MinimapInput.cs", "MinimapOrderTrails.cs",
        "MinimapUnitHider.cs", "MinimapBattleWarnings.cs", "DecorationCulling.cs", "RenderPerfProbe.cs", "TerrainTreeInstancer.cs",
    };

    /// <summary>Component types on prefabs/scenes whose fields are view-only (same idea, by type name).</summary>
    static readonly HashSet<string> ViewOnlyComponents = new HashSet<string>(StringComparer.Ordinal)
    {
        "SelectionIndicator", "RulerHeadMark", "ReloadIndicator", "UnitSlopeAlign", "MountedRider",
        "UnitAnimator", "ZoneRingRenderer", "ZoneMinimapMarker", "ZoneFlagTint", "AudioBus", "BattleSoundscape",
        "MeshRenderer", "SkinnedMeshRenderer", "MeshFilter", "LineRenderer", "Animator", "TextMeshPro",
        "AudioSource", "LODGroup", "UnitVisuals", "UnitConcealment",
    };

    /// <summary>ScriptableObject types that are input/presentation configuration, not game rules.</summary>
    static readonly HashSet<string> ViewOnlyAssetTypes = new HashSet<string>(StringComparer.Ordinal) { "KeyConfig", "BattleSfxProfile" };

    /// <summary>Level-scene components whose authored values are rules.</summary>
    static readonly string[] SceneRuleScripts =
    {
        "BattleOutcome", "MatchTimer", "BattleEconomy", "HexGrid", "HexUnitCapacity", "MatchArmySpawner",
        "CaptureZone", "DeploymentZones", "MoraleManager",
    };

    public const string RLSettingsPath = "Assets/Data/RL/RLTrainingSettings.asset";
    public const string TrainingScenePath = "Assets/Scenes/Training/RLTraining.unity";

    public sealed class Result
    {
        public string SimHash, RulesHash, ObsHash, ObsShape;
        /// <summary>
        /// Content of the LEVEL (scene file + its direct asset dependencies: terrain, NavMesh, lighting).
        /// Not a rule — a map edit never blocks a resume (§8.6) — but it is part of the build's identity:
        /// without it, moving a hill would leave sim/rules unchanged and the builder would reuse the old
        /// build, silently training on the old map.
        /// </summary>
        public string LevelHash;
        public readonly SortedDictionary<string, string> SimFiles = new SortedDictionary<string, string>(StringComparer.Ordinal);
        public readonly SortedDictionary<string, string> RulesValues = new SortedDictionary<string, string>(StringComparer.Ordinal);
        public RLTrainingSettings Settings;
        public string LevelScenePath;

        public string ToJson()
        {
            var sb = new StringBuilder(1 << 16);
            sb.Append("{\n");
            JsonText.KV(sb, "sim_hash", SimHash).Append(",\n");
            JsonText.KV(sb, "rules_hash", RulesHash).Append(",\n");
            JsonText.KV(sb, "obs_hash", ObsHash).Append(",\n");
            JsonText.KV(sb, "obs_shape", ObsShape).Append(",\n");
            JsonText.KV(sb, "unity_version", Application.unityVersion).Append(",\n");
            JsonText.KV(sb, "computed_at", DateTime.UtcNow.ToString("o")).Append(",\n");
            JsonText.KV(sb, "level_scene", LevelScenePath ?? string.Empty).Append(",\n");
            JsonText.KV(sb, "level_hash", LevelHash ?? string.Empty).Append(",\n");
            if (Settings != null)
            {
                JsonText.KV(sb, "behavior_name", Settings.behaviorName).Append(",\n");
                JsonText.KV(sb, "ticks_per_second", Settings.ticksPerSecond).Append(",\n");
                JsonText.KV(sb, "decision_frames", Settings.DecisionFrames).Append(",\n");
                JsonText.KV(sb, "gamma", Settings.gamma).Append(",\n");
                JsonText.Key(sb, "reward").Append('{');
                JsonText.KV(sb, "w_zones", Settings.wZones).Append(',');
                JsonText.KV(sb, "w_army", Settings.wArmy).Append(',');
                JsonText.KV(sb, "w_economy", Settings.wEconomy).Append(',');
                JsonText.KV(sb, "kappa", Settings.kappa).Append("},\n");
            }
            JsonText.Key(sb, "sim_files").Append("{\n");
            WriteMap(sb, SimFiles);
            sb.Append("},\n");
            JsonText.Key(sb, "rules_values").Append("{\n");
            WriteMap(sb, RulesValues);
            sb.Append("}\n}\n");
            return sb.ToString();
        }

        static void WriteMap(StringBuilder sb, SortedDictionary<string, string> map)
        {
            bool first = true;
            foreach (var kv in map)
            {
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append("  ");
                JsonText.KV(sb, kv.Key, kv.Value);
            }
            sb.Append('\n');
        }
    }

    // ================================================================== compute

    public static Result Compute()
    {
        var r = new Result
        {
            Settings = AssetDatabase.LoadAssetAtPath<RLTrainingSettings>(RLSettingsPath),
            ObsHash = RLFingerprint.Sha256(CommanderObsLayout.Describe()),
            ObsShape = CommanderObsLayout.ShapeKey(),
        };
        ComputeSim(r);
        ComputeRules(r);
        return r;
    }

    static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;

    static void ComputeSim(Result r)
    {
        string scripts = Path.Combine(Application.dataPath, "Scripts");
        foreach (string file in Directory.GetFiles(scripts, "*.cs", SearchOption.AllDirectories))
        {
            string rel = file.Substring(ProjectRoot.Length + 1).Replace('\\', '/');
            string[] parts = rel.Split('/');
            // Audio/ is sound playback only (BattleSoundscape, AudioBus …) — view-only like UI/.
            if (parts.Contains("Editor") || parts.Contains("UI") || parts.Contains("Telemetry") || parts.Contains("Audio")) continue;
            // Net/ is the multiplayer ring: every file is #if GAME_NET and training builds are compiled without it
            // (RLBuild strips the define and fails on a leak), so it cannot change the trained game (Multiplayer/03 §2.1).
            if (parts.Length > 2 && parts[2] == "Net") continue;
            // Ranking/ is the meta game (rank names, emblems, profile cache, menus): nothing in the simulation reads it,
            // and ranks are computed by the backend, never in the game (Multiplayer/10 §9).
            if (parts.Length > 2 && parts[2] == "Ranking") continue;
            if (ViewOnlyScripts.Contains(Path.GetFileName(file))) continue;
            r.SimFiles[rel] = RLFingerprint.Sha256(Normalize(File.ReadAllText(file)));
        }

        string lockPath = Path.Combine(ProjectRoot, "Packages", "packages-lock.json");
        string lockText = File.Exists(lockPath) ? WithoutNetPackages(Normalize(File.ReadAllText(lockPath))) : string.Empty;
        r.SimFiles["~unity_version"] = Application.unityVersion;
        r.SimFiles["~packages-lock.json"] = RLFingerprint.Sha256(lockText);

        r.SimHash = HashMap(r.SimFiles);
    }

    /// <summary>
    /// Packages that exist only for the multiplayer ring. Their assemblies are define-constrained to GAME_NET, so a
    /// training player never contains them; their lock-file entries are cut out before hashing so installing or
    /// updating them does not look like a game change. With none of them installed the text is unchanged
    /// (the hash of a project without multiplayer is exactly what it always was).
    /// </summary>
    static readonly string[] NetOnlyPackages =
    {
        "com.firstgeargames.fishnet", "com.firstgeargames.fishysteamworks", "com.rlabrecque.steamworks.net",
        "com.unity.multiplayer.playmode",
    };

    internal static string WithoutNetPackages(string lockText)
    {
        foreach (string id in NetOnlyPackages)
            lockText = Regex.Replace(lockText, @"\n    """ + Regex.Escape(id) + @""": \{.*?\n    \},?", string.Empty,
                RegexOptions.Singleline);
        return lockText;
    }

    static void ComputeRules(Result r)
    {
        var v = r.RulesValues;

        // ---- ScriptableObjects of project-defined types
        foreach (string guid in AssetDatabase.FindAssets("t:ScriptableObject", new[] { "Assets" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (path.StartsWith("Assets/ExternalAssets") || path.StartsWith("Assets/Plugins") || path.StartsWith("Assets/Settings")) continue;
            foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (!(o is ScriptableObject so)) continue;
                MonoScript script = MonoScript.FromScriptableObject(so);
                string scriptPath = script != null ? AssetDatabase.GetAssetPath(script) : null;
                if (scriptPath == null || !scriptPath.StartsWith("Assets/Scripts/")) continue;
                // Networking configuration (NetConfig …) is not a game rule and never reaches a training build.
                if (scriptPath.StartsWith("Assets/Scripts/Net/")) continue;
                // Rank emblems / profile data are meta-game presentation, not rules (Multiplayer/10).
                if (scriptPath.StartsWith("Assets/Scripts/Ranking/")) continue;
                string typeName = so.GetType().Name;
                if (ViewOnlyAssetTypes.Contains(typeName)) continue;
                if (so is RLTrainingSettings) continue;   // handled below (dynamics only)
                DumpObject(v, "asset/" + path + "#" + typeName, so);
            }
        }

        // ---- unit prefabs the roster can field, kings, and the capture-zone prefab
        var prefabs = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string guid in AssetDatabase.FindAssets("t:ArmyRoster", new[] { "Assets" }))
        {
            var roster = AssetDatabase.LoadAssetAtPath<ArmyRoster>(AssetDatabase.GUIDToAssetPath(guid));
            if (roster == null) continue;
            AddPrefab(prefabs, roster.kingRedPrefab);
            AddPrefab(prefabs, roster.kingBluePrefab);
            foreach (ArmyCardDefinition c in roster.cards)
            {
                if (c == null) continue;
                AddPrefab(prefabs, c.redPrefab);
                AddPrefab(prefabs, c.bluePrefab);
            }
        }
        foreach (string guid in AssetDatabase.FindAssets("CaptureZone t:Prefab", new[] { "Assets/Prefabs" }))
            prefabs.Add(AssetDatabase.GUIDToAssetPath(guid));
        foreach (string path in prefabs) DumpPrefab(v, path);

        // ---- the level scene's gameplay components (from the file a build contains)
        if (r.Settings != null)
        {
            string scenePath = FindScenePath(r.Settings.levelScene);
            r.LevelScenePath = scenePath;
            if (scenePath != null)
            {
                DumpSceneRules(v, scenePath);
                r.LevelHash = LevelContentHash(scenePath);
            }
            DumpSettingsDynamics(v, r.Settings);
        }

        // ---- project physics / time / navigation settings
        foreach (string ps in new[] { "TimeManager.asset", "DynamicsManager.asset", "NavMeshAreas.asset" })
        {
            string p = Path.Combine(ProjectRoot, "ProjectSettings", ps);
            if (File.Exists(p)) v["project/" + ps] = RLFingerprint.Sha256(Normalize(File.ReadAllText(p)));
        }

        r.RulesHash = HashMap(v);
    }

    static void AddPrefab(SortedSet<string> set, GameObject prefab)
    {
        if (prefab == null) return;
        string path = AssetDatabase.GetAssetPath(prefab);
        if (!string.IsNullOrEmpty(path)) set.Add(path);
    }

    static void DumpPrefab(SortedDictionary<string, string> v, string path)
    {
        GameObject root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (root == null) return;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            string node = "prefab/" + path + "/" + RelPath(root.transform, t);
            v[node + "#scale"] = t.localScale.ToString("F4");
            foreach (Component c in t.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                string typeName = c.GetType().Name;
                if (ViewOnlyComponents.Contains(typeName)) continue;
                bool gameplay = c is Collider || c is Rigidbody || c is UnityEngine.AI.NavMeshObstacle || IsProjectScript(c);
                if (!gameplay) continue;
                DumpObject(v, node + "#" + typeName, c);
            }
        }
    }

    static bool IsProjectScript(Component c)
    {
        if (!(c is MonoBehaviour mb)) return false;
        MonoScript s = MonoScript.FromMonoBehaviour(mb);
        string p = s != null ? AssetDatabase.GetAssetPath(s) : null;
        return p != null && p.StartsWith("Assets/Scripts/");
    }

    static string RelPath(Transform root, Transform t)
    {
        if (t == root) return root.name;
        var parts = new List<string>();
        for (Transform x = t; x != null && x != root; x = x.parent) parts.Add(x.name);
        parts.Add(root.name);
        parts.Reverse();
        return string.Join("/", parts);
    }

    /// <summary>Every visible serialized property as key → value. Object references become their names.</summary>
    static void DumpObject(SortedDictionary<string, string> v, string prefix, UnityEngine.Object o)
    {
        var so = new SerializedObject(o);
        SerializedProperty p = so.GetIterator();
        bool enter = true;
        while (p.NextVisible(enter))
        {
            enter = p.propertyType == SerializedPropertyType.Generic;   // descend into structs/arrays only
            if (p.name == "m_Script" || p.name == "m_ObjectHideFlags") continue;
            string value = ValueOf(p);
            if (value != null) v[prefix + "." + p.propertyPath] = value;
        }
    }

    static string ValueOf(SerializedProperty p)
    {
        switch (p.propertyType)
        {
            case SerializedPropertyType.Integer: return p.longValue.ToString();
            case SerializedPropertyType.Boolean: return p.boolValue ? "true" : "false";
            case SerializedPropertyType.Float: return p.doubleValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            case SerializedPropertyType.String: return p.stringValue;
            case SerializedPropertyType.Enum: return p.enumValueIndex >= 0 && p.enumValueIndex < p.enumNames.Length ? p.enumNames[p.enumValueIndex] : p.intValue.ToString();
            case SerializedPropertyType.LayerMask: return p.intValue.ToString();
            case SerializedPropertyType.Vector2: return p.vector2Value.ToString("F4");
            case SerializedPropertyType.Vector3: return p.vector3Value.ToString("F4");
            case SerializedPropertyType.Vector4: return p.vector4Value.ToString("F4");
            case SerializedPropertyType.Vector2Int: return p.vector2IntValue.ToString();
            case SerializedPropertyType.Vector3Int: return p.vector3IntValue.ToString();
            case SerializedPropertyType.Bounds: return p.boundsValue.ToString("F4");
            case SerializedPropertyType.AnimationCurve: return CurveText(p.animationCurveValue);
            case SerializedPropertyType.ArraySize: return p.intValue.ToString();
            case SerializedPropertyType.ObjectReference:
                return p.objectReferenceValue == null ? "null"
                    : (AssetDatabase.GetAssetPath(p.objectReferenceValue) is string ap && ap.Length > 0 ? ap : p.objectReferenceValue.name);
            case SerializedPropertyType.Color: return null;   // colours are presentation
            default: return null;
        }
    }

    static string CurveText(AnimationCurve c)
    {
        if (c == null) return "null";
        var sb = new StringBuilder();
        foreach (Keyframe k in c.keys) sb.Append(k.time.ToString("F4")).Append(':').Append(k.value.ToString("F4")).Append(';');
        return sb.ToString();
    }

    static void DumpSettingsDynamics(SortedDictionary<string, string> v, RLTrainingSettings s)
    {
        const string p = "rl_settings/";
        v[p + "levelScene"] = s.levelScene;
        v[p + "expectedHexSize"] = s.expectedHexSize.ToString();
        v[p + "ticksPerSecond"] = s.ticksPerSecond.ToString();
        v[p + "decisionFrames"] = s.DecisionFrames.ToString();
        v[p + "defaultMatchSeconds"] = s.defaultMatchSeconds.ToString();
        v[p + "defaultArmyBudget"] = s.defaultArmyBudget.ToString();
        v[p + "swapSidesProbability"] = s.swapSidesProbability.ToString("F3");
        v[p + "overtimeSafetySeconds"] = s.overtimeSafetySeconds.ToString();
        v[p + "scriptedEngagementRange"] = s.scriptedEngagementRange.ToString("F3");
        v[p + "scriptedGarrisonHeldZones"] = s.scriptedGarrisonHeldZones ? "1" : "0";
        v[p + "scriptedBalancedPurchases"] = s.scriptedBalancedPurchases ? "1" : "0";
        v[p + "singleBuyerPerSide"] = s.singleBuyerPerSide ? "1" : "0";
        v[p + "behaviorName"] = s.behaviorName;
        v[p + "zones"] = JsonUtility.ToJson(s.zones);
        v[p + "fogOfWar"] = s.fogOfWar ? "1" : "0";
        v[p + "enemyMemorySeconds"] = s.enemyMemorySeconds.ToString("F2");
    }

    // ---------------------------------------------------------------- scene file

    static string FindScenePath(string sceneName)
    {
        foreach (string guid in AssetDatabase.FindAssets("t:Scene " + sceneName.Replace("[", "").Replace("]", ""), new[] { "Assets/Scenes" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (Path.GetFileNameWithoutExtension(path) == sceneName) return path;
        }
        foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
            if (Path.GetFileNameWithoutExtension(s.path) == sceneName) return s.path;
        return null;
    }

    static readonly Regex ScriptGuid = new Regex(@"m_Script: \{fileID: 11500000, guid: ([0-9a-f]{32})", RegexOptions.Compiled);
    static readonly Regex SourcePrefab = new Regex(@"m_SourcePrefab: \{fileID: \d+, guid: ([0-9a-f]{32})", RegexOptions.Compiled);

    /// <summary>
    /// Read the scene FILE (what a build contains, even while the open scene has unsaved edits) and keep
    /// the serialized fields of the rule-bearing components, plus rule overrides on capture-zone prefab
    /// instances (placement overrides — position, rotation, name, ring geometry — are the map, not rules).
    /// </summary>
    static void DumpSceneRules(SortedDictionary<string, string> v, string scenePath)
    {
        var guidToName = new Dictionary<string, string>();
        foreach (string name in SceneRuleScripts)
            foreach (string guid in AssetDatabase.FindAssets(name + " t:MonoScript", new[] { "Assets/Scripts" }))
                if (Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(guid)) == name) guidToName[guid] = name;

        string zonePrefabGuid = AssetDatabase.FindAssets("CaptureZone t:Prefab", new[] { "Assets/Prefabs" }).FirstOrDefault();
        string text = Normalize(File.ReadAllText(Path.Combine(ProjectRoot, scenePath)));
        string[] docs = text.Split(new[] { "\n--- !u!" }, StringSplitOptions.None);
        var counters = new Dictionary<string, int>();

        foreach (string doc in docs)
        {
            Match m = ScriptGuid.Match(doc);
            if (m.Success && guidToName.TryGetValue(m.Groups[1].Value, out string comp))
            {
                counters.TryGetValue(comp, out int n);
                counters[comp] = n + 1;
                v["scene/" + comp + "#" + n] = RLFingerprint.Sha256(FieldLines(doc));
                continue;
            }

            Match sp = SourcePrefab.Match(doc);
            if (sp.Success && sp.Groups[1].Value == zonePrefabGuid)
            {
                var rules = new StringBuilder();
                string[] lines = doc.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (!line.StartsWith("propertyPath:")) continue;
                    string prop = line.Substring("propertyPath:".Length).Trim();
                    if (prop.StartsWith("m_Local") || prop.StartsWith("m_Positions") || prop == "m_Name" || prop.StartsWith("m_RootOrder")) continue;
                    string value = i + 1 < lines.Length ? lines[i + 1].Trim() : string.Empty;
                    rules.Append(prop).Append('=').Append(value).Append('\n');
                }
                counters.TryGetValue("CaptureZoneOverrides", out int n);
                counters["CaptureZoneOverrides"] = n + 1;
                v["scene/CaptureZoneOverrides#" + n] = RLFingerprint.Sha256(rules.ToString());
            }
        }
    }

    /// <summary>The serialized field lines of a scene document, minus object identity (fileIDs, GameObject links).</summary>
    static string FieldLines(string doc)
    {
        var sb = new StringBuilder();
        foreach (string raw in doc.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.Contains("m_GameObject:") || line.Contains("m_PrefabInstance:") || line.Contains("m_PrefabAsset:") ||
                line.Contains("m_CorrespondingSourceObject:") || line.StartsWith("MonoBehaviour") || line.Contains("m_ObjectHideFlags") ||
                line.Contains("m_EditorHideFlags") || line.Contains("m_EditorClassIdentifier") || Regex.IsMatch(line, @"^\d+ &\d+"))
                continue;
            sb.Append(line).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Scene file + its direct non-script asset dependencies (TerrainData, NavMeshData, lighting).</summary>
    static string LevelContentHash(string scenePath)
    {
        var sb = new StringBuilder();
        sb.Append(scenePath).Append('=').Append(FileHash(scenePath)).Append('\n');
        foreach (string dep in AssetDatabase.GetDependencies(scenePath, false).OrderBy(d => d, StringComparer.Ordinal))
        {
            if (dep.EndsWith(".cs") || dep.EndsWith(".shader") || dep.EndsWith(".mat") || dep == scenePath) continue;
            if (!dep.EndsWith(".asset") && !dep.EndsWith(".prefab")) continue;
            sb.Append(dep).Append('=').Append(FileHash(dep)).Append('\n');
        }
        return RLFingerprint.Sha256(sb.ToString());
    }

    static string FileHash(string assetPath)
    {
        string full = Path.Combine(ProjectRoot, assetPath);
        if (!File.Exists(full)) return "missing";
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var fs = File.OpenRead(full))
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
    }

    // ---------------------------------------------------------------- helpers

    static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    static string HashMap(SortedDictionary<string, string> map)
    {
        var sb = new StringBuilder(map.Count * 64);
        foreach (var kv in map) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
        return RLFingerprint.Sha256(sb.ToString());
    }

    // ================================================================== menu

    [MenuItem("Tools/RL/Print Fingerprint")]
    public static void PrintFingerprint()
    {
        Result r = Compute();
        Debug.Log($"[RL] sim_hash={RLFingerprint.Short(r.SimHash)} ({r.SimFiles.Count} inputs)  " +
                  $"rules_hash={RLFingerprint.Short(r.RulesHash)} ({r.RulesValues.Count} values)  " +
                  $"obs_hash={RLFingerprint.Short(r.ObsHash)} shape={r.ObsShape}  level={r.LevelScenePath}");
    }

    /// <summary>Write the current project's fingerprint to Training/state/project_fingerprint.json (the launcher diffs builds against it).</summary>
    [MenuItem("Tools/RL/Write Project Fingerprint")]
    public static string WriteProjectFingerprint()
    {
        string dir = Path.Combine(ProjectRoot, "Training", "state");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "project_fingerprint.json");
        File.WriteAllText(path, Compute().ToJson());
        Debug.Log("[RL] Wrote " + path);
        return path;
    }
}
