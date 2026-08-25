using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;

namespace UnityAiTools
{
    /// <summary>
    /// 编译状态跟踪：监听编译管线，结果持久化到 Temp/AiToolsCompileState.json（跨 domain reload）。
    /// </summary>
    public static class CompilationTracker
    {
        private static string StateFile => Path.Combine(ProjectGuard.ProjectRoot, "Temp", "AiToolsCompileState.json");

        private static bool subscribed;
        private static readonly object Lock = new object();

        public sealed class State
        {
            public bool Compiling;
            public bool HasResult;
            public bool Succeeded;
            public string StartedAt;
            public string FinishedAt;
            public int ErrorCount;
            public int WarningCount;
            public string[] FailedAssemblies = new string[0];
        }

        private static State last = new State();

        public static void EnsureSubscribed()
        {
            if (subscribed) return;
            subscribed = true;
            CompilationPipeline.compilationStarted += _ =>
            {
                lock (Lock)
                {
                    last = new State { Compiling = true, StartedAt = DateTime.Now.ToString("O") };
                    Save();
                }
            };
            CompilationPipeline.compilationFinished += obj =>
            {
                lock (Lock)
                {
                    last.Compiling = false;
                    last.HasResult = true;
                    var (e, w, _) = ConsoleReader.Counts();
                    last.ErrorCount = e;
                    last.WarningCount = w;
                    // 2021.3 的 compilationFinished 实参（ScriptCompilationResult）无成功标志：
                    // 以“无失败程序集 + 控制台无错误”判定成功
                    last.Succeeded = (last.FailedAssemblies == null || last.FailedAssemblies.Length == 0) && e == 0;
                    last.FinishedAt = DateTime.Now.ToString("O");
                    Save();
                }
            };
            CompilationPipeline.assemblyCompilationFinished += (assemblyName, messages) =>
            {
                lock (Lock)
                {
                    if (messages != null && messages.Any(m => m.type == CompilerMessageType.Error))
                    {
                        var list = new List<string>(last.FailedAssemblies ?? new string[0]);
                        if (!list.Contains(assemblyName)) list.Add(assemblyName);
                        last.FailedAssemblies = list.ToArray();
                    }
                }
            };
            Load();
        }

        public static State Get()
        {
            EnsureSubscribed();
            lock (Lock)
            {
                return new State
                {
                    Compiling = EditorApplication.isCompiling,
                    HasResult = last.HasResult,
                    Succeeded = last.Succeeded,
                    StartedAt = last.StartedAt,
                    FinishedAt = last.FinishedAt,
                    ErrorCount = last.ErrorCount,
                    WarningCount = last.WarningCount,
                    FailedAssemblies = (string[])last.FailedAssemblies.Clone(),
                };
            }
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StateFile));
                var o = new JObject
                {
                    ["hasResult"] = last.HasResult,
                    ["succeeded"] = last.Succeeded,
                    ["startedAt"] = last.StartedAt,
                    ["finishedAt"] = last.FinishedAt,
                    ["errorCount"] = last.ErrorCount,
                    ["warningCount"] = last.WarningCount,
                    ["failedAssemblies"] = new JArray(last.FailedAssemblies),
                };
                File.WriteAllText(StateFile, o.ToString(Newtonsoft.Json.Formatting.None), new UTF8Encoding(false));
            }
            catch { }
        }

        private static void Load()
        {
            try
            {
                if (!File.Exists(StateFile)) return;
                var o = JObject.Parse(File.ReadAllText(StateFile, Encoding.UTF8));
                last = new State
                {
                    HasResult = (bool?)o["hasResult"] ?? false,
                    Succeeded = (bool?)o["succeeded"] ?? false,
                    StartedAt = (string)o["startedAt"],
                    FinishedAt = (string)o["finishedAt"],
                    ErrorCount = (int?)o["errorCount"] ?? 0,
                    WarningCount = (int?)o["warningCount"] ?? 0,
                    FailedAssemblies = (o["failedAssemblies"] as JArray)?.Select(t => (string)t).ToArray() ?? new string[0],
                };
            }
            catch { }
        }
    }
}
