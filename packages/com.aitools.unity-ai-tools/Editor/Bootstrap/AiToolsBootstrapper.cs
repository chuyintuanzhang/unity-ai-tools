using UnityEditor;

namespace UnityAiTools
{
    /// <summary>
    /// 工具注册引导：定义 18 个 MCP 工具的元数据与处理器，登记到 AiToolRegistry。
    /// 观察类（5）+ 操作类（10）+ 脚本类（3）。
    /// </summary>
    [InitializeOnLoad]
    public static class AiToolsBootstrapper
    {
        static AiToolsBootstrapper()
        {
            RegisterAll();
            CompilationTracker.EnsureSubscribed();
        }

        private static void RegisterAll()
        {
            // ============ 观察类 ============
            AiToolRegistry.Register(new AiToolDef
            {
                Name = "get_editor_state",
                Description = "返回 Unity 版本、当前场景、PlayMode、是否编译、是否可操作、控制台错误数等编辑器实时状态。任何操作前先调用。",
                Handler = Tools.StateAndSceneTools.GetEditorState,
            });
            AiToolRegistry.Register(new AiToolDef
            {
                Name = "get_scene_hierarchy",
                Description = "分页返回场景 GameObject 层级：instanceId、名称、路径、active、tag、layer、组件类型。支持 query/includeInactive/depth/page/pageSize。",
                Handler = Tools.StateAndSceneTools.GetSceneHierarchy,
            });
            AiToolRegistry.Register(new AiToolDef
            {
                Name = "inspect_gameobject",
                Description = "按 instanceId 或层级路径检查 GameObject：Transform、组件列表及可序列化字段（含字段值、组件 instanceId）。",
                Handler = Tools.StateAndSceneTools.InspectGameObject,
            });
            AiToolRegistry.Register(new AiToolDef
            {
                Name = "capture_view",
                Description = "截取 Game View 或 Scene View，输出 PNG 到项目 Temp/，返回路径与尺寸；maxWidth/maxHeight 限制分辨率（上限 2048）。",
                Handler = Tools.CaptureConsoleTools.CaptureView,
            });
            AiToolRegistry.Register(new AiToolDef
            {
                Name = "read_console",
                Description = "读取 Unity 控制台结构化日志/警告/错误及堆栈，severity=error|warning|log|all，分页返回。",
                Handler = Tools.CaptureConsoleTools.ReadConsole,
            });

            // ============ 操作类（全部带 Undo + dirty + playmode/编译守卫） ============
            RegisterMutation("create_gameobject",
                "以 name 创建空 GameObject（可选 parent=路径或instanceId对象、position/rotation/scale/active）。返回 instanceId 供后续定位。",
                Tools.MutationTools.CreateGameObject);
            RegisterMutation("modify_gameobject",
                "修改 GameObject 的 name/active/tag/layer/parent/position/rotation/scale；changes 为字段对象。",
                Tools.MutationTools.ModifyGameObject);
            RegisterMutation("add_component",
                "为 GameObject 添加组件（componentType 支持全名或唯一短名）。",
                Tools.MutationTools.AddComponent);
            RegisterMutation("remove_component",
                "移除组件（componentType 或 componentInstanceId；同类型多个需 componentInstanceId）。",
                Tools.MutationTools.RemoveComponent);
            RegisterMutation("set_serialized_property",
                "设置组件可序列化字段（propertyPath，如 m_IsTrigger/m_Size）；支持 String/Int/Float/Bool/Enum/Vector2/3/4/Color/ObjectReference/Array。",
                Tools.MutationTools.SetSerializedProperty);
            RegisterMutation("save_scene",
                "保存当前场景到磁盘（覆盖 .unity 文件；未命名场景会报错）。",
                Tools.MutationTools.SaveScene);
            RegisterMutation("enter_play_mode",
                "请求进入 Play 模式（异步；切换后桥服务自动重启重建）。",
                Tools.MutationTools.EnterPlayMode);
            RegisterMutation("exit_play_mode",
                "请求退出 Play 模式（异步）。",
                Tools.MutationTools.ExitPlayMode);
            RegisterMutation("undo",
                "执行 Undo（steps 默认 1，最大 50）。",
                Tools.MutationTools.Undo);
            RegisterMutation("redo",
                "执行 Redo（steps 默认 1，最大 50）。",
                Tools.MutationTools.Redo);

            // ============ 脚本类 ============
            RegisterScript("apply_text_patch",
                "对项目内文本文件应用 unified diff（仅白名单扩展名 .cs/.json/.txt/.md/.shader 等；禁止 ProjectSettings/场景/prefab/meta/manifest）。dryRun 只检查不写入。",
                Tools.ScriptTools.ApplyTextPatch);
            RegisterScript("request_compilation",
                "请求 Unity 脚本编译（会触发 domain reload 与桥服务重连）。",
                Tools.ScriptTools.RequestCompilation);
            RegisterScript("get_compilation_state",
                "返回编译状态：isCompiling、上次是否成功、错误数、失败程序集。",
                Tools.ScriptTools.GetCompilationState);
            RegisterScript("refresh_assets",
                "真实导入 Assets（等效菜单 Assets ▸ Refresh）：脚本变更后自动触发编译。修改插件/脚本文件后调用它即可，无需手动刷新。",
                Tools.RefreshTools.RefreshAssets);
        }

        private static void RegisterMutation(string name, string desc, System.Func<Newtonsoft.Json.Linq.JObject, AiResult> handler)
        {
            AiToolRegistry.Register(new AiToolDef { Name = name, Description = desc, IsMutation = true, Handler = handler });
        }

        private static void RegisterScript(string name, string desc, System.Func<Newtonsoft.Json.Linq.JObject, AiResult> handler)
        {
            AiToolRegistry.Register(new AiToolDef { Name = name, Description = desc, IsScript = true, Handler = handler });
        }
    }
}
