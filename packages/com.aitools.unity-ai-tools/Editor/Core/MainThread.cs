using System;
using System.Collections.Generic;
using System.Threading;
using UnityEditor;

namespace UnityAiTools
{
    /// <summary>
    /// 编辑状态守卫：写操作前检查 playmode / 编译状态。
    /// </summary>
    public static class AiEditorGuard
    {
        public static bool IsPlaying => EditorApplication.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode;
        public static bool IsCompiling => EditorApplication.isCompiling;

        /// <summary>写操作前置检查；返回 null 表示可执行，否则为错误结果。</summary>
        public static AiResult CheckMutationAllowed(string toolName)
        {
            if (IsPlaying)
            {
                return AiResult.Fail(AiErrorCodes.PlaymodeRestricted,
                    $"{toolName} 不能在 Play 模式执行（Unity 会在 Play 模式修改场景数据）。",
                    new Newtonsoft.Json.Linq.JObject { ["tool"] = toolName });
            }
            if (IsCompiling)
            {
                return AiResult.Fail(AiErrorCodes.EditorBusy,
                    $"{toolName} 不能在脚本编译期间执行。", null);
            }
            return null;
        }
    }

    /// <summary>
    /// 主线程执行器：队列 + 主线程 update 钩子。
    /// 关键约束：任何 Unity Editor API 只在主线程触碰 ——
    /// 1) [InitializeOnLoad] 保证静态构造器在域重载后的编辑器主线程执行，
    ///    在此注册 update 钩子并捕获主 SynchronizationContext（绝不在后台线程触发）；
    /// 2) 后台线程只做 lock+入队，并通过主 SynchronizationContext.Post 提示刷新
    ///    （Post 本身是线程安全的投递，不直接调用任何 Editor API）。
    /// </summary>
    [UnityEditor.InitializeOnLoad]
    public static class MainThread
    {
        private static readonly Queue<Action> Queue = new Queue<Action>();
        private static readonly object Lock = new object();
        private static readonly SynchronizationContext Context;
        private static readonly int MainThreadId;
        private static bool hooked;

        static MainThread()
        {
            // 静态构造器运行在编辑主线程（domain reload 后）
            MainThreadId = Thread.CurrentThread.ManagedThreadId;
            Context = SynchronizationContext.Current;
            EditorApplication.update += Drain;
            hooked = true;
        }

        public static void Enqueue(Action action)
        {
            if (action == null) return;
            lock (Lock) Queue.Enqueue(action);

            // 提示主线程尽快跑一轮（QueuePlayerLoopUpdate 只在主线程调用；
            // 后台线程通过 Update 钩子所在上下文投递，绝不直接碰 Editor API）
            if (Context != null && Thread.CurrentThread.ManagedThreadId != MainThreadId)
            {
                try
                {
                    Context.Post(_ =>
                    {
                        try { EditorApplication.QueuePlayerLoopUpdate(); } catch { }
                    }, null);
                }
                catch { }
            }
            else
            {
                try { EditorApplication.QueuePlayerLoopUpdate(); } catch { }
            }
        }

        private static void Drain()
        {
            while (true)
            {
                Action a;
                lock (Lock)
                {
                    if (Queue.Count == 0) return;
                    a = Queue.Dequeue();
                }
                try { a(); } catch (Exception ex) { UnityEngine.Debug.LogException(ex); }
            }
        }
    }
}
