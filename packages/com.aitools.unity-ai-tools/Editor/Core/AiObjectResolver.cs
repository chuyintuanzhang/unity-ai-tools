using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace UnityAiTools
{
    /// <summary>
    /// 组件/对象解析：instanceId + 类型名（支持全名或短名，短名冲突时报 ambiguous）。
    /// </summary>
    public static class AiObjectResolver
    {
        /// <summary>按 instanceId 或层级路径查找 GameObject。路径允许多个匹配 → ambiguous_target。</summary>
        public static (UnityEngine.GameObject go, string path, AiResult result) ResolveGameObject(
            JObject p, bool pathAllowed = true)
        {
            // 1) instanceId
            bool hasId = AiParams.TryInt(p, "instanceId", out var id);
            string pathArg = null;
            bool hasPath = pathAllowed;
            if (hasPath)
                hasPath = AiParams.TryString(p, "path", out pathArg) && !string.IsNullOrEmpty(pathArg);

            if (!hasId && !hasPath)
                return (null, null, AiParams.Err("必须提供 instanceId 或 path 参数"));

            if (hasId && hasPath)
                return (null, null, AiParams.Err("instanceId 与 path 只需提供一个"));

            if (hasId)
            {
                var go = UnityEditorInternal.InternalEditorUtility.GetObjectFromInstanceID(id) as UnityEngine.GameObject;
                if (go == null)
                    return (null, null, AiResult.Fail(AiErrorCodes.NotFound,
                        $"未找到 instanceId={id} 的 GameObject", new JObject { ["instanceId"] = id }));
                return (go, HierarchyPath(go), null);
            }

            // 2) path：规范化后精确匹配 + 模糊匹配（仅唯一时接受）
            string norm = pathArg.Trim().Replace('\\', '/').Trim('/');
            var exact = new List<UnityEngine.GameObject>();
            var fuzzy = new List<UnityEngine.GameObject>();
            foreach (var scene in Scenes.AllLoaded())
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var (gobj, gobpath) in Walk(root))
                    {
                        string gp = gobpath;
                        if (gp == norm || gp.TrimStart('/') == norm) exact.Add(gobj);
                        else if (pathArg.StartsWith("/") == false && gobj.name == norm) fuzzy.Add(gobj);
                    }
                }
            }

            List<UnityEngine.GameObject> picks = null;
            if (exact.Count > 0) picks = exact;
            else if (fuzzy.Count == 1) picks = fuzzy;

            if (picks == null || picks.Count == 0)
                return (null, null, AiResult.Fail(AiErrorCodes.NotFound,
                    $"未找到路径 {pathArg} 的 GameObject"));
            if (picks.Count > 1)
            {
                var candidates = new JArray();
                foreach (var c in picks.Take(10))
                    candidates.Add(new JObject { ["instanceId"] = c.GetInstanceID(), ["name"] = c.name, ["path"] = HierarchyPath(c) });
                return (null, null, AiResult.Fail(AiErrorCodes.AmbiguousTarget,
                    $"路径 {pathArg} 匹配 {picks.Count} 个对象，请改用 instanceId",
                    new JObject { ["candidates"] = candidates }));
            }
            return (picks[0], HierarchyPath(picks[0]), null);
        }

        /// <summary>解析组件类型：全名优先，短名唯一才接受。</summary>
        public static (Type type, AiResult result) ResolveComponentType(string typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName))
                return (null, AiParams.Err("componentType 不能为空"));

            var all = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic)
                .SelectMany(a => { try { return a.GetTypes(); } catch { return new Type[0]; } })
                .ToList();

            // 1) 完整类型名精确匹配
            var exact = all.Where(t => t.FullName == typeName).ToList();
            if (exact.Count == 1) return (exact[0], null);
            if (exact.Count > 1) // 同名不同程序集（罕见）
                return (null, AiResult.Fail(AiErrorCodes.AmbiguousTarget, $"类型 {typeName} 存在多个程序集定义"));

            // 2) 短名匹配（去命名空间）
            string shortName = typeName.Contains(".") ? typeName.Substring(typeName.LastIndexOf('.') + 1) : typeName;
            var shortHits = all.Where(t => t.Name == shortName && !t.IsAbstract && !t.IsGenericTypeDefinition).ToList();
            if (shortHits.Count == 0)
                return (null, AiResult.Fail(AiErrorCodes.NotFound, $"未找到组件类型 {typeName}",
                    new JObject { ["hint"] = "请使用完整类型名，例如 UnityEngine.BoxCollider 或 命名空间.类名" }));
            if (shortHits.Count > 1)
                return (null, AiResult.Fail(AiErrorCodes.AmbiguousTarget,
                    $"短名 {shortName} 匹配 {shortHits.Count} 个类型：{string.Join(", ", shortHits.Take(8).Select(t => t.FullName))}",
                    new JObject { ["candidates"] = new JArray(shortHits.Take(8).Select(t => (JToken)t.FullName).ToArray()) }));
            return (shortHits[0], null);
        }

        /// <summary>在 GameObject 上按类型取组件；多个同类型 → 返回第一个并给出模糊警告结果。</summary>
        public static (UnityEngine.Component comp, AiResult result) FindComponent(
            UnityEngine.GameObject go, Type type)
        {
            var list = go.GetComponents(type);
            if (list.Length == 0)
                return (null, AiResult.Fail(AiErrorCodes.NotFound,
                    $"GameObject '{go.name}' 上没有组件 {type.FullName}"));
            if (list.Length > 1)
                return (list[0], null); // 用第一个；由调用方基于场景决定是否报错
            return (list[0], null);
        }

        public static string HierarchyPath(UnityEngine.GameObject go)
        {
            var names = new Stack<string>();
            var t = go.transform;
            while (t != null)
            {
                names.Push(t.gameObject.name);
                t = t.parent;
            }
            return string.Join("/", names);
        }

        private static IEnumerable<(UnityEngine.GameObject, string)> Walk(UnityEngine.GameObject root)
        {
            var stack = new Stack<(UnityEngine.GameObject go, string path)>();
            stack.Push((root, root.name));
            while (stack.Count > 0)
            {
                var (go, path) = stack.Pop();
                yield return (go, path);
                var children = new List<UnityEngine.Transform>();
                foreach (UnityEngine.Transform c in go.transform) children.Add(c);
                for (int i = children.Count - 1; i >= 0; i--)
                    stack.Push((children[i].gameObject, path + "/" + children[i].name));
            }
        }
    }

    /// <summary>场景枚举工具。</summary>
    public static class Scenes
    {
        public static List<UnityEngine.SceneManagement.Scene> AllLoaded()
        {
            var list = new List<UnityEngine.SceneManagement.Scene>();
            int count = UnityEngine.SceneManagement.SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
                list.Add(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i));
            return list;
        }
    }

    /// <summary>
    /// 序列化工具：层次结构、对象检查。
    /// </summary>
    public static class SerializationUtil
    {
        public static JObject TransformInfo(UnityEngine.Transform t)
        {
            var o = new JObject();
            o["position"] = new JArray(t.position.x, t.position.y, t.position.z);
            var e = t.eulerAngles; o["eulerAngles"] = new JArray(e.x, e.y, e.z);
            o["scale"] = new JArray(t.localScale.x, t.localScale.y, t.localScale.z);
            o["lossyScale"] = new JArray(t.lossyScale.x, t.lossyScale.y, t.lossyScale.z);
            return o;
        }

        public static JObject GameObjectSummary(UnityEngine.GameObject go, string path)
        {
            var o = new JObject
            {
                ["instanceId"] = go.GetInstanceID(),
                ["name"] = go.name,
                ["path"] = path,
                ["active"] = go.activeInHierarchy,
                ["activeSelf"] = go.activeSelf,
                ["tag"] = go.tag,
                ["layer"] = go.layer,
                ["childCount"] = go.transform.childCount,
            };
            var comps = new JArray();
            foreach (var c in go.GetComponents<UnityEngine.Component>())
                if (c != null) comps.Add(c.GetType().FullName);
            o["components"] = comps;
            return o;
        }

        /// <summary>组件字段（SerializedObject）。cap 限制字段数量。</summary>
        public static JObject InspectComponent(UnityEngine.Component comp, int maxFields = 80)
        {
            var o = new JObject
            {
                ["type"] = comp.GetType().FullName,
                ["instanceId"] = comp.GetInstanceID(),
                ["enabled"] = TryGetEnabled(comp),
            };
            try
            {
                var so = new SerializedObject(comp);
                var fields = new JObject();
                int n = 0;
                var it = so.GetIterator();
                bool enter = true;
                while (it.NextVisible(enter))
                {
                    enter = false;
                    if (it.propertyPath == "m_Script") continue;
                    if (it.propertyPath.StartsWith("m_")) fields[it.propertyPath] = DescribeProperty(it);
                    else fields[it.propertyPath] = DescribeProperty(it);
                    if (++n >= maxFields) { o["fieldsTruncated"] = true; break; }
                }
                o["fields"] = fields;
            }
            catch (Exception ex)
            {
                o["fieldsError"] = ex.Message;
            }
            return o;
        }

        private static bool? TryGetEnabled(UnityEngine.Component comp)
        {
            var prop = comp.GetType().GetProperty("enabled", BindingFlags.Public | BindingFlags.Instance);
            if (prop == null || prop.PropertyType != typeof(bool)) return null;
            try { return (bool)prop.GetValue(comp); } catch { return null; }
        }

        private static JToken DescribeProperty(SerializedProperty prop)
        {
            try
            {
                switch (prop.propertyType)
                {
                    case SerializedPropertyType.String: return prop.stringValue;
                    case SerializedPropertyType.Integer: return prop.longValue;
                    case SerializedPropertyType.Float: return prop.doubleValue;
                    case SerializedPropertyType.Boolean: return prop.boolValue;
                    case SerializedPropertyType.Enum: return prop.enumValueIndex >= 0 && prop.enumValueIndex < prop.enumNames.Length
                            ? prop.enumNames[prop.enumValueIndex] : prop.enumValueIndex;
                    case SerializedPropertyType.Vector2:
                        return new JArray(prop.vector2Value.x, prop.vector2Value.y);
                    case SerializedPropertyType.Vector3:
                        return new JArray(prop.vector3Value.x, prop.vector3Value.y, prop.vector3Value.z);
                    case SerializedPropertyType.Vector4:
                        return new JArray(prop.vector4Value.x, prop.vector4Value.y, prop.vector4Value.z, prop.vector4Value.w);
                    case SerializedPropertyType.Color:
                        var c = prop.colorValue;
                        return new JObject { ["r"] = c.r, ["g"] = c.g, ["b"] = c.b, ["a"] = c.a };
                    case SerializedPropertyType.ObjectReference:
                        var obj = prop.objectReferenceValue;
                        if (obj == null) return null;
                        return new JObject { ["type"] = obj.GetType().FullName, ["name"] = obj.name,
                            ["assetPath"] = obj is UnityEngine.Object uo ? AssetDatabase.GetAssetPath(uo) : null };
                    case SerializedPropertyType.ArraySize: return prop.arraySize;
                    default:
                        // 数组/嵌套对象：只给摘要
                        if (prop.isArray)
                        {
                            var inner = prop.GetArrayElementAtIndex(0);
                            return new JObject { ["arraySize"] = prop.arraySize, ["elementType"] = inner?.propertyType.ToString() ?? "?",
                                ["first"] = inner != null ? DescribeProperty(inner) : null };
                        }
                        var v = prop.type + ":" + prop.propertyType;
                        return v;
                }
            }
            catch (Exception)
            {
                return "<?>";
            }
        }
    }
}
