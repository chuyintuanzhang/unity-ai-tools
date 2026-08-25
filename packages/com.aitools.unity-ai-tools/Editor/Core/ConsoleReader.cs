using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityAiTools
{
    /// <summary>
    /// 控制台读取：Unity 2021.3 的控制台 API 位于 UnityEditor.LogEntries / UnityEditor.LogEntry，
    /// 通过反射访问（跨版本稳定，CoplayDev 同款方案已验证）。仅编辑器主线程调用。
    /// LogEntry.message 为 正文+堆栈 拼接文本，堆栈部分按行模式切分。
    /// </summary>
    public static class ConsoleReader
    {
        public const int MaxScan = 10000;

        private static readonly bool InitOk;
        private static readonly MethodInfo StartGettingEntries;
        private static readonly MethodInfo EndGettingEntries;
        private static readonly MethodInfo GetCount;
        private static readonly MethodInfo GetEntryInternal;
        private static readonly FieldInfo FMode;
        private static readonly FieldInfo FMessage;
        private static readonly FieldInfo FFile;
        private static readonly FieldInfo FLine;
        private static readonly Type LogEntryType;

        static ConsoleReader()
        {
            try
            {
                var logEntriesType = typeof(EditorApplication).Assembly.GetType("UnityEditor.LogEntries");
                LogEntryType = typeof(EditorApplication).Assembly.GetType("UnityEditor.LogEntry");
                if (logEntriesType == null || LogEntryType == null) return;

                const BindingFlags sf = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                const BindingFlags if_ = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                StartGettingEntries = logEntriesType.GetMethod("StartGettingEntries", sf);
                EndGettingEntries = logEntriesType.GetMethod("EndGettingEntries", sf);
                GetCount = logEntriesType.GetMethod("GetCount", sf);
                GetEntryInternal = logEntriesType.GetMethod("GetEntryInternal", sf);
                FMode = LogEntryType.GetField("mode", if_);
                FMessage = LogEntryType.GetField("message", if_);
                FFile = LogEntryType.GetField("file", if_);
                FLine = LogEntryType.GetField("line", if_);
                InitOk = StartGettingEntries != null && EndGettingEntries != null && GetEntryInternal != null
                         && FMode != null && FMessage != null && FLine != null;
            }
            catch
            {
                InitOk = false;
            }
        }

        // LogEntry.mode 位定义（参考 Unity 控制台窗口内部实现）
        private const int ModeBitError = 1 << 0;
        private const int ModeBitAssert = 1 << 1;
        private const int ModeBitWarning = 1 << 2;
        private const int ModeBitLog = 1 << 3;
        private const int ModeBitException = 1 << 4;
        private const int ModeBitScriptingError = 1 << 9;
        private const int ModeBitScriptingWarning = 1 << 10;
        private const int ModeBitScriptingLog = 1 << 11;
        private const int ModeBitScriptingException = 1 << 18;
        private const int ModeBitScriptingAssertion = 1 << 22;

        public sealed class Entry
        {
            public LogType Type;
            public string Message;
            public string Stack;
            public string File;
            public int Line;
        }

        public static bool IsAvailable => InitOk;

        public static List<Entry> ReadAll(string severity, int maxEntries)
        {
            if (!InitOk) return new List<Entry>();
            var list = new List<Entry>();
            int total = GetCount == null ? 0 : (int)GetCount.Invoke(null, null);
            int scan = Math.Min(total, maxEntries);
            object entry = null;
            try
            {
                StartGettingEntries?.Invoke(null, null);
                entry = Activator.CreateInstance(LogEntryType);
                for (int i = total - scan; i < total; i++)
                {
                    if (GetEntryInternal.Invoke(null, new[] { (object)i, entry }) is bool ok && !ok) continue;
                    int mode = (int)FMode.GetValue(entry);
                    string full = (string)FMessage.GetValue(entry) ?? "";
                    if (full.Length == 0) continue;

                    // 严重级别：先按消息内容推断（Debug.LogWarning/LogError、CS 诊断等
                    // 稳定可靠），mode 位图在不同 Unity/日志类型组合下不可靠
                    var type = InferTypeFromMessage(full) ?? GetLogTypeFromMode(mode);
                    if (!Match(severity, type)) continue;

                    var (body, stack) = SplitMessageAndStackTrace(full);
                    list.Add(new Entry
                    {
                        Type = type,
                        Message = Truncate(body, 4000),
                        Stack = Truncate(stack, 8000),
                        File = (string)FFile.GetValue(entry) ?? "",
                        Line = (int)FLine.GetValue(entry),
                    });
                }
            }
            catch { }
            finally
            {
                try { EndGettingEntries?.Invoke(null, null); } catch { }
            }
            list.Reverse(); // 新→旧，与 Unity 控制台一致
            return list;
        }

        public static (int errors, int warnings, int logs) Counts()
        {
            if (!InitOk) return (0, 0, 0);
            int e = 0, w = 0, l = 0;
            int total = GetCount == null ? 0 : (int)GetCount.Invoke(null, null);
            int scan = Math.Min(total, MaxScan);
            try
            {
                StartGettingEntries?.Invoke(null, null);
                var entry = Activator.CreateInstance(LogEntryType);
                for (int i = total - scan; i < total; i++)
                {
                    if (GetEntryInternal.Invoke(null, new[] { (object)i, entry }) is bool ok && !ok) continue;
                    string full = (string)FMessage.GetValue(entry) ?? "";
                    var type = InferTypeFromMessage(full) ?? GetLogTypeFromMode((int)FMode.GetValue(entry));
                    switch (type)
                    {
                        case LogType.Error:
                        case LogType.Assert:
                        case LogType.Exception: e++; break;
                        case LogType.Warning: w++; break;
                        default: l++; break;
                    }
                }
            }
            catch { }
            finally { try { EndGettingEntries?.Invoke(null, null); } catch { } }
            return (e, w, l);
        }

        /// <summary>
        /// 严重级别推断：按消息内容（比 mode 位图可靠）。
        /// 返回 null 表示无法推断，由调用方回退 mode 位判定。
        /// </summary>
        private static LogType? InferTypeFromMessage(string full)
        {
            if (string.IsNullOrEmpty(full)) return null;

            // 1) Debug.* 调用名（附带堆栈引用）：最可靠
            if (full.IndexOf("LogError", StringComparison.OrdinalIgnoreCase) >= 0)
                return LogType.Error;
            if (full.IndexOf("LogWarning", StringComparison.OrdinalIgnoreCase) >= 0)
                return LogType.Warning;
            if (full.IndexOf("Debug:Log (", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("UnityEngine.Debug:Log (", StringComparison.OrdinalIgnoreCase) >= 0)
                return LogType.Log;

            // 2) 编译器诊断（C#）："error CSxxxx" / "warning CSxxxx"，以及 Unity 内部警告前缀
            if (full.IndexOf(": error CS", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf(" error CS", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("error CS", StringComparison.OrdinalIgnoreCase) == 0)
                return LogType.Error;
            if (full.IndexOf(": warning CS", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf(" warning CS", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("warning:", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Warning:", StringComparison.OrdinalIgnoreCase) == 0)
                return LogType.Warning;

            // 3) 异常/断言（避免把编译器诊断误判）
            if (full.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0)
                return LogType.Exception;
            if (full.IndexOf("Assertion", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Assert::", StringComparison.OrdinalIgnoreCase) >= 0)
                return LogType.Assert;

            // 4) 完整堆栈特征（"at " 开头而正文无标识）→ 无法区分，回退 mode
            return null;
        }

        private static LogType GetLogTypeFromMode(int mode)
        {
            if ((mode & (ModeBitException | ModeBitScriptingException)) != 0) return LogType.Exception;
            if ((mode & (ModeBitError | ModeBitScriptingError)) != 0) return LogType.Error;
            if ((mode & (ModeBitAssert | ModeBitScriptingAssertion)) != 0) return LogType.Assert;
            if ((mode & (ModeBitWarning | ModeBitScriptingWarning)) != 0) return LogType.Warning;
            return LogType.Log;
        }

        public static string SeverityName(LogType t)
        {
            switch (t)
            {
                case LogType.Error: return "error";
                case LogType.Assert: return "assert";
                case LogType.Warning: return "warning";
                case LogType.Log: return "log";
                case LogType.Exception: return "exception";
                default: return "log";
            }
        }

        private static bool Match(string severity, LogType t)
        {
            switch ((severity ?? "all").ToLowerInvariant())
            {
                case "error":
                    return t == LogType.Error || t == LogType.Assert || t == LogType.Exception;
                case "warning": return t == LogType.Warning;
                case "log": return t == LogType.Log;
                case "all": return true;
                default: return t == LogType.Error || t == LogType.Assert || t == LogType.Exception;
            }
        }

        /// <summary>拆分 Unity 拼接的 正文+堆栈（正文在前，堆栈从 "at "/"UnityEngine." 等行开始）。</summary>
        private static (string body, string stack) SplitMessageAndStackTrace(string full)
        {
            string normalized = full.Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = normalized.Split('\n');
            if (lines.Length <= 1) return (full, null);
            int stackStart = -1;
            for (int i = 1; i < lines.Length; i++)
            {
                string t = lines[i].TrimStart();
                if (t.StartsWith("at ") || t.StartsWith("UnityEngine.") || t.StartsWith("UnityEditor.")
                    || t.Contains("(at ") || (t.Length > 0 && char.IsUpper(t[0]) && t.Contains('.')))
                {
                    stackStart = i;
                    break;
                }
            }
            if (stackStart <= 0) return (full, null);
            return (string.Join("\n", lines.Take(stackStart)), string.Join("\n", lines.Skip(stackStart)));
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max) + "…[truncated]";
        }
    }
}
