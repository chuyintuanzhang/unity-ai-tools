using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UndoNative = UnityEditor.Undo;

namespace UnityAiTools.Tools
{
    /// <summary>
    /// 操作类（全部带 Undo + dirty 场景标记 + playmode/编译守卫）：
    /// create / modify / add_component / remove_component / set_serialized_property /
    /// save_scene / enter_play_mode / exit_play_mode / undo / redo
    /// </summary>
    public static class MutationTools
    {
        private static Scene ActiveScene() => UnityEngine.SceneManagement.SceneManager.GetActiveScene();

        private static void MarkDirty()
        {
            var s = ActiveScene();
            if (s.IsValid() && s.isLoaded && !string.IsNullOrEmpty(s.path))
            {
                try { EditorSceneManager.MarkSceneDirty(s); } catch { }
            }
        }

        /// <summary>标记目标对象所属场景（而非固定活动场景）。</summary>
        private static void MarkDirty(GameObject go)
        {
            if (go == null) return;
            try
            {
                var s = go.scene;
                if (s.IsValid() && s.isLoaded && !string.IsNullOrEmpty(s.path))
                {
                    EditorSceneManager.MarkSceneDirty(s);
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- create

        public static AiResult CreateGameObject(JObject p)
        {
            var guard = AiEditorGuard.CheckMutationAllowed("create_gameobject");
            if (guard != null) return guard;

            if (!AiParams.TryString(p, "name", out string name) || string.IsNullOrWhiteSpace(name))
                return AiParams.Err("缺少参数 name（新建对象名）");

            AiUndoGroup.TryBegin(); // 为本次 AI 操作开启独立 Undo 组

            // 父级（可选）：path 或 instanceId
            GameObject parent = null;
            if (p["parent"] != null)
            {
                JObject pp;
                if (p["parent"] is JObject po) pp = po;
                else { pp = new JObject(); pp["path"] = (string)p["parent"]; }
                var (resolvedParent, _, perr) = AiObjectResolver.ResolveGameObject(pp);
                if (perr != null) return perr;
                parent = resolvedParent;
            }

            var go = new GameObject(name);
            UndoNative.RegisterCreatedObjectUndo(go, $"AI Create {name}");

            if (parent != null)
            {
                UndoNative.SetTransformParent(go.transform, parent.transform, $"AI Create {name}");
            }

            if (AiParams.TryVec3(p, "position", out var pos))
            {
                UndoNative.RecordObject(go.transform, "AI Create");
                go.transform.localPosition = pos;
            }
            if (AiParams.TryVec3(p, "rotation", out var rot))
            {
                UndoNative.RecordObject(go.transform, "AI Create");
                go.transform.localEulerAngles = rot;
            }
            if (AiParams.TryVec3(p, "scale", out var scale))
            {
                UndoNative.RecordObject(go.transform, "AI Create");
                go.transform.localScale = scale;
            }
            bool active = true;
            if (AiParams.TryBool(p, "active", out var ac)) active = ac;
            if (!active) go.SetActive(false);

            MarkDirty(go);
            AiUndoGroup.TryCommit("create_gameobject");

            var inspectPayload = new JObject { ["instanceId"] = go.GetInstanceID(), ["includeComponents"] = false };
            var verification = StateAndSceneTools.InspectGameObject(inspectPayload);
            return AiResult.Ok(
                new JObject
                {
                    ["instanceId"] = go.GetInstanceID(),
                    ["name"] = go.name,
                    ["path"] = AiObjectResolver.HierarchyPath(go),
                    ["parent"] = parent != null ? AiObjectResolver.HierarchyPath(parent) : null,
                    ["position"] = new JArray(go.transform.localPosition.x, go.transform.localPosition.y, go.transform.localPosition.z),
                    ["active"] = go.activeSelf,
                },
                null,
                (JObject)verification.Data.DeepClone());
        }

        // ---------------------------------------------------------------- modify

        public static AiResult ModifyGameObject(JObject p)
        {
            var guard = AiEditorGuard.CheckMutationAllowed("modify_gameobject");
            if (guard != null) return guard;

            var (go, path, err) = AiObjectResolver.ResolveGameObject(p);
            if (err != null) return err;

            var changes = p["changes"] as JObject;
            if (changes == null || changes.Properties().Any() == false)
                return AiParams.Err("缺少参数 changes（需要修改的字段对象）");

            // ============ 阶段一：全部校验（任何失败都不产生修改 —— 事务性） ============
            AiUndoGroup.TryBegin(); // 为本次 AI 操作开启独立 Undo 组
            string newName = null;
            bool? newActive = null;
            Vector3? newPos = null;
            Vector3? newRot = null;
            Vector3? newScale = null;
            string newTag = null;
            int? newLayer = null;
            GameObject newParent = null;
            var warnings = new List<string>();

            if (changes["name"] is JValue nv)
            {
                if (nv.Type != JTokenType.String)
                    return AiParams.Err("changes.name 需要字符串");
                newName = (string)nv;
            }
            if (AiParams.TryBool(changes, "active", out var act)) newActive = act;
            if (AiParams.TryVec3(changes, "position", out var posv)) newPos = posv;
            if (AiParams.TryVec3(changes, "rotation", out var rotv)) newRot = rotv;
            if (AiParams.TryVec3(changes, "scale", out var scalv)) newScale = scalv;
            if (AiParams.TryString(changes, "tag", out var tagv) && !string.IsNullOrEmpty(tagv))
            {
                var tags = UnityEditorInternal.InternalEditorUtility.tags;
                if (!tags.Contains(tagv))
                    return AiResult.Fail(AiErrorCodes.InvalidArgument,
                        $"标签 {tagv} 不存在；现有标签：{string.Join(", ", tags)}");
                newTag = tagv;
                warnings.Add("tag 修改不支持 Undo（Unity 限制）。");
            }
            if (AiParams.TryInt(changes, "layer", out var layerv))
            {
                if (layerv < 0 || layerv > 31)
                    return AiParams.Err($"layer 必须在 0..31 之间，收到 {layerv}");
                newLayer = layerv;
            }
            if (changes["parent"] != null)
            {
                JObject pp;
                if (changes["parent"] is JObject po) pp = po;
                else { pp = new JObject(); pp["path"] = (string)changes["parent"]; }
                var (parentGo, _, perr) = AiObjectResolver.ResolveGameObject(pp);
                if (perr != null) return perr;
                if (parentGo == go)
                    return AiParams.Err("不能把对象设为自身的父级");
                newParent = parentGo;
            }

            // ============ 阶段二：应用（校验已全部通过，不会中途失败） ============
            UndoNative.RecordObject(go, "AI Modify GameObject");
            UndoNative.RecordObject(go.transform, "AI Modify Transform");

            if (newName != null) go.name = newName;
            if (newActive.HasValue) go.SetActive(newActive.Value);
            if (newPos.HasValue) go.transform.localPosition = newPos.Value;
            if (newRot.HasValue) go.transform.localEulerAngles = newRot.Value;
            if (newScale.HasValue) go.transform.localScale = newScale.Value;
            if (newTag != null) go.tag = newTag; // tag 不支持 Undo（已有警告）
            if (newLayer.HasValue) go.layer = newLayer.Value;
            if (newParent != null) UndoNative.SetTransformParent(go.transform, newParent.transform, "AI Modify Parent");

            MarkDirty(go);
            AiUndoGroup.TryCommit("modify_gameobject");

            var inspectPayload = new JObject { ["instanceId"] = go.GetInstanceID(), ["includeComponents"] = false };
            var verification = StateAndSceneTools.InspectGameObject(inspectPayload);
            return AiResult.Ok(
                new JObject
                {
                    ["instanceId"] = go.GetInstanceID(),
                    ["path"] = AiObjectResolver.HierarchyPath(go),
                    ["name"] = go.name,
                    ["active"] = go.activeSelf,
                    ["tag"] = go.tag,
                    ["layer"] = go.layer,
                    ["position"] = new JArray(go.transform.localPosition.x, go.transform.localPosition.y, go.transform.localPosition.z),
                    ["parent"] = go.transform.parent != null ? AiObjectResolver.HierarchyPath(go.transform.parent.gameObject) : null,
                    ["changedFields"] = new JArray(changes.Properties().Select(x => (JToken)x.Name).ToArray()),
                },
                warnings,
                (JObject)verification.Data.DeepClone());
        }

        // ---------------------------------------------------------------- add / remove component

        public static AiResult AddComponent(JObject p)
        {
            var guard = AiEditorGuard.CheckMutationAllowed("add_component");
            if (guard != null) return guard;

            var (go, _, err) = AiObjectResolver.ResolveGameObject(p);
            if (err != null) return err;

            if (!AiParams.TryString(p, "componentType", out string typeName) || string.IsNullOrWhiteSpace(typeName))
                return AiParams.Err("缺少参数 componentType（组件类型名）");

            var (type, terr) = AiObjectResolver.ResolveComponentType(typeName);
            if (terr != null) return terr;

            if (type == typeof(Transform) || type == typeof(RectTransform))
                return AiResult.Fail(AiErrorCodes.InvalidArgument,
                    $"不能添加 {type.Name}（Transform 是每个 GameObject 固有的）。");
            if (!typeof(Component).IsAssignableFrom(type))
                return AiResult.Fail(AiErrorCodes.InvalidArgument, $"{typeName} 不是 UnityEngine.Component 类型");

            if (go.GetComponent(type) != null)
                return AiResult.Fail(AiErrorCodes.InvalidArgument,
                    $"GameObject '{go.name}' 已存在组件 {type.FullName}");

            AiUndoGroup.TryBegin();
            Component comp;
            try { comp = UndoNative.AddComponent(go, type); }
            catch (Exception ex)
            {
                return AiResult.Fail(AiErrorCodes.InvalidArgument,
                    $"添加组件失败：{ex.Message}（可能缺少依赖组件或类型不允许）");
            }

            MarkDirty(go);
            AiUndoGroup.TryCommit("add_component");
            var verification = SerializationUtil.InspectComponent(comp, 30);
            return AiResult.Ok(
                new JObject
                {
                    ["instanceId"] = go.GetInstanceID(),
                    ["path"] = pathOf(go),
                    ["componentType"] = type.FullName,
                    ["componentInstanceId"] = comp.GetInstanceID(),
                },
                null,
                verification);
        }

        public static AiResult RemoveComponent(JObject p)
        {
            var guard = AiEditorGuard.CheckMutationAllowed("remove_component");
            if (guard != null) return guard;

            var (go, path, err) = AiObjectResolver.ResolveGameObject(p);
            if (err != null) return err;

            Component comp;
            if (AiParams.TryInt(p, "componentInstanceId", out var cid))
            {
                comp = UnityEditorInternal.InternalEditorUtility.GetObjectFromInstanceID(cid) as Component;
                if (comp == null)
                    return AiResult.Fail(AiErrorCodes.NotFound, $"未找到组件 instanceId={cid}");
                if (comp.gameObject != go)
                    return AiParams.Err("componentInstanceId 不属于目标 GameObject");
            }
            else
            {
                if (!AiParams.TryString(p, "componentType", out var typeName) || string.IsNullOrWhiteSpace(typeName))
                    return AiParams.Err("需要 componentType 或 componentInstanceId 参数");

                var (type, terr) = AiObjectResolver.ResolveComponentType(typeName);
                if (terr != null) return terr;

                var existing = go.GetComponents(type);
                if (existing.Length == 0)
                    return AiResult.Fail(AiErrorCodes.NotFound,
                        $"GameObject '{go.name}' 上没有组件 {type.FullName}");
                if (existing.Length > 1)
                    return AiResult.Fail(AiErrorCodes.AmbiguousTarget,
                        $"存在 {existing.Length} 个 {type.FullName}；请用 componentInstanceId 指定",
                        new JObject { ["candidates"] = new JArray(existing.Select(c => (JToken)c.GetInstanceID()).ToArray()) });
                comp = existing[0];
            }

            if (comp is Transform)
                return AiResult.Fail(AiErrorCodes.InvalidArgument, "不能移除 Transform 组件");

            AiUndoGroup.TryBegin();
            int removedId = comp.GetInstanceID();
            var removedType = comp.GetType().FullName;
            UndoNative.DestroyObjectImmediate(comp);
            MarkDirty(go);
            AiUndoGroup.TryCommit("remove_component");
            return AiResult.Ok(
                new JObject
                {
                    ["instanceId"] = go.GetInstanceID(),
                    ["path"] = path,
                    ["componentType"] = removedType,
                    ["componentInstanceId"] = removedId,
                    ["remaining"] = new JArray(go.GetComponents<Component>().Where(c => c != null).Select(c => (JToken)c.GetType().FullName).ToArray()),
                },
                null,
                new JObject { ["removedInstanceId"] = removedId });
        }

        // ---------------------------------------------------------------- serialized property

        public static AiResult SetSerializedProperty(JObject p)
        {
            var guard = AiEditorGuard.CheckMutationAllowed("set_serialized_property");
            if (guard != null) return guard;

            var (go, path, err) = AiObjectResolver.ResolveGameObject(p);
            if (err != null) return err;

            if (!AiParams.TryString(p, "propertyPath", out var propPath) || string.IsNullOrWhiteSpace(propPath))
                return AiParams.Err("缺少参数 propertyPath（序列化属性路径，如 m_IsTrigger）");
            if (p["value"] == null)
                return AiParams.Err("缺少参数 value");
            var value = p["value"];

            Component comp;
            if (AiParams.TryInt(p, "componentInstanceId", out var cid))
            {
                comp = UnityEditorInternal.InternalEditorUtility.GetObjectFromInstanceID(cid) as Component;
                if (comp == null)
                    return AiResult.Fail(AiErrorCodes.NotFound, $"未找到组件 instanceId={cid}");
                if (comp.gameObject != go)
                    return AiParams.Err("componentInstanceId 不属于目标 GameObject");
            }
            else
            {
                if (!AiParams.TryString(p, "componentType", out var typeName) || string.IsNullOrWhiteSpace(typeName))
                    return AiParams.Err("需要 componentType 或 componentInstanceId 参数");
                var (type, terr) = AiObjectResolver.ResolveComponentType(typeName);
                if (terr != null) return terr;
                if (type == typeof(Transform)) comp = go.transform;
                else
                {
                    var existing = go.GetComponents(type);
                    if (existing.Length == 0)
                        return AiResult.Fail(AiErrorCodes.NotFound,
                            $"GameObject '{go.name}' 上没有组件 {type.FullName}");
                    if (existing.Length > 1)
                        return AiResult.Fail(AiErrorCodes.AmbiguousTarget,
                            $"存在 {existing.Length} 个 {type.FullName}；请用 componentInstanceId 指定",
                            new JObject { ["candidates"] = new JArray(existing.Select(c => (JToken)c.GetInstanceID()).ToArray()) });
                    comp = existing[0];
                }
            }

            var so = new SerializedObject(comp);
            var prop = so.FindProperty(propPath);
            if (prop == null)
                return AiResult.Fail(AiErrorCodes.NotFound,
                    $"组件 {comp.GetType().FullName} 上不存在序列化字段 {propPath}",
                    new JObject { ["available"] = new JArray(ListFields(so).ToArray()) });

            string applyError = null;
            AiUndoGroup.TryBegin();
            UndoNative.RecordObject(comp, $"AI Set {propPath}");
            if (!SetPropertyValue(prop, value, out applyError))
            {
                // 转换失败：修改只停留在 SerializedObject 缓冲区，未 ApplyModifiedProperties，对象状态未变。
                return AiResult.Fail(AiErrorCodes.InvalidArgument, applyError,
                    new JObject { ["propertyPath"] = propPath, ["componentType"] = comp.GetType().FullName });
            }
            so.ApplyModifiedProperties();
            MarkDirty(go);
            AiUndoGroup.TryCommit("set_serialized_property");

            var verification = new JObject
            {
                ["instanceId"] = go.GetInstanceID(),
                ["componentInstanceId"] = comp.GetInstanceID(),
                ["wasPlayMode"] = false,
            };
            try
            {
                var so2 = new SerializedObject(comp);
                var p2 = so2.FindProperty(propPath);
                if (p2 != null) verification["valueAfter"] = DescribePropValue(p2);
            }
            catch { }

            return AiResult.Ok(new JObject
            {
                ["instanceId"] = go.GetInstanceID(),
                ["path"] = path,
                ["componentType"] = comp.GetType().FullName,
                ["componentInstanceId"] = comp.GetInstanceID(),
                ["propertyPath"] = propPath,
                ["value"] = value,
            }, null, verification);
        }

        private static List<string> ListFields(SerializedObject so)
        {
            var list = new List<string>();
            var it = so.GetIterator();
            bool enter = true;
            int n = 0;
            while (it.NextVisible(enter))
            {
                enter = false;
                list.Add(it.propertyPath);
                if (++n >= 100) break;
            }
            return list;
        }

        private static JToken DescribePropValue(SerializedProperty prop)
        {
            try
            {
                switch (prop.propertyType)
                {
                    case SerializedPropertyType.String: return prop.stringValue;
                    case SerializedPropertyType.Integer: return prop.longValue;
                    case SerializedPropertyType.Float: return (double)prop.doubleValue;
                    case SerializedPropertyType.Boolean: return prop.boolValue;
                    case SerializedPropertyType.Enum: return prop.enumValueIndex >= 0 && prop.enumValueIndex < prop.enumNames.Length
                            ? prop.enumNames[prop.enumValueIndex] : prop.enumValueIndex;
                    case SerializedPropertyType.Vector2: return new JArray(prop.vector2Value.x, prop.vector2Value.y);
                    case SerializedPropertyType.Vector3: return new JArray(prop.vector3Value.x, prop.vector3Value.y, prop.vector3Value.z);
                    case SerializedPropertyType.Vector4: return new JArray(prop.vector4Value.x, prop.vector4Value.y, prop.vector4Value.z, prop.vector4Value.w);
                    case SerializedPropertyType.Color:
                        var c = prop.colorValue;
                        return new JObject { ["r"] = c.r, ["g"] = c.g, ["b"] = c.b, ["a"] = c.a };
                    case SerializedPropertyType.ObjectReference:
                        return prop.objectReferenceValue?.name;
                    default: return prop.isArray ? new JObject { ["arraySize"] = prop.arraySize } : prop.propertyPath;
                }
            }
            catch { return null; }
        }

        private static bool SetPropertyValue(SerializedProperty prop, JToken value, out string error)
        {
            error = null;
            try
            {
                switch (prop.propertyType)
                {
                    case SerializedPropertyType.String:
                        if (value.Type != JTokenType.String) { error = $"value 需要字符串，收到 {value.Type}"; return false; }
                        prop.stringValue = (string)value; return true;
                    case SerializedPropertyType.Boolean:
                        if (value.Type != JTokenType.Boolean) { error = $"value 需要布尔值，收到 {value.Type}"; return false; }
                        prop.boolValue = (bool)value; return true;
                    case SerializedPropertyType.Integer:
                        prop.longValue = Convert.ToInt64(((JValue)value).Value, CultureInfo.InvariantCulture); return true;
                    case SerializedPropertyType.Float:
                        double d = Convert.ToDouble(((JValue)value).Value, CultureInfo.InvariantCulture);
                        if (double.IsNaN(d) || double.IsInfinity(d)) { error = "value 不是有效数值"; return false; }
                        prop.floatValue = (float)d; return true;
                    case SerializedPropertyType.Enum:
                        if (value.Type == JTokenType.String)
                        {
                            int idx = Array.IndexOf(prop.enumNames, (string)value);
                            if (idx < 0) { error = $"枚举值 {(string)value} 不存在；可选：{string.Join(",", prop.enumNames)}"; return false; }
                            prop.enumValueIndex = idx;
                        }
                        else prop.enumValueIndex = Convert.ToInt32(((JValue)value).Value, CultureInfo.InvariantCulture);
                        return true;
                    case SerializedPropertyType.Vector2:
                        prop.vector2Value = ToVec2(value, ref error); return error == null;
                    case SerializedPropertyType.Vector3:
                        prop.vector3Value = ToVec3(value, ref error); return error == null;
                    case SerializedPropertyType.Vector4:
                        prop.vector4Value = ToVec4(value, ref error); return error == null;
                    case SerializedPropertyType.Color:
                        prop.colorValue = ToColor(value, ref error); return error == null;
                    case SerializedPropertyType.ObjectReference:
                        return SetObjectRef(prop, value, out error);
                    default:
                        if (prop.isArray) return SetArray(prop, value, out error);
                        error = $"不支持的序列化属性类型：{prop.propertyType}（{prop.propertyPath}）";
                        return false;
                }
            }
            catch (Exception ex)
            {
                error = $"value 转换失败：{ex.Message}";
                return false;
            }
        }

        private static Vector2 ToVec2(JToken v, ref string error)
        {
            if (v is JArray a && a.Count >= 2) return new Vector2((float)a[0], (float)a[1]);
            if (v is JObject o) return new Vector2((float)(o["x"] ?? 0f), (float)(o["y"] ?? 0f));
            error = "Vector2 值需要数组 [x,y] 或对象 {x,y}";
            return Vector2.zero;
        }

        private static Vector3 ToVec3(JToken v, ref string error)
        {
            if (v is JArray a && a.Count >= 3) return new Vector3((float)a[0], (float)a[1], (float)a[2]);
            if (v is JObject o) return new Vector3((float)(o["x"] ?? 0f), (float)(o["y"] ?? 0f), (float)(o["z"] ?? 0f));
            error = "Vector3 值需要数组 [x,y,z] 或对象 {x,y,z}";
            return Vector3.zero;
        }

        private static Vector4 ToVec4(JToken v, ref string error)
        {
            if (v is JArray a && a.Count >= 4) return new Vector4((float)a[0], (float)a[1], (float)a[2], (float)a[3]);
            if (v is JObject o) return new Vector4((float)(o["x"] ?? 0f), (float)(o["y"] ?? 0f), (float)(o["z"] ?? 0f), (float)(o["w"] ?? 0f));
            error = "Vector4 值需要数组 [x,y,z,w] 或对象 {x,y,z,w}";
            return Vector4.zero;
        }

        private static Color ToColor(JToken v, ref string error)
        {
            if (v is JArray a && a.Count >= 4) return new Color((float)a[0], (float)a[1], (float)a[2], (float)a[3]);
            var o = v as JObject;
            if (o != null) return new Color((float)(o["r"] ?? 0f), (float)(o["g"] ?? 0f), (float)(o["b"] ?? 0f), (float)(o["a"] ?? 1f));
            error = "Color 值需要数组 [r,g,b,a] 或对象 {r,g,b,a}";
            return Color.white;
        }

        private static bool SetObjectRef(SerializedProperty prop, JToken value, out string error)
        {
            error = null;
            if (value.Type == JTokenType.Null) { prop.objectReferenceValue = null; return true; }
            if (value.Type != JTokenType.String)
            { error = "ObjectReference 值需要资源路径字符串或 null"; return false; }

            string path = (string)value;
            var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
            if (asset == null)
            {
                // 尝试按名称全局查找（唯一才接受）
                var all = AssetDatabase.FindAssets((string)value)
                    .Select(AssetDatabase.GUIDToAssetPath).ToList();
                if (all.Count == 0) { error = $"资源不存在：{path}（请使用 AssetDatabase 路径）"; return false; }
                if (all.Count > 1) { error = $"资源名 {path} 匹配 {all.Count} 个资产，请使用完整路径；候选：{string.Join(", ", all.Take(8))}"; return false; }
                asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(all[0]);
            }
            var targetType = SerializedTypeOf(prop);
            if (targetType != null && asset != null && !targetType.IsAssignableFrom(asset.GetType()))
            { error = $"资源类型不匹配：需要 {targetType.Name}，实际 {asset.GetType().Name}"; return false; }
            prop.objectReferenceValue = asset;
            return true;
        }

        private static Type SerializedTypeOf(SerializedProperty prop)
        {
            try
            {
                var obj = prop.serializedObject.targetObject;
                var fieldInfo = obj.GetType().GetField(prop.propertyPath,
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic);
                return fieldInfo?.FieldType;
            }
            catch { return null; }
        }

        private static bool SetArray(SerializedProperty prop, JToken value, out string error)
        {
            error = null;
            if (value.Type != JTokenType.Array) { error = "数组属性需要数组值"; return false; }
            var arr = (JArray)value;
            if (arr.Count > 200) { error = $"数组值超过 200 个元素限制（{arr.Count}）"; return false; }
            prop.ClearArray();
            for (int i = 0; i < arr.Count; i++)
            {
                prop.InsertArrayElementAtIndex(i);
                var el = prop.GetArrayElementAtIndex(i);
                if (!SetPropertyValue(el, arr[i], out error))
                {
                    error = $"数组第 {i} 项失败：{error}";
                    return false;
                }
            }
            return true;
        }

        // ---------------------------------------------------------------- scene / play mode / undo

        public static AiResult SaveScene(JObject p)
        {
            var guard = AiEditorGuard.CheckMutationAllowed("save_scene");
            if (guard != null) return guard;

            // 覆盖场景属于高危险操作：必须显式确认 confirm=true；
            // 可选 expectedPath 进一步锁定目标场景路径（防误存）。
            bool confirmed = false;
            if (AiParams.TryBool(p, "confirm", out var cf)) confirmed = cf;
            if (!confirmed)
                return AiResult.Fail(AiErrorCodes.InvalidArgument,
                    "save_scene 会覆盖当前场景文件；请显式传入 confirm=true（建议同时传 expectedPath 锁定目标路径）",
                    new JObject { ["hint"] = "操作协议：先 get_editor_state 确认场景，再 save_scene(confirm=true, expectedPath=...) " });

            var scene = ActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                return AiResult.Fail(AiErrorCodes.NotFound, "没有可保存的活动场景");
            if (string.IsNullOrEmpty(scene.path))
                return AiResult.Fail(AiErrorCodes.NotFound,
                    "当前场景尚未保存到磁盘（untitled），无法用 SaveScene 覆盖；请先在 Unity 中另存为");

            if (AiParams.TryString(p, "expectedPath", out var expected) && !string.IsNullOrEmpty(expected))
            {
                if (!scene.path.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    return AiResult.Fail(AiErrorCodes.NotFound,
                        $"expectedPath 与当前场景不符：期望 {expected}，实际 {scene.path}",
                        new JObject { ["currentPath"] = scene.path });
            }

            bool ok = EditorSceneManager.SaveScene(scene);
            if (!ok)
                return AiResult.Fail(AiErrorCodes.InternalError, "SaveScene 返回失败（检查磁盘权限/只读状态）");

            return AiResult.Ok(new JObject
            {
                ["path"] = scene.path,
                ["name"] = scene.name,
                ["saved"] = true,
                ["isDirty"] = scene.isDirty,
            }, null, new JObject { ["isDirtyAfter"] = scene.isDirty });
        }

        public static AiResult EnterPlayMode(JObject p)
        {
            if (AiEditorGuard.IsCompiling)
                return AiResult.Fail(AiErrorCodes.EditorBusy, "编译期间不能进入 Play 模式");
            if (EditorApplication.isPlaying)
                return AiResult.Ok(new JObject { ["requested"] = true, ["alreadyPlaying"] = true, ["isPlaying"] = true },
                    new List<string> { "已处于 Play 模式，未重复进入" },
                    new JObject { ["isPlaying"] = true });

            EditorApplication.EnterPlaymode();
            return AiResult.Ok(new JObject { ["requested"] = true, ["isPlaying"] = EditorApplication.isPlaying },
                new List<string> { "进入 Play 模式是异步的，请稍后用 get_editor_state 确认" },
                new JObject { ["isPlaying"] = EditorApplication.isPlaying });
        }

        public static AiResult ExitPlayMode(JObject p)
        {
            if (!EditorApplication.isPlaying)
                return AiResult.Ok(new JObject { ["requested"] = true, ["alreadyStopped"] = true, ["isPlaying"] = false },
                    new List<string> { "当前不在 Play 模式" },
                    new JObject { ["isPlaying"] = false });

            EditorApplication.ExitPlaymode();
            return AiResult.Ok(new JObject { ["requested"] = true, ["isPlaying"] = EditorApplication.isPlaying },
                new List<string> { "退出 Play 模式是异步的，请稍后用 get_editor_state 确认" },
                new JObject { ["isPlaying"] = EditorApplication.isPlaying });
        }

        /// <summary>
        /// Undo：只撤销"属于 AI 的 Undo 组"（组名以 "AI:" 开头，由每次写操作打标）。
        /// 栈顶组不是 AI 组时**拒绝执行**（不触碰用户操作），返回结构化错误。
        /// 每个 AI 写操作组 = 一个撤销单元。
        /// </summary>
        public static AiResult Undo(JObject p)
        {
            int steps = 1;
            if (AiParams.TryInt(p, "steps", out var st)) steps = st;
            steps = Mathf.Clamp(steps, 1, 50);

            if (!AiUndoGroup.CurrentIsAi())
                return AiResult.Fail(AiErrorCodes.NotFound,
                    $"栈顶 Undo 组不是 AI 操作（当前组：{(AiUndoGroup.Title() ?? "未知")}）；为避免撤销用户操作，已拒绝执行",
                    new JObject { ["hint"] = "请先确认最近的操作属于 AI（create/modify/add/remove/set_serialized_property 均会打标 AI:*）" });

            var perStepTrace = new JArray();
            for (int i = 0; i < steps; i++)
            {
                if (!AiUndoGroup.CurrentIsAi()) break; // 撤完 AI 组即停，绝不继续
                string name = AiUndoGroup.Title();
                UndoNative.PerformUndo();
                perStepTrace.Add(name ?? "AI:");
            }
            MarkDirty();

            return AiResult.Ok(new JObject
            {
                ["steps"] = perStepTrace.Count,
                ["undoneGroups"] = perStepTrace,
                ["remainingAiGroups"] = AiUndoGroup.CurrentIsAi(),
            }, null, new JObject { ["note"] = "仅限 AI 组；若 remainingAiGroups=false 说明 AI 组已全部撤完" });
        }

        public static AiResult Redo(JObject p)
        {
            int steps = 1;
            if (AiParams.TryInt(p, "steps", out var st)) steps = st;
            steps = Mathf.Clamp(steps, 1, 50);

            // Redo 栈为全局队列，无法预知将恢复的组；保持"最近一步"语义并提示调用方
            // 用 verifyInstanceId 锚定核对（Redo 主要出现在紧跟 Undo 的场景）。
            bool hasAnchor = AiParams.TryInt(p, "verifyInstanceId", out var anchorId);
            string expect = null;
            if (AiParams.TryString(p, "expect", out var ex)) expect = ex;

            for (int i = 0; i < steps; i++) UndoNative.PerformRedo();
            MarkDirty();

            var verification = new JObject { ["note"] = "Redo 为全局重做栈（无法预知组归属）；请用锚点核对" };
            if (hasAnchor)
            {
                var anchorAfter = UnityEditorInternal.InternalEditorUtility.GetObjectFromInstanceID(anchorId);
                bool gone = anchorAfter == null;
                verification["verifyInstanceId"] = anchorId;
                verification["assertedExists"] = anchorAfter != null;
                if (expect == "exists" && gone)
                    verification["warning"] = "重做后锚点对象不存在：重做栈状态与预期不符";
                if (expect == "gone" && !gone)
                    verification["warning"] = "重做后锚点对象仍存在：重做栈状态与预期不符";
            }

            return AiResult.Ok(new JObject { ["steps"] = steps },
                new List<string> { "Redo 恢复的是全局栈最近步骤（无法预知归属）；建议紧跟 Undo 使用并以锚点核对" },
                verification);
        }

        private static string pathOf(GameObject go) => AiObjectResolver.HierarchyPath(go);
    }
}
