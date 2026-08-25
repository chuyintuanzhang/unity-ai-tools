using Newtonsoft.Json.Linq;
using UnityEditor;

namespace UnityAiTools.Tools
{
    /// <summary>
    /// 桥内部工具（不暴露给 MCP 目录）：临时 additive 场景的创建与丢弃。
    /// 用于让 smoke/验收脚本在隔离场景中执行写闭环 —— 零污染用户场景。
    /// </summary>
    public static class TestSceneTools
    {
        private static UnityEngine.SceneManagement.Scene? current;

        public static AiResult Open(JObject p)
        {
            CloseQuietly(); // 先丢弃残留

            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Additive);
            if (!scene.IsValid())
                return AiResult.Fail(AiErrorCodes.InternalError, "创建临时场景失败");
            current = scene;

            var old = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            UnityEngine.SceneManagement.SceneManager.SetActiveScene(scene);

            return AiResult.Ok(new JObject
            {
                ["opened"] = true,
                ["sceneName"] = scene.name,
                ["previousActiveScene"] = old.IsValid() ? old.name : null,
            });
        }

        public static AiResult Close(JObject p)
        {
            bool ok = CloseQuietly();
            return ok
                ? AiResult.Ok(new JObject { ["closed"] = true, ["discarded"] = true })
                : AiResult.Fail(AiErrorCodes.NotFound, "没有打开的临时测试场景");
        }

        private static bool CloseQuietly()
        {
            if (current == null || !current.Value.IsValid()) { current = null; return false; }
            var s = current.Value;
            current = null;
            try
            {
                if (s.isLoaded)
                    UnityEditor.SceneManagement.EditorSceneManager.CloseScene(s, true); // 直接丢弃，不保存
                return true;
            }
            catch { return false; }
        }
    }
}
