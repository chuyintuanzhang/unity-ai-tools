# com.aitools.unity-ai-tools

Unity AI Tools —— 编辑器侧插件（Editor-only，独立 asmdef `UnityAiTools.Editor`）。

## 功能

- 本地桥：`TcpListener 127.0.0.1:8765`（可用环境变量 `UNITY_AI_TOOLS_PORT` 覆盖），
  换行分隔 JSON 协议；所有工具在编辑器**主线程**执行；
  状态文件：`~/.unity-ai-tools\unity-ai-tools-status.json`。
- 19 个工具：
  - 观察：`get_editor_state` `get_scene_hierarchy`(分页) `inspect_gameobject` `capture_view`(限分辨率+空白检测) `read_console`
  - 操作（全部 AI 专属 Undo 组 + 场景 dirty + playmode/编译守卫）：`create_gameobject` `modify_gameobject`(事务化) `add_component` `remove_component` `set_serialized_property` `save_scene`(需 confirm) `enter_play_mode` `exit_play_mode` `undo`(只撤 AI 组) `redo`
  - 脚本：`apply_text_patch`(保留编码/行尾风格+原子替换+字节备份) `request_compilation` `get_compilation_state` `refresh_assets`
- 桥内部工具（`__` 前缀，不进 AI 目录）：`__discover` `__ping` `__test_scene` `__close_test_scene` `__run_self_tests`。

## 依赖

- `com.unity.nuget.newtonsoft-json >= 3.2.1`（package.json 已声明，随包自动解析）。
- Unity 2021.3+（Objective：更低版本内部 API 反射降级：AI Undo 组不可用时 undo 拒绝执行并提示）。

## 安装

嵌入式包：将本目录放入目标项目 `Packages/com.aitools.unity-ai-tools/`（随 SVN/Git 提交）。
打开编辑器后插件自动编译并启动桥（无需改 manifest —— 嵌入式包自动发现）。

## 配套

MCP Server（Node，零第三方依赖）：`unity-ai-mcp-server`（本仓库 `<repo>/mcp-server`）。
AI 客户端接入一行（DSH `cordis.yml` / Claude Code `.mcp.json`）：`command: node, args: [<server>/src/server.js]`。

## 许可

MIT（见 LICENSE.md）。
