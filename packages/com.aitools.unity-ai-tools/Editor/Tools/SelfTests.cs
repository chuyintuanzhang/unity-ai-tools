using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityAiTools.Tools
{
    /// <summary>
    /// 内置自检（桥专用工具 __run_self_tests，不对外暴露为 MCP 工具）：
    /// 在同一编辑器进程中执行纯逻辑单测与真实场景闭环（创建→检查→撤销→恢复），
    /// 用于无法运行 EditMode 测试运行器时的等价验证。
    /// </summary>
    public static class SelfTests
    {
        public static AiResult Run(JObject p)
        {
            var results = new JArray();
            int passed = 0, failed = 0;

            void Check(string name, Action test)
            {
                try
                {
                    test();
                    results.Add(new JObject { ["name"] = name, ["ok"] = true });
                    passed++;
                }
                catch (Exception ex)
                {
                    results.Add(new JObject { ["name"] = name, ["ok"] = false, ["error"] = ex.Message });
                    failed++;
                }
            }

            // ---------- 纯逻辑：补丁 ----------
            Check("patch_simple_modify", () => PatchApplierTestsBase.SimpleModify());
            Check("patch_insert_top", () => PatchApplierTestsBase.InsertTop());
            Check("patch_context_mismatch", () => PatchApplierTestsBase.ContextMismatch());
            Check("patch_no_trailing_newline", () => PatchApplierTestsBase.NoTrailingNewline());

            // ---------- 纯逻辑：路径守卫 ----------
            Check("path_guard_forbids_projectsettings", () =>
            {
                var (_, ok1, _) = AiTestsSupport.ResolveForTest("ProjectSettings/ProjectVersion.txt");
                if (ok1) throw new Exception("应拒绝 ProjectSettings 路径");
            });
            Check("path_guard_forbids_asset_binary", () =>
            {
                var (_, ok2, _) = AiTestsSupport.ResolveForTest("Assets/Scene/foo.unity");
                if (ok2) throw new Exception("应拒绝 .unity 文件");
            });
            Check("path_guard_allows_cs", () =>
            {
                var (_, ok3, _) = AiTestsSupport.ResolveForTest("Assets/Editor/AiTools/TestTmp.cs");
                if (!ok3) throw new Exception("应允许 .cs 文件");
            });

            // ---------- 真实场景闭环（临时 additive 场景，结束即丢弃 —— 不污染用户场景） ----------
            string objName = "__AITEST_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            int instanceId = 0;
            var tempScene = UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Additive);
            UnityEngine.SceneManagement.Scene oldActive = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            try
            {
                UnityEngine.SceneManagement.SceneManager.SetActiveScene(tempScene);
                Check("scene_create_object", () =>
                {
                    var r = MutationTools.CreateGameObject(new JObject { ["name"] = objName, ["scale"] = new JArray(1, 1, 1) });
                    if (!r.Success) throw new Exception(r.Error.Message);
                    instanceId = (int)r.Data["instanceId"];
                    if (instanceId == 0) throw new Exception("instanceId 为 0");
                });
                Check("scene_modify_txn_atomic", () =>
                {
                    // 非法 tag 与合法 name 混合：必须整体失败且无任何部分修改
                    var r = MutationTools.ModifyGameObject(new JObject
                    {
                        ["instanceId"] = instanceId,
                        ["changes"] = new JObject { ["name"] = "SHOULD_NOT_APPLY", ["tag"] = "NotARealTag_xyz" },
                    });
                    if (r.Success) throw new Exception("应因非法 tag 失败");
                    var insp = StateAndSceneTools.InspectGameObject(new JObject { ["instanceId"] = instanceId });
                    if ((string)insp.Data["name"] != objName)
                        throw new Exception("事务性失败：修改部分生效（name 被改了）");
                });
                Check("scene_add_component", () =>
                {
                    var r = MutationTools.AddComponent(new JObject { ["instanceId"] = instanceId, ["componentType"] = "UnityEngine.BoxCollider" });
                    if (!r.Success) throw new Exception(r.Error.Message);
                });
            Check("scene_set_property", () =>
            {
                var r = MutationTools.SetSerializedProperty(new JObject
                {
                    ["instanceId"] = instanceId,
                    ["componentType"] = "UnityEngine.BoxCollider",
                    ["propertyPath"] = "m_Size",
                    ["value"] = new JObject { ["x"] = 1.0, ["y"] = 2.0, ["z"] = 3.0 },
                });
                if (!r.Success) throw new Exception(r.Error.Message);
                var after = r.Verification?["valueAfter"] as JArray;
                if (after == null || after.Count < 3 || Math.Abs((double)after[0] - 1.0) > 0.001)
                    throw new Exception("字段回读不符");
            });
            Check("scene_verify_inspect", () =>
            {
                var r = StateAndSceneTools.InspectGameObject(new JObject { ["instanceId"] = instanceId });
                if (!r.Success) throw new Exception(r.Error.Message);
                if ((string)r.Data["name"] != objName) throw new Exception("名字不符");
            });
            Check("scene_undo_restores", () =>
            {
                // 3 个撤销分组：创建对象 → 添加组件 → 设置字段。最多撤销 5 次直到对象消失。
                for (int i = 0; i < 5 && objExists(); i++)
                {
                    var r = MutationTools.Undo(new JObject { ["steps"] = 1 });
                    if (!r.Success) throw new Exception("undo 失败: " + r.Error.Message);
                }
                if (objExists()) throw new Exception("撤销后对象仍存在");
            });
            }
            finally
            {
                // 关闭并丢弃临时场景（不保存），全局 Undo 栈在下一个 EditMode 会话自动清空
                try { UnityEngine.SceneManagement.SceneManager.SetActiveScene(oldActive); } catch { }
                try { UnityEditor.SceneManagement.EditorSceneManager.CloseScene(tempScene, true); } catch { }
            }

            var data = new JObject
            {
                ["passed"] = passed,
                ["failed"] = failed,
                ["results"] = results,
                ["testScene"] = "temp-scene-discarded",
            };
            return failed == 0
                ? AiResult.Ok(data)
                : AiResult.Fail(AiErrorCodes.InternalError, $"{failed} 个自检用例失败", data);
        }

        private static bool objExists()
        {
            foreach (var s in Scenes.AllLoaded())
                foreach (var go in s.GetRootGameObjects())
                    if (go.name.StartsWith("__AITEST_")) return true;
            return false;
        }
    }

    /// <summary>共享测试逻辑（EditMode 测试与内置自检共用）。</summary>
    public static class PatchApplierTestsBase
    {
        public static void SimpleModify()
        {
            var r = PatchApplier.Apply("line1\nline2\nline3\n", "@@ -1,3 +1,3 @@\n line1\n-line2\n+LINE2\n line3\n");
            Assert2(r.Ok, r.Error);
            Assert2(r.Applied == "line1\nLINE2\nline3\n", "内容不符");
        }

        public static void InsertTop()
        {
            var r = PatchApplier.Apply("a\nb\n", "@@ -1,0 +1,2 @@\n+x\n+y\n");
            Assert2(r.Ok, r.Error);
            Assert2(r.Applied == "x\ny\na\nb\n", "内容不符");
        }

        public static void ContextMismatch()
        {
            var r = PatchApplier.Apply("a\nb\nzzz\n", "@@ -1,3 +1,3 @@\n a\n-b\n+BB\n qqq\n");
            Assert2(!r.Ok, "应失败");
        }

        public static void NoTrailingNewline()
        {
            var r = PatchApplier.Apply("a\nb", "@@ -1,2 +1,2 @@\n a\n-b\n+B\n");
            Assert2(r.Ok, r.Error);
            Assert2(r.Applied == "a\nB", "应有/无换行保持");
        }

        private static void Assert2(bool cond, string msg)
        {
            if (!cond) throw new Exception(msg ?? "断言失败");
        }
    }

    /// <summary>路径守卫测试辅助（暴露 Resolve）。</summary>
    public static class AiTestsSupport
    {
        public static (string abs, bool ok, string reason) ResolveForTest(string input) => ProjectGuard.Resolve(input);
    }
}
