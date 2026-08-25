using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityAiTools
{
    /// <summary>
    /// Unity 侧本地桥服务：127.0.0.1:8765 (可用环境变量 UNITY_AI_TOOLS_PORT 覆盖)。
    /// 协议：换行分隔 JSON。请求 {"id":"..","tool":"..","params":{..}}，
    /// 响应 {"id":"..","result":{envelope}} 或 {"id":"..","error":{"code","message"}}。
    /// 所有工具在主线程执行。监听循环回退到 background thread 的套接字上（仅监听/接收），
    /// 执行与响应写入均发生在主线程。
    /// </summary>
    [InitializeOnLoad]
    public static class BridgeServer
    {
        public const int DefaultPort = 8765;
        private const string StatusDirEnv = "UNITY_AI_TOOLS_STATUS_DIR";

        private static TcpListener listener;
        private static bool running;
        private static readonly object Lock = new object();
        private static readonly List<ClientState> Clients = new List<ClientState>();
        private static CancellationTokenSource cts;
        private static DateTime startedAt = DateTime.UtcNow;
        private static double nextHeartbeatAt;
        private static int heartbeatSeq;

        private sealed class ClientState
        {
            public TcpClient Tcp;
            public NetworkStream Stream;
            public StreamWriter Writer;   // 主线程使用；内部已同步
            public bool Connected = true;
        }

        static BridgeServer()
        {
            if (Application.isBatchMode && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("UNITY_AI_TOOLS_ALLOW_BATCH")))
            {
                return; // 批模式（构建/测试）下不启动
            }
            EditorApplication.delayCall += () => Start();
            EditorApplication.quitting += Stop;
            EditorApplication.playModeStateChanged += _ =>
            {
                // Play 模式进入/退出会触发 domain reload，静态字段重置后本类将再次初始化并重启。
                if (!running) EditorApplication.delayCall += () => Start();
            };
        }

        public static bool IsRunning => running;
        public static int Port { get; private set; } = DefaultPort;

        public static void Start()
        {
            lock (Lock)
            {
                if (running) return;
                try { Stop(); } catch { }
                running = true; // Set early so restart hooks don't loop
            }

            int port = DefaultPort;
            var env = Environment.GetEnvironmentVariable("UNITY_AI_TOOLS_PORT");
            if (int.TryParse(env, out var ep) && ep > 0 && ep < 65536) port = ep;

            try
            {
                var l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                listener = l;
                Port = port;
                cts = new CancellationTokenSource();
                startedAt = DateTime.UtcNow;
                heartbeatSeq++;
                WriteStatus("ready");
                _ = AcceptLoopAsync(cts.Token);
                nextHeartbeatAt = EditorApplication.timeSinceStartup + 1.0;
                EditorApplication.update += Heartbeat;
                UnityEditor.Compilation.CompilationPipeline.compilationStarted += OnCompileStarted;
                UnityEditor.Compilation.CompilationPipeline.compilationFinished += OnCompileFinished;
                UnityEngine.Debug.Log($"[AiTools] 本地桥已启动 127.0.0.1:{port} (Unity {Application.unityVersion})");
            }
            catch (Exception ex)
            {
                running = false;
                UnityEngine.Debug.LogError($"[AiTools] 桥启动失败 port={port}: {ex.Message}");
                WriteStatus("start_failed");
            }
        }

        private static bool Compiling; // 供状态文件写入

        private static void OnCompileStarted(object obj) { Compiling = true; }
        private static void OnCompileFinished(object obj) { Compiling = false; }

        private static void Heartbeat()
        {
            if (!running) { EditorApplication.update -= Heartbeat; return; }
            if (EditorApplication.timeSinceStartup >= nextHeartbeatAt)
            {
                nextHeartbeatAt = EditorApplication.timeSinceStartup + 1.0;
                WriteStatus("ready");
            }
        }

        private static void WriteStatus(string reason)
        {
            try
            {
                string dir = Environment.GetEnvironmentVariable(StatusDirEnv);
                if (string.IsNullOrWhiteSpace(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".unity-ai-tools");
                Directory.CreateDirectory(dir);
                var payload = new
                {
                    pid = System.Diagnostics.Process.GetCurrentProcess().Id,
                    port = Port,
                    reason,
                    seq = ++heartbeatSeq,
                    project_path = Application.dataPath,
                    project_name = Path.GetFileName(Path.GetDirectoryName(Application.dataPath)),
                    unity_version = Application.unityVersion,
                    play_mode = EditorApplication.isPlaying,
                    compiling = Compiling || EditorApplication.isCompiling,
                    clients = Clients.Count,
                    last_heartbeat = DateTime.UtcNow.ToString("O"),
                };
                File.WriteAllText(Path.Combine(dir, "unity-ai-tools-status.json"),
                    JsonConvert.SerializeObject(payload), new UTF8Encoding(false));
            }
            catch { }
        }

        private static async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var tcp = await listener.AcceptTcpClientAsync();
                    tcp.NoDelay = true;
                    var cs = new ClientState { Tcp = tcp, Stream = tcp.GetStream() };
                    cs.Writer = new StreamWriter(cs.Stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                    lock (Lock) Clients.Add(cs);
                    try { WriteLine(cs, "{\"welcome\":\"unity-ai-tools\",\"protocol\":1}"); } catch { }
                    _ = ReadLoopAsync(cs, token);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                        UnityEngine.Debug.LogWarning($"[AiTools] accept 异常：{ex.Message}");
                }
            }
        }

        private static async Task ReadLoopAsync(ClientState cs, CancellationToken token)
        {
            var reader = new StreamReader(cs.Stream, new UTF8Encoding(false), false, 4096, true);
            try
            {
                while (!token.IsCancellationRequested)
                {
                    string line = await reader.ReadLineAsync();
                    if (line == null) break; // 对端关闭
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    var lineCopy = line;
                    if (lineCopy == "ping")
                    {
                        MainThread.Enqueue(() => { try { WriteLine(cs, "{\"pong\":true}"); } catch { } });
                        continue;
                    }
                    try
                    {
                        var req = JObject.Parse(lineCopy);
                        string id = (string)req["id"];
                        string tool = (string)req["tool"];
                        var prms = req["params"] as JObject ?? new JObject();
                        MainThread.Enqueue(() => Dispatch(cs, id, tool, prms));
                    }
                    catch (Exception ex)
                    {
                        try { WriteLine(cs, ResponseJson(null, null, "bridge_parse_error", ex.Message)); }
                        catch { }
                    }
                }
            }
            catch { }
            finally { CloseClient(cs); }
        }

        private static void Dispatch(ClientState cs, string id, string tool, JObject prms)
        {
            if (cs == null || !cs.Connected) return;
            try
            {
                if (string.IsNullOrEmpty(tool))
                {
                    WriteLine(cs, ResponseJson(id, null, "invalid_argument", "缺少 tool 字段"));
                    return;
                }

                AiResult result;
                if (tool == "__discover")
                {
                    var data = new JObject { ["protocol"] = 1, ["tools"] = AiToolRegistry.DescribeAll() };
                    result = AiResult.Ok(data);
                }
                else if (tool == "__ping")
                {
                    result = AiResult.Ok(new JObject { ["message"] = "pong" });
                }
                else if (tool == "__run_self_tests")
                {
                    result = Tools.SelfTests.Run(prms);
                }
                else if (tool == "__test_scene")
                {
                    result = Tools.TestSceneTools.Open(prms);
                }
                else if (tool == "__close_test_scene")
                {
                    result = Tools.TestSceneTools.Close(prms);
                }
                else
                {
                    result = AiToolRegistry.Execute(tool, prms);
                }

                var resp = new JObject { ["id"] = id, ["result"] = result.ToEnvelope() };
                WriteLine(cs, resp.ToString(Formatting.None));
            }
            catch (Exception ex)
            {
                WriteLine(cs, ResponseJson(id, null, "internal_error", ex.Message));
            }
        }

        private static string ResponseJson(string id, JObject resultEnvelope, string errCode, string errMsg)
        {
            var o = new JObject { ["id"] = id };
            if (resultEnvelope != null) o["result"] = resultEnvelope;
            else o["error"] = new JObject { ["code"] = errCode, ["message"] = errMsg };
            return o.ToString(Formatting.None);
        }

        private static void WriteLine(ClientState cs, string json)
        {
            if (cs == null || cs.Writer == null) return;
            cs.Writer.WriteLine(json);
        }

        private static void CloseClient(ClientState cs)
        {
            lock (Lock) Clients.Remove(cs);
            try { cs.Connected = false; } catch { }
            try { cs.Writer?.Dispose(); } catch { }
            try { cs.Stream?.Dispose(); } catch { }
            try { cs.Tcp?.Close(); } catch { }
        }

        public static void Stop()
        {
            try { EditorApplication.update -= Heartbeat; } catch { }
            try { UnityEditor.Compilation.CompilationPipeline.compilationStarted -= OnCompileStarted; } catch { }
            try { UnityEditor.Compilation.CompilationPipeline.compilationFinished -= OnCompileFinished; } catch { }
            lock (Lock)
            {
                running = false;
                try { cts?.Cancel(); } catch { }
                try { listener?.Stop(); } catch { }
                listener = null;
                foreach (var c in Clients.ToArray()) CloseClient(c);
                Clients.Clear();
            }
        }
    }
}
