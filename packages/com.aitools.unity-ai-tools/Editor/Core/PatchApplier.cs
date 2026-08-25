using System;
using System.Collections.Generic;
using System.Text;

namespace UnityAiTools
{
    /// <summary>
    /// 最小 Unified Diff 应用器（无第三方依赖）：
    /// 支持 @@ -a,b +c,d @@、上下文行、+/- 行、\ No newline at end of file 标记。
    /// 全部校验通过后才返回新内容，绝不部分应用。
    /// </summary>
    public static class PatchApplier
    {
        public sealed class Result
        {
            public bool Ok;
            public string Applied = "";
            public int HunkCount;
            public int Added;
            public int Removed;
            public string Error;
        }

        private sealed class Hunk
        {
            public int OldStart = 1;   // 1-based
            public int OldCount = 1;
            public int NewStart = 1;
            public int NewCount = 1;
            public List<string> Lines = new List<string>(); // 保留前缀 ' '/'+'/'-'
        }

        public static Result Apply(string originalText, string patchText)
        {
            var list = Split(patchText);
            if (list.Count == 0)
                return new Result { Ok = false, Error = "补丁为空" };

            // 整体应用：原文件 → 每 hunk 校验相应用段 → 生成新内容
            var hunks = ParseHunks(list, out string parseError);
            if (hunks == null)
                return new Result { Ok = false, Error = parseError };

            var lines = SplitKeepEmpty(originalText);
            int outputPos = 0;              // 原文件当前输出到的行号
            var output = new List<string>(lines.Count + 64);
            int added = 0, removed = 0;

            foreach (var hunk in hunks)
            {
                // 校验：输出应剪切到 hunk.OldStart-1（原文件行号从 1 开始；0 表示空文件插入点）
                int targetOldIndex = Math.Max(0, hunk.OldStart - 1);
                if (targetOldIndex < outputPos)
                    return new Result { Ok = false, Error = $"Hunk @{hunk.OldStart} 行号回退（旧行 {targetOldIndex} < 已消费 {outputPos}）" };
                if (targetOldIndex > lines.Count)
                    return new Result { Ok = false, Error = $"Hunk @{hunk.OldStart} 超出文件范围（文件 {lines.Count} 行）" };

                // 未消费的行原样复制
                while (outputPos < targetOldIndex) output.Add(lines[outputPos++]);

                // 逐行匹配 hunk
                int pos = outputPos;
                foreach (var raw in hunk.Lines)
                {
                    if (raw.Length == 0) continue;
                    char c = raw[0];
                    string text = raw.Substring(1);
                    switch (c)
                    {
                        case ' ': // 上下文
                            if (pos >= lines.Count || lines[pos] != text)
                                return new Result { Ok = false, Error = $"Hunk @{hunk.OldStart} 上下文不匹配（第 {pos + 1} 行）" };
                            output.Add(lines[pos]); pos++;
                            break;
                        case '-':
                            if (pos >= lines.Count || lines[pos] != text)
                                return new Result { Ok = false, Error = $"Hunk @{hunk.OldStart} 删除行不匹配（第 {pos + 1} 行）" };
                            pos++; removed++;
                            break;
                        case '+':
                            output.Add(text); added++;
                            break;
                        case '\\': // "\ No newline at end of file" —— 换行语义由文件级判断处理
                            break;
                    }
                }
                outputPos = pos;
            }
            while (outputPos < lines.Count) output.Add(lines[outputPos++]);

            // 新内容：逐行拼接；末尾换行语义跟随原文件
            bool origEndsWithNL = originalText.Length == 0 || originalText.EndsWith("\n");
            string body = string.Join("\n", output);
            string result = origEndsWithNL ? body + "\n" : body;

            return new Result { Ok = true, Applied = result, HunkCount = hunks.Count, Added = added, Removed = removed };
        }

        private static List<Hunk> ParseHunks(List<string> patchLines, out string error)
        {
            error = null;
            var hunks = new List<Hunk>();
            Hunk current = null;
            int i = 0;
            for (; i < patchLines.Count; i++)
            {
                var line = patchLines[i];
                if (line.StartsWith("@@"))
                {
                    if (current != null) hunks.Add(current);
                    current = ParseHunkHeader(line, out var err);
                    if (current == null) { error = err ?? $"无法解析 hunk 头：{line}"; return null; }
                }
                else if (line.StartsWith("+++") || line.StartsWith("---"))
                {
                    // 文件头信息，忽略
                }
                else if (line.StartsWith("diff ") || line.StartsWith("index ") || line.StartsWith("new file") ||
                         line.StartsWith("deleted file") || string.IsNullOrWhiteSpace(line))
                {
                    // diff 元数据，忽略
                }
                else if (current != null)
                {
                    if (line.Length >= 1 && (line[0] == ' ' || line[0] == '+' || line[0] == '-' || line[0] == '\\'))
                    {
                        current.Lines.Add(line);
                    }
                    else
                    {
                        // 非补丁行（文件头之前的部分），跳过到第一个 hunk
                        if (hunks.Count == 0 && current.Lines.Count == 0) continue;
                        error = $"hunk 内出现非法行：{line}";
                        return null;
                    }
                }
                // else: hunk 之前的元数据行，忽略
            }
            if (current != null) hunks.Add(current);
            if (hunks.Count == 0) { error = "补丁中没有可识别的 @@ hunk"; return null; }
            return hunks;
        }

        private static Hunk ParseHunkHeader(string line, out string error)
        {
            error = null;
            // "@@ -oldStart[,oldCount] +newStart[,newCount] @@ ..." → 首尾各两个 @，
            // RemoveEmptyEntries 后仅剩 " -oldStart[,oldCount] +newStart[,newCount] " 一段
            var parts = line.Split(new[] { '@' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 1) { error = $"hunk 格式错误：{line}"; return null; }
            var ranges = parts[0].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (ranges.Length < 2) { error = $"hunk 范围错误：{line}"; return null; }
            if (!TryRange(ranges[0], out int oldStart, out int oldCount) ||
                !TryRange(ranges[1], out int newStart, out int newCount))
            { error = $"hunk 范围解析失败：{line}"; return null; }
            return new Hunk { OldStart = oldStart, OldCount = oldCount, NewStart = newStart, NewCount = newCount };
        }

        private static bool TryRange(string token, out int start, out int count)
        {
            start = 1; count = 1;
            token = token.TrimStart('-', '+');
            var idx = token.IndexOf(',');
            if (idx < 0)
            {
                if (!int.TryParse(token, out start)) return false;
                count = 1;
                // 若该行片段为 0，说明空文件 EOF（start 0 表示插入到 0 行位置，后面 + 行界定）
                return true;
            }
            if (!int.TryParse(token.Substring(0, idx), out start)) return false;
            if (!int.TryParse(token.Substring(idx + 1), out count)) return false;
            return true;
        }

        private static List<string> Split(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            var lines = text.Split('\n');
            foreach (var l in lines)
            {
                if (l.EndsWith("\r")) list.Add(l.Substring(0, l.Length - 1));
                else list.Add(l);
            }
            return list;
        }

        private static List<string> SplitKeepEmpty(string text)
        {
            var lines = Split(text);
            if (lines.Count > 0 && lines[lines.Count - 1] == "") lines.RemoveAt(lines.Count - 1); // 尾随 \n
            return lines;
        }
    }
}
