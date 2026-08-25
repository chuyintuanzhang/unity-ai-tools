using System;
using System.Reflection;
using UnityEditor;

namespace UnityAiTools
{
    /// <summary>
    /// AI 专属 Undo 组管理（基于 Unity 2021.3 Undo 内部 API，反射访问）：
    /// - 写操作开始：IncrementCurrentGroup() 开新组；
    /// - 写操作提交：SetCurrentGroupName("AI:&lt;tool&gt;") 给组打上 AI 标签；
    /// - undo 工具：只允许撤销"栈顶是 AI 组"的步骤 ——
    ///   若栈顶组是用户操作（非 AI 组），直接拒绝执行，避免误撤用户工作。
    /// 注意：执行 PerformUndo 后组指针回退到上一组，因此连续调用天然逐组前进。
    /// </summary>
    public static class AiUndoGroup
    {
        public const string Prefix = "AI:";

        private static readonly Lazy<MethodInfo> GetCurrentGroup =
            new Lazy<MethodInfo>(() => Find("GetCurrentGroup"));
        private static readonly Lazy<MethodInfo> GetCurrentGroupName =
            new Lazy<MethodInfo>(() => Find("GetCurrentGroupName"));
        private static readonly Lazy<MethodInfo> IncrementCurrentGroup =
            new Lazy<MethodInfo>(() => Find("IncrementCurrentGroup"));
        private static readonly Lazy<MethodInfo> SetCurrentGroupName =
            new Lazy<MethodInfo>(() => Find("SetCurrentGroupName"));

        private static MethodInfo Find(string name)
        {
            try
            {
                return typeof(Undo).GetMethod(name,
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            }
            catch { return null; }
        }

        public static bool TryBegin()
        {
            try
            {
                if (IncrementCurrentGroup.Value == null) return false;
                IncrementCurrentGroup.Value.Invoke(null, null);
                return true;
            }
            catch { return false; }
        }

        public static bool TryCommit(string tool)
        {
            try
            {
                if (SetCurrentGroupName.Value == null) return false;
                SetCurrentGroupName.Value.Invoke(null, new object[] { Prefix + tool });
                return true;
            }
            catch { return false; }
        }

        /// <summary>当前（栈顶）组名是否为 AI 组。</summary>
        public static bool CurrentIsAi()
        {
            try
            {
                if (GetCurrentGroupName.Value == null) return false;
                var name = (string)GetCurrentGroupName.Value.Invoke(null, null);
                return name != null && name.StartsWith(Prefix, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>当前（栈顶）组名（诊断/提示用；失败返回 null）。</summary>
        public static string Title()
        {
            try
            {
                if (GetCurrentGroupName.Value == null) return null;
                return (string)GetCurrentGroupName.Value.Invoke(null, null);
            }
            catch { return null; }
        }

        /// <summary>当前组号（诊断用）。</summary>
        public static int CurrentGroup()
        {
            try
            {
                if (GetCurrentGroup.Value == null) return -1;
                return (int)GetCurrentGroup.Value.Invoke(null, null);
            }
            catch { return -1; }
        }
    }
}
