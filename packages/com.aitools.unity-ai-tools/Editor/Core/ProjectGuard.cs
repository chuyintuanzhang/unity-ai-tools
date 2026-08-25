using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityAiTools
{
    /// <summary>
    /// 项目范围守卫：所有文件操作（apply_text_patch 等）只允许落在当前项目内部白名单路径。
    /// </summary>
    public static class ProjectGuard
    {
        public static string ProjectRoot =>
            Path.GetDirectoryName(Application.dataPath); // .../Assets 的父目录

        private static readonly string[] AllowedExtensions =
        {
            ".cs", ".txt", ".json", ".md", ".xml", ".yaml", ".yml", ".shader", ".cginc",
            ".compute", ".hlsl", ".glsl", ".asmdef", ".uss", ".uxml"
        };

        private static readonly string[] ForbiddenDirFragments =
        {
            "\\projectsettings\\", "\\library\\", "\\temp\\", "\\obj\\", "\\logs\\",
            "/projectsettings/", "/library/", "/temp/", "/obj/", "/logs/"
        };

        /// <summary>规范化为项目内绝对路径；非法返回 null + 原因。</summary>
        public static (string abs, bool ok, string reason) Resolve(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return (null, false, "路径为空");

            string root = Path.GetFullPath(ProjectRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string candidate = input.Replace('/', Path.DirectorySeparatorChar);

            // 允许 "Assets/..." 相对路径或绝对路径
            string abs = Path.IsPathRooted(candidate)
                ? Path.GetFullPath(candidate)
                : Path.GetFullPath(Path.Combine(ProjectRoot, candidate));

            if (!abs.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !abs.Equals(root.TrimEnd('\\')))
                return (null, false, $"路径超出项目范围：{abs}");

            string lower = abs.ToLowerInvariant();
            foreach (var frag in ForbiddenDirFragments)
                if (lower.Contains(frag)) return (null, false, $"路径位于禁止目录：{abs}");

            string ext = Path.GetExtension(abs).ToLowerInvariant();
            if (Array.IndexOf(AllowedExtensions, ext) < 0)
                return (null, false, $"不允许的文件类型：{ext}（允许 {string.Join(",", AllowedExtensions)}）");

            // 项目元数据/资产文件属于危险区（覆盖场景、修 ProjectSettings、改 manifest）
            if (lower.EndsWith("packages\\manifest.json") || lower.EndsWith("packages/manifest.json"))
                return (null, false, "不允许修改 packages/manifest.json");
            if (lower.EndsWith(".meta") || lower.EndsWith(".unity") || lower.EndsWith(".prefab"))
                return (null, false, "不允许修改 Unity 资产二进制/元数据文件（.meta/.unity/.prefab）");
            if (lower.EndsWith("projectsettings\\projectversion.txt"))
                return (null, false, "不允许修改 ProjectSettings");

            return (abs, true, null);
        }

        public static string Sha256Of(string text)
        {
            using var sha = SHA256.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        public static string BackupDir => Path.Combine(ProjectRoot, "Temp", "AiToolsPatches");
    }
}
