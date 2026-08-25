using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace UnityAiTools.Tools
{
    /// <summary>
    /// 工具链维护：refresh_assets —— 真实导入 Assets（等效 Unity 菜单 Assets ▸ Refresh）。
    /// 导入后若脚本有变化会自动触发编译（编译会 domain reload，桥自动重连）。
    /// </summary>
    public static class RefreshTools
    {
        public static AiResult RefreshAssets(JObject p)
        {
            bool forceSynchronous = true;
            if (AiParams.TryBool(p, "forceSynchronous", out var fs)) forceSynchronous = fs;

            var warnings = new List<string>();

            string[] before = null;
            try { before = AssetDatabase.GetAllAssetPaths(); } catch { }

            var options = forceSynchronous
                ? ImportAssetOptions.ForceSynchronousImport
                : ImportAssetOptions.Default;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            AssetDatabase.Refresh(options);
            sw.Stop();

            int newAssets = 0;
            if (before != null)
            {
                try
                {
                    string[] after = AssetDatabase.GetAllAssetPaths();
                    var beforeSet = new HashSet<string>(before);
                    newAssets = after.Count(a => !beforeSet.Contains(a));
                }
                catch { }
            }

            bool compiling = EditorApplication.isCompiling;
            if (compiling)
                warnings.Add("导入检测到脚本变更，Unity 已开始编译（编译期间桥在 domain reload 后自动恢复）。");

            return AiResult.Ok(new JObject
            {
                ["refreshed"] = true,
                ["forceSynchronous"] = forceSynchronous,
                ["elapsedMs"] = sw.ElapsedMilliseconds,
                ["newAssets"] = newAssets,
                ["isCompiling"] = compiling,
                ["note"] = "若 isCompiling=true，请用 get_compilation_state 轮询至完成。",
            }, warnings, new JObject { ["isCompiling"] = compiling });
        }
    }
}
