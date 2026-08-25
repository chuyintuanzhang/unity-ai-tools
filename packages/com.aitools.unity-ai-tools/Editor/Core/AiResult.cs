using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace UnityAiTools
{
    /// <summary>
    /// 统一错误码。所有工具错误要么带标准码，要么被桥层包装为最接近的码。
    /// </summary>
    public static class AiErrorCodes
    {
        public const string InvalidArgument = "invalid_argument";
        public const string NotFound = "not_found";
        public const string AmbiguousTarget = "ambiguous_target";
        public const string EditorBusy = "editor_busy";
        public const string CompileFailed = "compile_failed";
        public const string PlaymodeRestricted = "playmode_restricted";
        public const string Timeout = "timeout";
        public const string InternalError = "internal_error";
        public const string Forbidden = "forbidden"; // 保留：受限范围（本项目未暴露危险操作，供未来扩展）
    }

    public sealed class AiToolError
    {
        public string Code { get; }
        public string Message { get; }
        public JObject Details { get; }

        public AiToolError(string code, string message, JObject details = null)
        {
            Code = code ?? AiErrorCodes.InternalError;
            Message = message ?? "";
            Details = details;
        }

        public JObject ToJson()
        {
            var o = new JObject { ["code"] = Code, ["message"] = Message };
            if (Details != null) o["details"] = Details;
            return o;
        }
    }

    /// <summary>
    /// 工具统一返回结构：
    /// { success, data, error, warnings, verification }
    /// </summary>
    public sealed class AiResult
    {
        public bool Success;
        public JObject Data;
        public AiToolError Error;
        public List<string> Warnings = new List<string>();
        public JObject Verification;

        public static AiResult Ok(object data)
        {
            return new AiResult { Success = true, Data = data as JObject ?? JObject.FromObject(data) };
        }

        public static AiResult Ok(JObject data, List<string> warnings = null, JObject verification = null)
        {
            var r = new AiResult { Success = true, Data = data ?? new JObject() };
            if (warnings != null) r.Warnings.AddRange(warnings);
            r.Verification = verification ?? new JObject();
            return r;
        }

        public AiResult WithWarning(string w)
        {
            Warnings.Add(w);
            return this;
        }

        public static AiResult Fail(string code, string message, JObject details = null)
        {
            return new AiResult { Success = false, Error = new AiToolError(code, message, details) };
        }

        public JObject ToEnvelope()
        {
            var o = new JObject { ["success"] = Success };
            o["data"] = Data ?? new JObject();
            o["error"] = Error != null ? (JToken)Error.ToJson() : JValue.CreateNull();
            o["warnings"] = Warnings == null ? new JArray() : new JArray(Warnings.ToArray());
            o["verification"] = Verification ?? new JObject();
            return o;
        }
    }

    /// <summary>
    /// 工具定义：名称、描述、能力标志与处理器。
    /// </summary>
    public sealed class AiToolDef
    {
        public string Name;
        public string Description;
        /// <summary>是否写操作（写操作要求 playmode/编译前置检查 + Undo + dirty 标记）。</summary>
        public bool IsMutation;
        /// <summary>是否脚本类工具（编译请求、补丁应用等）。</summary>
        public bool IsScript;
        public Func<JObject, AiResult> Handler;
    }

    /// <summary>
    /// 工具注册表与执行入口（只含注册 + 分发，不直接触碰 Unity API）。
    /// </summary>
    public static class AiToolRegistry
    {
        private static readonly Dictionary<string, AiToolDef> Tools = new Dictionary<string, AiToolDef>();
        public static readonly List<AiToolDef> AllTools = new List<AiToolDef>();

        public static void Register(AiToolDef def)
        {
            if (def == null || string.IsNullOrEmpty(def.Name) || def.Handler == null)
            {
                UnityEngine.Debug.LogError("[AiTools] 注册工具失败：名称或处理器为空");
                return;
            }
            if (Tools.ContainsKey(def.Name))
            {
                UnityEngine.Debug.LogWarning($"[AiTools] 工具名重复，覆盖：{def.Name}");
                Tools.Remove(def.Name);
                AllTools.RemoveAll(t => t.Name == def.Name);
            }
            Tools[def.Name] = def;
            AllTools.Add(def);
        }

        public static AiToolDef Get(string name) => Tools.TryGetValue(name, out var d) ? d : null;

        public static List<AiToolDef> GetAll() => new List<AiToolDef>(AllTools);

        /// <summary>执行工具，任何异常都转为结构化错误（不抛出）。</summary>
        public static AiResult Execute(string tool, JObject parameters)
        {
            var def = Get(tool);
            if (def == null)
            {
                return AiResult.Fail(AiErrorCodes.NotFound,
                    $"未知工具：{tool}",
                    new JObject { ["available"] = string.Join(",", AllTools.ConvertAll(t => t.Name)) });
            }

            try
            {
                if (parameters == null) parameters = new JObject();
                return def.Handler(parameters);
            }
            catch (Exception ex)
            {
                return AiResult.Fail(AiErrorCodes.InternalError,
                    $"工具执行异常：{ex.Message}",
                    new JObject { ["tool"] = tool, ["exception"] = ex.GetType().Name, ["stack"] = ex.StackTrace });
            }
        }

        /// <summary>供桥层使用：列出全部工具（名称+描述）。</summary>
        public static JArray DescribeAll()
        {
            var arr = new JArray();
            foreach (var t in AllTools)
            {
                arr.Add(new JObject { ["name"] = t.Name, ["description"] = t.Description });
            }
            return arr;
        }
    }
}
