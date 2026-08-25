using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;

namespace UnityAiTools.Tools
{
    /// <summary>脚本类：apply_text_patch / request_compilation / get_compilation_state</summary>
    public static class ScriptTools
    {
        public static AiResult ApplyTextPatch(JObject p)
        {
            if (!AiParams.TryString(p, "path", out string pathArg) || string.IsNullOrWhiteSpace(pathArg))
                return AiParams.Err("缺少参数 path（项目内文件路径，如 Assets/xxx/yyy.cs）");
            if (!AiParams.TryString(p, "patch", out string patch) || string.IsNullOrWhiteSpace(patch))
                return AiParams.Err("缺少参数 patch（unified diff 文本）");

            bool dryRun = false;
            if (AiParams.TryBool(p, "dryRun", out var dr)) dryRun = dr;

            var (abs, ok, reason) = ProjectGuard.Resolve(pathArg);
            if (!ok)
                return AiResult.Fail(AiErrorCodes.Forbidden, reason, new JObject { ["path"] = pathArg });

            if (!File.Exists(abs))
                return AiResult.Fail(AiErrorCodes.NotFound, $"文件不存在：{abs}");

            var info = new FileInfo(abs);
            if (info.Length > 2 * 1024 * 1024)
                return AiResult.Fail(AiErrorCodes.InvalidArgument, $"文件过大（{info.Length} 字节），超过 2MB 限制");

            // ---------- 读取原始字节与编码/行尾探测 ----------
            byte[] originalBytes;
            try { originalBytes = File.ReadAllBytes(abs); }
            catch (Exception ex)
            {
                return AiResult.Fail(AiErrorCodes.InternalError, $"读取文件失败：{ex.Message}");
            }

            bool hasBom = originalBytes.Length >= 3 &&
                          originalBytes[0] == 0xEF && originalBytes[1] == 0xBB && originalBytes[2] == 0xBF;
            if (originalBytes.Length >= 2 &&
                ((originalBytes[0] == 0xFF && originalBytes[1] == 0xFE) ||
                 (originalBytes[0] == 0xFE && originalBytes[1] == 0xFF)))
                return AiResult.Fail(AiErrorCodes.InvalidArgument, "不支持 UTF-16 文件（仅支持 UTF-8/无 BOM）");

            string original = Encoding.UTF8.GetString(originalBytes, hasBom ? 3 : 0, originalBytes.Length - (hasBom ? 3 : 0));

            int crlfCount = CountOccurrences(original, "\r\n");
            int lfCount = CountOccurrences(original, "\n") - crlfCount;
            bool useCrlf = crlfCount > 0 && crlfCount >= lfCount; // 多数派行尾（纯 LF 项目为 false）

            // ---------- 应用补丁（纯文本语义） ----------
            var apply = PatchApplier.Apply(original, patch);
            if (!apply.Ok)
                return AiResult.Fail(AiErrorCodes.InvalidArgument, $"补丁应用失败：{apply.Error}",
                    new JObject { ["path"] = pathArg, ["hint"] = "请基于当前文件内容重新生成 diff" });

            string patchedText = useCrlf ? apply.Applied.Replace("\n", "\r\n") : apply.Applied;
            byte[] newBytes;
            if (hasBom)
            {
                var body = Encoding.UTF8.GetBytes(patchedText);
                newBytes = new byte[3 + body.Length];
                newBytes[0] = 0xEF; newBytes[1] = 0xBB; newBytes[2] = 0xBF;
                Buffer.BlockCopy(body, 0, newBytes, 3, body.Length);
            }
            else
            {
                newBytes = Encoding.UTF8.GetBytes(patchedText);
            }

            string beforeHash = Sha256(originalBytes);

            var warnings = new List<string>();
            if (dryRun)
            {
                warnings.Add("dryRun=true：未写入任何内容");
            }
            else
            {
                try
                {
                    // 备份：保存原始字节（非重建文本），保留完整还原能力
                    Directory.CreateDirectory(ProjectGuard.BackupDir);
                    string backup = Path.Combine(ProjectGuard.BackupDir,
                        $"{Path.GetFileNameWithoutExtension(abs)}_{DateTime.Now:yyyyMMddHHmmss}_{beforeHash.Substring(0, 8)}{Path.GetExtension(abs)}.bak");
                    File.WriteAllBytes(backup, originalBytes);
                    warnings.Add($"已备份原文件（原始字节）：{backup}");

                    // 原子替换：临时文件落盘 → Replace（同卷原子）；失败回退 Copy
                    string tmp = abs + ".ai-tools-tmp";
                    try
                    {
                        File.WriteAllBytes(tmp, newBytes);
                        try { File.Replace(tmp, abs, null); }
                        catch
                        {
                            File.Copy(tmp, abs, true);
                            File.Delete(tmp);
                        }
                    }
                    finally { if (File.Exists(tmp)) try { File.Delete(tmp); } catch { } }

                    try { AssetDatabase.ImportAsset(ToProjectRelative(abs)); } catch { }
                }
                catch (Exception ex)
                {
                    return AiResult.Fail(AiErrorCodes.InternalError, $"写入文件失败：{ex.Message}（原文件未变）");
                }
            }

            byte[] verifyBytes = dryRun ? originalBytes : File.ReadAllBytes(abs);
            return AiResult.Ok(new JObject
            {
                ["path"] = pathArg,
                ["absolutePath"] = abs,
                ["dryRun"] = dryRun,
                ["hunks"] = apply.HunkCount,
                ["added"] = apply.Added,
                ["removed"] = apply.Removed,
                ["totalLines"] = apply.Applied.Count(c => c == '\n'),
                ["encoding"] = hasBom ? "utf8-bom" : "utf8-no-bom",
                ["lineEndings"] = useCrlf ? "crlf" : "lf",
                ["hashBefore"] = beforeHash,
                ["hashAfter"] = Sha256(newBytes),
            }, warnings, new JObject
            {
                ["fileExists"] = File.Exists(abs),
                ["hashMatch"] = Sha256(verifyBytes) == Sha256(newBytes),
            });
        }

        private static int CountOccurrences(string s, string needle)
        {
            int n = 0, idx = 0;
            while ((idx = s.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
            {
                n++;
                idx += needle.Length;
            }
            return n;
        }

        private static string Sha256(byte[] data)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var bytes = sha.ComputeHash(data);
            var sb = new System.Text.StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static string ToProjectRelative(string absPath)
        {
            string root = ProjectGuard.ProjectRoot.TrimEnd('\\', '/');
            string rel = absPath.Substring(root.Length).TrimStart('\\', '/');
            return rel;
        }

        public static AiResult RequestCompilation(JObject p)
        {
            if (EditorApplication.isCompiling)
                return AiResult.Ok(new JObject { ["requested"] = false, ["alreadyCompiling"] = true, ["isCompiling"] = true },
                    new List<string> { "当前已在编译中，未重复请求" },
                    new JObject { ["isCompiling"] = true });

            CompilationPipeline.RequestScriptCompilation();
            return AiResult.Ok(new JObject
            {
                ["requested"] = true,
                ["isCompiling"] = EditorApplication.isCompiling,
                ["note"] = "编译会触发 domain reload，请稍后用 get_compilation_state 查询结果",
            }, null, new JObject { ["isCompiling"] = EditorApplication.isCompiling });
        }

        public static AiResult GetCompilationState(JObject p)
        {
            CompilationTracker.EnsureSubscribed();
            var cs = CompilationTracker.Get();
            bool compiling = EditorApplication.isCompiling || cs.Compiling;
            return AiResult.Ok(new JObject
            {
                ["isCompiling"] = compiling,
                ["hasResult"] = cs.HasResult,
                ["lastSucceeded"] = cs.HasResult && cs.Succeeded,
                ["lastErrorCount"] = cs.ErrorCount,
                ["lastWarningCount"] = cs.WarningCount,
                ["failedAssemblies"] = new JArray(cs.FailedAssemblies),
                ["startedAt"] = cs.StartedAt,
                ["finishedAt"] = cs.FinishedAt,
            }, null, new JObject { ["pollHint"] = "若 isCompiling=true，间隔几秒重试" });
        }
    }
}
