using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityAiTools
{
    /// <summary>
    /// 视图截图：
    /// - Game View：优先抓取编辑器窗口的最终合成画面（HostView.GrabPixels，
    ///   包含 Screen Space Overlay uGUI 视口输出）；次选 ScreenCapture；最末相机 RT 渲染。
    /// - Scene View：优先 SceneView 窗口 GrabPixels。
    /// 输出写到项目 Temp/AiToolsCaptures/，绝不写入 Assets。
    /// </summary>
    public static class ViewCapture
    {
        public const int MaxDimension = 2048;

        public sealed class CaptureResult
        {
            public bool Ok;
            public string Path;
            public int Width;
            public int Height;
            public string Via;
            public string Error;
            public string Debug; // 失败链诊断（仅调试用）
        }

        public static CaptureResult Capture(string view, int maxWidth, int maxHeight)
        {
            maxWidth = Mathf.Clamp(maxWidth, 64, MaxDimension);
            maxHeight = Mathf.Clamp(maxHeight, 64, MaxDimension);

            switch ((view ?? "game").ToLowerInvariant())
            {
                case "game": return CaptureGame(maxWidth, maxHeight);
                case "scene": return CaptureScene(maxWidth, maxHeight);
                default:
                    var fallback = new CaptureResult
                    {
                        Ok = false,
                        Error = "不支持的视图 " + (view ?? "") + "（可选 game|scene）",
                    };
                    if (!string.IsNullOrEmpty(view)) fallback.Debug = "view=" + view;
                    return fallback;
            }
        }

        private static CaptureResult CaptureGame(int maxW, int maxH)
        {
            var chain = new StringBuilder();
            // 优先①：Game View 编辑器窗口的最终合成画面（与 Scene View 同机制，
            // 包含 Screen Space Overlay uGUI 的视口输出）
            var viaWindow = CaptureEditorWindow("UnityEditor.GameView", maxW, maxH, false, chain);
            if (viaWindow != null && viaWindow.Ok)
                return viaWindow;

            // 优先②：ScreenCapture —— 仅 Play 模式可用；Edit 模式调用会在控制台
            // 打印 "cannot be called outside of playmode" 错误日志（即使被 catch）
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                try
                {
                    var tex = ScreenCapture.CaptureScreenshotAsTexture();
                    if (tex != null && tex.width > 1)
                        return SaveTexture(tex, "game", maxW, maxH, "game-view-screencapture");
                    chain.Append("|screencapture:null-tex");
                }
                catch (Exception ex)
                {
                    chain.Append("|screencapture:").Append(ex.GetType().Name);
                }
            }
            else
            {
                chain.Append("|screencapture:skipped-editmode");
            }

            // 优先③：场景相机 RenderTexture 渲染（会注明 via=camera-rt，缺失 Overlay UI）
            var fb = CaptureGameCameraFallback(maxW, maxH);
            if (fb != null) fb.Debug = chain.ToString();
            return fb;
        }

        /// <summary>
        /// 抓取指定类型编辑器窗口的视口最终合成画面（反射 GrabPixels 内部 API）。
        /// 失败时把原因追加到 chain 并返回 null。
        /// </summary>
        private static CaptureResult CaptureEditorWindow(string typeName, int maxW, int maxH, bool isScene, StringBuilder chain)
        {
            CaptureResult Fail(string why)
            {
                chain?.Append("|").Append(typeName).Append(":").Append(why);
                return null;
            }

            try
            {
                var winType = Type.GetType(typeName + ", UnityEditor");
                if (winType == null) return Fail("type-not-found");
                var instances = UnityEngine.Resources.FindObjectsOfTypeAll(winType);
                if (instances == null || instances.Length == 0) return Fail("no-instance");

                var parentProp = typeof(EditorWindow).GetProperty("m_Parent",
                    BindingFlags.NonPublic | BindingFlags.Instance);

                // 遍历所有实例：选择已挂载（m_Parent 非空）且宽度>0 的窗口 ——
                // FindObjectsOfTypeAll 会包含未挂载/遗留实例
                EditorWindow win = null;
                object hostView = null;
                int instanceCount = 0, mountedCount = 0, sizedCount = 0;
                foreach (var inst in instances)
                {
                    instanceCount++;
                    if (!(inst is EditorWindow ew)) continue;
                    var hv = parentProp?.GetValue(ew);
                    if (hv == null) continue;
                    mountedCount++;
                    if (ew.position.width <= 0 || ew.position.height <= 0) continue;
                    sizedCount++;
                    if (win == null) { win = ew; hostView = hv; }
                }
                if (win == null || hostView == null)
                    return Fail("no-mounted-instance:(" + instanceCount + "/" + mountedCount + "/" + sizedCount + ")");

                var grab = hostView.GetType().GetMethod("GrabPixels",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (grab == null)
                {
                    grab = hostView.GetType().GetMethods(BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "GrabPixels" && m.GetParameters().Length == 2);
                }
                if (grab == null) return Fail("no-grabpixels");

                float ppu = EditorGUIUtility.pixelsPerPoint;
                int w = Mathf.Max(64, Mathf.Min((int)(win.position.width * ppu), maxW));
                int h = Mathf.Max(64, Mathf.Min((int)(win.position.height * ppu), maxH));
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                try
                {
                    try
                    {
                        grab.Invoke(hostView, new object[] { rt, new Rect(0, 0, w, h) });
                    }
                    catch
                    {
                        try
                        {
                            grab.Invoke(hostView, new object[] { rt, new Rect(0, 0, win.position.width, win.position.height) });
                        }
                        catch
                        {
                            rt.Release();
                            return Fail("grab-threw");
                        }
                    }
                    var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;
                    var result = SaveTexture(tex, isScene ? "scene" : "game", maxW, maxH, "editor-window-grab");
                    rt.Release();
                    if (result.Ok) result.Debug = chain?.ToString();
                    return result;
                }
                catch (Exception)
                {
                    rt.Release();
                    return Fail("pixels");
                }
            }
            catch (Exception)
            {
                return Fail("reflect");
            }
        }

        private static CaptureResult CaptureGameCameraFallback(int maxW, int maxH)
        {
            var cam = FindRenderCamera();
            if (cam == null)
                return new CaptureResult { Ok = false, Error = "Game View 截图失败且场景中无可用相机（可能没有创建 Game View 窗口）" };

            try
            {
                int w = Mathf.Max(64, Mathf.Min(cam.pixelWidth, maxW));
                int h = Mathf.Max(64, Mathf.Min(cam.pixelHeight, maxH));
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                var prev = cam.targetTexture;
                cam.targetTexture = rt;
                cam.Render();
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                cam.targetTexture = prev;
                var result = SaveTexture(tex, "game", maxW, maxH, "camera-rt");
                rt.Release();
                return result;
            }
            catch (Exception ex)
            {
                return new CaptureResult { Ok = false, Error = "Game View 相机渲染失败：" + ex.Message + "。请尝试 view=scene" };
            }
        }

        private static Camera FindRenderCamera()
        {
            if (Camera.main != null && Camera.main.gameObject.activeInHierarchy) return Camera.main;
            foreach (var s in Scenes.AllLoaded())
                foreach (var root in s.GetRootGameObjects())
                {
                    var c = root.GetComponentInChildren<Camera>(true);
                    if (c != null && c.gameObject.activeInHierarchy) return c;
                }
            return null;
        }

        private static CaptureResult CaptureScene(int maxW, int maxH)
        {
            var chain = new StringBuilder();
            // 优先：从全部场景视图实例中取第一个可用窗口（不依赖 lastActiveSceneView）
            var viaWindow = CaptureEditorWindow("UnityEditor.SceneView", maxW, maxH, true, chain);
            if (viaWindow != null && viaWindow.Ok)
                return viaWindow;

            // 兜底：原 lastActiveSceneView 路径
            var sceneView = SceneView.lastActiveSceneView ?? SceneView.sceneViews.OfType<SceneView>().FirstOrDefault();
            if (sceneView == null)
                return new CaptureResult { Ok = false, Error = "当前没有可用的 Scene View", Debug = chain.ToString() };

            try
            {
                var parentProp = typeof(EditorWindow).GetProperty("m_Parent",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                var hostView = parentProp?.GetValue(sceneView);
                if (hostView == null)
                    return new CaptureResult { Ok = false, Error = "无法获取 Scene View 的 HostView", Debug = chain.ToString() };

                var grab = hostView.GetType().GetMethod("GrabPixels",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (grab == null)
                {
                    grab = hostView.GetType().GetMethods(BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "GrabPixels" && m.GetParameters().Length == 2);
                }
                if (grab == null)
                    return new CaptureResult { Ok = false, Error = "Scene View 不支持 GrabPixels", Debug = chain.ToString() };

                var winRect = new Vector2(sceneView.position.width, sceneView.position.height);
                int w = Mathf.Max(64, Mathf.Min((int)(winRect.x * EditorGUIUtility.pixelsPerPoint), maxW));
                int h = Mathf.Max(64, Mathf.Min((int)(winRect.y * EditorGUIUtility.pixelsPerPoint), maxH));
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                try
                {
                    grab.Invoke(hostView, new object[] { rt, new Rect(0, 0, w, h) });
                }
                catch (TargetInvocationException)
                {
                    grab.Invoke(hostView, new object[] { rt, new Rect(0, 0, winRect.x, winRect.y) });
                }

                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                var result = SaveTexture(tex, "scene", maxW, maxH, "scene-view-grab");
                rt.Release();
                return result;
            }
            catch (Exception ex)
            {
                return new CaptureResult { Ok = false, Error = "Scene View 截图失败：" + ex.Message, Debug = chain.ToString() };
            }
        }

        private static CaptureResult SaveTexture(Texture2D tex, string view, int maxW, int maxH, string via)
        {
            if (tex == null) return new CaptureResult { Ok = false, Error = "截图纹理为空" };
            // 内容有效性检测：接近均匀纯色（方差≈0）视为"空画面"，不得当成功返回
            var (uniform, stats) = DetectUniform(tex);
            if (uniform)
            {
                return new CaptureResult
                {
                    Ok = false,
                    Error = "截图内容为空/均匀纯色（无场景画面、UI 或文字）。可能原因：编辑器无挂载的 "
                            + (view == "scene" ? "Scene" : "Game") + " View 面板（已降级相机渲染）或场景相机无可见内容",
                    Via = via,
                    Debug = stats,
                };
            }

            // 缩放到限制（保留比例）
            int w = tex.width, h = tex.height;
            float scale = Mathf.Min(1f, Mathf.Min((float)maxW / w, (float)maxH / h));
            if (scale < 1f)
            {
                w = Mathf.Max(1, Mathf.RoundToInt(w * scale));
                h = Mathf.Max(1, Mathf.RoundToInt(h * scale));
                var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, rt);
                var scaled = new Texture2D(w, h, TextureFormat.RGBA32, false);
                RenderTexture.active = rt;
                scaled.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                scaled.Apply();
                RenderTexture.active = null;
                UnityEngine.Object.DestroyImmediate(tex);
                tex = scaled;
            }

            var dir = Path.Combine(ProjectGuard.ProjectRoot, "Temp", "AiToolsCaptures");
            Directory.CreateDirectory(dir);
            string name = "capture_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + view + ".png";
            string full = Path.Combine(dir, name);
            File.WriteAllBytes(full, tex.EncodeToPNG());
            return new CaptureResult
            {
                Ok = true,
                Path = full,
                Width = tex.width,
                Height = tex.height,
                Via = via,
            };
        }

        /// <summary>
        /// 均匀纯色检测：按 8px 步长采样，计算亮度均值与平均绝对偏差。
        /// 偏差低于阈值视为均匀纯色（无内容）。
        /// </summary>
        private static (bool uniform, string stats) DetectUniform(Texture2D tex)
        {
            try
            {
                int step = 8;
                long sum = 0;
                long absSum = 0;
                int n = 0;
                for (int y = 0; y < tex.height; y += step)
                {
                    for (int x = 0; x < tex.width; x += step)
                    {
                        var c = tex.GetPixel(x, y);
                        float lum = (c.r + c.g + c.b) / 3f;
                        sum += (long)Mathf.RoundToInt(lum * 255f);
                        n++;
                    }
                }
                if (n == 0) return (true, "samples=0");
                float mean = (float)sum / n;
                for (int y = 0; y < tex.height; y += step)
                {
                    for (int x = 0; x < tex.width; x += step)
                    {
                        var c = tex.GetPixel(x, y);
                        float lum = (c.r + c.g + c.b) / 3f;
                        absSum += Mathf.Abs(Mathf.RoundToInt(lum * 255f) - Mathf.RoundToInt(mean));
                    }
                }
                float mad = (float)absSum / n;
                string stats = $"sampled={n}, meanLuma={mean:F1}, mad={mad:F2}";
                // 纯白(255)、纯黑(0)、纯色均满足 mad≈0；阈值放宽到 1.5 容纳轻微渐变色带
                return (mad < 1.5f, stats);
            }
            catch (Exception ex)
            {
                return (false, "detect-failed:" + ex.GetType().Name);
            }
        }
    }
}
