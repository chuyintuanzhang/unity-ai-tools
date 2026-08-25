using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityAiTools.Tools
{
    /// <summary>观察类：capture_view / read_console</summary>
    public static class CaptureConsoleTools
    {
        public static AiResult CaptureView(JObject p)
        {
            string view = "game";
            if (AiParams.TryString(p, "view", out var v) && !string.IsNullOrEmpty(v)) view = v.ToLowerInvariant();

            int maxW = 1280, maxH = 720;
            if (AiParams.TryInt(p, "maxWidth", out var mw)) maxW = mw;
            if (AiParams.TryInt(p, "maxHeight", out var mh)) maxH = mh;
            maxW = Mathf.Clamp(maxW, 64, ViewCapture.MaxDimension);
            maxH = Mathf.Clamp(maxH, 64, ViewCapture.MaxDimension);

            bool includeBase64 = false;
            if (AiParams.TryBool(p, "includeBase64", out var ib)) includeBase64 = ib;

            var warnings = new List<string>();
            var r = ViewCapture.Capture(view, maxW, maxH);
            if (!r.Ok)
            {
                var details = new JObject { ["view"] = view, ["maxWidth"] = maxW, ["maxHeight"] = maxH };
                if (!string.IsNullOrEmpty(r.Via)) details["via"] = r.Via;
                if (!string.IsNullOrEmpty(r.Debug)) details["debug"] = r.Debug;
                return AiResult.Fail(AiErrorCodes.InternalError, r.Error, details);
            }

            var data = new JObject
            {
                ["view"] = view,
                ["path"] = r.Path,
                ["width"] = r.Width,
                ["height"] = r.Height,
                ["format"] = "png",
                ["via"] = r.Via,
                ["maxWidth"] = maxW,
                ["maxHeight"] = maxH,
            };
            if (!string.IsNullOrEmpty(r.Debug)) data["debug"] = r.Debug;

            if ((r.Via ?? "") != "game-view-screencapture")
                warnings.Add($"截图来源：{r.Via}（非 Game View 直达合成画面；相机渲染可能缺失 Screen Space Overlay UI）");

            if (includeBase64)
            {
                try
                {
                    var bytes = File.ReadAllBytes(r.Path);
                    if (bytes.Length <= 4 * 1024 * 1024)
                        data["base64"] = Convert.ToBase64String(bytes);
                    else
                        warnings.Add("截图超过 4MB，已跳过 base64（请直接使用 path 读取文件）。");
                }
                catch (Exception ex)
                {
                    warnings.Add($"读取截图失败：{ex.Message}");
                }
            }
            else
            {
                warnings.Add("未请求 includeBase64，请通过 path 字段读取图片文件。");
            }

            return AiResult.Ok(data, warnings, verification: new JObject
            {
                ["fileExists"] = File.Exists(r.Path),
                ["width"] = r.Width,
                ["height"] = r.Height,
            });
        }

        public static AiResult ReadConsole(JObject p)
        {
            string severity = "all";
            if (AiParams.TryString(p, "severity", out var sev) && !string.IsNullOrEmpty(sev)) severity = sev.ToLowerInvariant();

            var (page, pageSize) = AiParams.Pagination(p, 50);
            if (severity != "error" && severity != "warning" && severity != "log" && severity != "all")
                return AiParams.Err($"severity 仅支持 error|warning|log|all，收到：{severity}");

            var all = ConsoleReader.ReadAll(severity, ConsoleReader.MaxScan);
            var (total, items, more) = AiParams.Slice(all, page, pageSize, e => new JObject
            {
                ["type"] = ConsoleReader.SeverityName(e.Type),
                ["message"] = e.Message,
                ["stack"] = e.Stack,
                ["file"] = e.File,
                ["line"] = e.Line,
            });

            var (err, warn, log) = ConsoleReader.Counts();
            var data = new JObject
            {
                ["severity"] = severity,
                ["total"] = total,
                ["page"] = page,
                ["pageSize"] = pageSize,
                ["hasMore"] = more,
                ["items"] = items,
                ["counts"] = new JObject { ["errors"] = err, ["warnings"] = warn, ["logs"] = log },
            };
            return AiResult.Ok(data, verification: new JObject { ["returned"] = items.Count });
        }
    }
}
