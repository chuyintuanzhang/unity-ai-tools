using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityAiTools.Tools
{
    /// <summary>观察类：get_editor_state / get_scene_hierarchy / inspect_gameobject</summary>
    public static class StateAndSceneTools
    {
        public static AiResult GetEditorState(JObject p)
        {
            CompilationTracker.EnsureSubscribed();
            var cs = CompilationTracker.Get();

            var scene = SceneManager.GetActiveScene();
            var loadedArr = new JArray();
            foreach (var s in Scenes.AllLoaded())
            {
                loadedArr.Add(new JObject
                {
                    ["name"] = s.name,
                    ["path"] = s.path,
                    ["isLoaded"] = s.isLoaded,
                    ["isDirty"] = s.isDirty,
                });
            }

            var (err, warn, log) = ConsoleReader.Counts();
            bool compiling = EditorApplication.isCompiling || cs.Compiling;
            bool playing = EditorApplication.isPlayingOrWillChangePlaymode;

            var restrictions = new JArray();
            if (compiling) restrictions.Add("compiling");
            if (playing) restrictions.Add("play_mode");

            var data = new JObject
            {
                ["project"] = new JObject
                {
                    ["name"] = Application.productName,
                    ["unityVersion"] = Application.unityVersion,
                    ["dataPath"] = Application.dataPath,
                    ["rootPath"] = ProjectGuard.ProjectRoot,
                },
                ["editor"] = new JObject
                {
                    ["playMode"] = playing,
                    ["isPlaying"] = EditorApplication.isPlaying,
                    ["isCompiling"] = compiling,
                    ["isFocused"] = Application.isFocused,
                },
                ["scene"] = new JObject
                {
                    ["name"] = scene.name,
                    ["path"] = scene.path,
                    ["isDirty"] = scene.isDirty,
                    ["activeScene"] = scene.name,
                    ["loadedScenes"] = loadedArr,
                },
                ["compile"] = new JObject
                {
                    ["isCompiling"] = compiling,
                    ["hasResult"] = cs.HasResult,
                    ["lastSucceeded"] = cs.HasResult && cs.Succeeded,
                    ["lastErrorCount"] = cs.ErrorCount,
                    ["lastWarningCount"] = cs.WarningCount,
                    ["failedAssemblies"] = new JArray(cs.FailedAssemblies),
                    ["finishedAt"] = cs.FinishedAt,
                },
                ["console"] = new JObject { ["errors"] = err, ["warnings"] = warn, ["logs"] = log },
                ["bridge"] = new JObject
                {
                    ["port"] = BridgeServer.Port,
                    ["running"] = BridgeServer.IsRunning,
                    ["statusFile"] = PathUtil.StatusFilePath(),
                },
                ["canOperate"] = !compiling && !playing,
                ["restrictions"] = restrictions,
                ["time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            return AiResult.Ok(data, verification: new JObject { ["checkedAt"] = data["time"] });
        }

        /// <summary>分页层次结构。</summary>
        public static AiResult GetSceneHierarchy(JObject p)
        {
            var (page, pageSize) = AiParams.Pagination(p, 50);

            string query = null;
            if (AiParams.TryString(p, "query", out var q) && !string.IsNullOrWhiteSpace(q)) query = q;
            bool includeInactive = true;
            if (AiParams.TryBool(p, "includeInactive", out var ii)) includeInactive = ii;
            int depthLimit = int.MaxValue;
            if (AiParams.TryInt(p, "depth", out var d) && d > 0) depthLimit = d;

            string scope = "active_scene";
            if (AiParams.TryString(p, "scope", out var sc) && sc != null) scope = sc.ToLowerInvariant();
            if (scope != "active_scene" && scope != "all")
                return AiParams.Err($"scope 仅支持 active_scene|all，收到：{scope}");

            var scenes = scope == "all" ? Scenes.AllLoaded()
                : new List<Scene> { SceneManager.GetActiveScene() };

            var all = new List<(GameObject go, string path)>();
            foreach (var s in scenes)
            {
                foreach (var root in s.GetRootGameObjects())
                    Collect(root, includeInactive, depthLimit, 0, all);
            }

            IEnumerable<(GameObject, string)> filtered = all;
            if (!string.IsNullOrEmpty(query))
                filtered = all.Where(x => x.Item1.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                                          || x.Item2.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);

            var sorted = filtered.OrderBy(x => x.Item2, StringComparer.Ordinal).ToList();
            var (total, items, more) = AiParams.Slice(sorted, page, pageSize, x =>
            {
                var (go, path) = x;
                return SerializationUtil.GameObjectSummary(go, path);
            });

            var data = new JObject
            {
                ["scope"] = scope,
                ["scene"] = SceneManager.GetActiveScene().name,
                ["total"] = total,
                ["page"] = page,
                ["pageSize"] = pageSize,
                ["hasMore"] = more,
                ["items"] = items,
            };
            return AiResult.Ok(data, verification: new JObject { ["returned"] = items.Count, ["total"] = total });
        }

        private static void Collect(GameObject go, bool includeInactive, int depthLimit, int depth, List<(GameObject, string)> acc)
        {
            if (depth > depthLimit) return;
            if (!includeInactive && !go.activeInHierarchy) return;
            acc.Add((go, AiObjectResolver.HierarchyPath(go)));
            if (depth >= depthLimit) return;
            foreach (Transform child in go.transform)
                Collect(child.gameObject, includeInactive, depthLimit, depth + 1, acc);
        }

        /// <summary>对象检查。</summary>
        public static AiResult InspectGameObject(JObject p)
        {
            var (go, path, err) = AiObjectResolver.ResolveGameObject(p);
            if (err != null) return err;

            bool withComponents = true;
            if (AiParams.TryBool(p, "includeComponents", out var wc)) withComponents = wc;

            var o = SerializationUtil.GameObjectSummary(go, path);
            o["activeSelf"] = go.activeSelf;
            o["transform"] = SerializationUtil.TransformInfo(go.transform);
            o["parent"] = go.transform.parent != null ? AiObjectResolver.HierarchyPath(go.transform.parent.gameObject) : null;
            o["scene"] = go.scene.name;
            o["isStatic"] = go.isStatic;

            // prefab 信息（编辑器内才有效）
            try
            {
                var prefabType = PrefabUtility.GetPrefabAssetType(go);
                if (prefabType != PrefabAssetType.NotAPrefab && prefabType != PrefabAssetType.MissingAsset)
                {
                    var source = PrefabUtility.GetCorrespondingObjectFromSource(go);
                    o["prefab"] = new JObject
                    {
                        ["type"] = prefabType.ToString(),
                        ["source"] = source != null
                            ? AssetDatabase.GetAssetPath(source) : null,
                    };
                }
            }
            catch { }

            if (withComponents)
            {
                var comps = new JArray();
                int count = 0;
                foreach (var c in go.GetComponents<Component>())
                {
                    if (c == null) continue;
                    comps.Add(SerializationUtil.InspectComponent(c));
                    if (++count >= 64) { o["componentsTruncated"] = true; break; }
                }
                o["components"] = comps;
            }
            else
            {
                o["componentTypes"] = new JArray(go.GetComponents<Component>().Where(c => c != null).Select(c => (JToken)c.GetType().FullName).ToArray());
            }

            bool isPrefabAssetOnDisk = !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(go)) || go.scene.name == null;
            var warnings = new List<string>();
            if (isPrefabAssetOnDisk)
                warnings.Add("目标看起来位于 Prefab 资产中（非场景对象），修改可能影响 Prefab 资产。");

            return AiResult.Ok(o, warnings, verification: new JObject { ["instanceId"] = go.GetInstanceID(), ["path"] = path });
        }
    }

    internal static class PathUtil
    {
        public static string StatusFilePath()
        {
            string dir = Environment.GetEnvironmentVariable("UNITY_AI_TOOLS_STATUS_DIR");
            if (string.IsNullOrWhiteSpace(dir))
                dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".unity-ai-tools");
            return System.IO.Path.Combine(dir, "unity-ai-tools-status.json");
        }
    }
}
