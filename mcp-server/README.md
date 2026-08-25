# Unity AI Tools（unity-ai-mcp-server）

为 Unity 项目实现的自研 AI 编辑器工具链（**不依赖** 任何第三方 Unity MCP/CLI 方案），
与游戏业务代码完全隔离。型号：`Unity AI Tools`（Unity 侧包 `com.aitools.unity-ai-tools`）。

```
AI 客户端（DSH / Claude Code / Cursor…）
    │  stdio MCP（JSON-RPC 2.0，换行分隔）
    ▼
[本目录] unity-ai-mcp-server  (Node.js，零第三方依赖)
    │  TCP 127.0.0.1:8765（换行分隔 JSON 帧）
    ▼
[Unity 嵌入式包] com.aitools.unity-ai-tools（asmdef UnityAiTools.Editor）
    所有 Unity API 均在编辑器主线程执行；写操作全部带 AI 专属 Undo 组 + 场景 dirty 标记
```

## 组件

| 位置 | 说明 |
|---|---|
| `Packages/com.aitools.unity-ai-tools/` | Unity 嵌入式包：桥服务（TcpListener :8765，主线程派发）+ 19 个工具 + 内置自检 + EditMode 测例 |
| `<repo>/mcp-server\` | MCP Server（本目录）：stdio MCP 协议 ↔ Unity 桥转发，`unity-ai-mcp-server` |
| `<repo>/mcp-server\cli\smoke.js` | 最小 MCP 客户端：工具发现 + 完整闭环验收（临时场景隔离） |

## 启动

1. Unity 编辑器打开本项目（插件编译成功后自动监听 `127.0.0.1:8765`；
   可用环境变量 `UNITY_AI_TOOLS_PORT` 改端口，状态文件在 `~/.unity-ai-tools\`）。
2. 直接运行 MCP Server：`node <repo>/mcp-server\src\server.js`

### 接入 DSH（本仓库 Harness）

在对应 `cordis.yml` 增加一行：

```yaml
- id: mcp-unity
  name: '@deepseek-ai/dsh-mcp-client'
  config:
    serverName: unity
    transport: stdio
    command: node
    args: ['D:\\v2\\tools\\unity-ai-mcp-server\\src\\server.js']
```

模型工具名变为 `mcp__unity__get_scene_hierarchy` 等。

### 接入 Claude Code / Cursor

`.mcp.json`：

```json
{
  "mcpServers": {
    "unity": {
      "command": "node",
      "args": ["D:\\v2\\tools\\unity-ai-mcp-server\\src\\server.js"]
    }
  }
}
```

## 工具清单（19）

### 观察类（眼睛）
| 工具 | 说明 |
|---|---|
| `get_editor_state` | Unity 版本、当前场景、PlayMode、是否编译、canOperate、控制台计数、桥状态 |
| `get_scene_hierarchy` | 分页层级：instanceId/名称/路径/active/tag/layer/组件；支持 query/depth/分页 |
| `inspect_gameobject` | instanceId 或 path → Transform/组件/可序列化字段值/组件 instanceId/Prefab 来源 |
| `capture_view` | Game View / Scene View 截图 → `Temp/AiToolsCaptures/*.png`（限分辨率 ≤2048，可选 base64） |
| `read_console` | 控制台结构化日志/警告/错误/堆栈，severity 过滤 + 分页 |

### 操作类（手，全部 Undo + dirty + playmode/编译守卫）
`create_gameobject` / `modify_gameobject` / `add_component` / `remove_component` /
`set_serialized_property` / `save_scene` / `enter_play_mode` / `exit_play_mode` / `undo` / `redo`

### 脚本类
`apply_text_patch`（白名单扩展名的 unified diff，dryRun 支持，自动备份）/
`request_compilation` / `get_compilation_state` / `refresh_assets`

> `refresh_assets`：等效 Unity 菜单 Assets ▸ Refresh（同步导入）。修改任何脚本/资产文件后调用它即可自动触发编译，无需在编辑器里手动刷新（即使您关闭了 Preferences ▸ General ▸ Auto Refresh）。

## 统一返回信封

```json
{
  "success": true,
  "data": { },
  "error": null,
  "warnings": [],
  "verification": {}
}
```

错误 `error.code` 取值：`invalid_argument` `not_found` `ambiguous_target` `editor_busy`
`compile_failed` `playmode_restricted` `timeout` `internal_error`（`forbidden` 保留）。
失败时 `success=false` 且 MCP `isError=true`，内容仍是完整信封（非静默失败）。

## AI 操作协议（建议）

1. `get_editor_state` → 2. `get_scene_hierarchy` / `inspect_gameobject` 精确定位（instanceId）
→ 3. 最小范围写操作 → 4. `inspect_gameobject` / `capture_view` 验证 → 5. `read_console`
检查错误 → 6. 验证通过才报告成功；失败最多修复 2 次；目标不唯一时停止并返回候选。

## 安全与限制

- **Undo 只属于 AI 组**：每次写操作开启独立 Undo 组并打标 `AI:<tool>`（一个工具调用 = 一个撤销单元）；
  `undo` 工具**先检查组名**——栈顶不是 AI 组时**拒绝执行**（返回结构化错误），绝不会撤销用户操作。
  `redo` 为全局重做栈（无法预知归属），建议紧随 Undo 使用并以 `verifyInstanceId/expect` 锚点核对。
- **测试零污染**：smoke 与内置自检均在【临时 additive 场景】执行，结束直接丢弃；
  smoke 含"零污染断言"（活动场景 dirty 状态前后不变），并验证"无可撤 AI 组时 undo 拒绝"。
- `modify_gameobject` 事务化（校验全前置）；测试/自检不写成 .cs（顶层语句会参与 Unity 编译 → CS8805）。
- `apply_text_patch` 仅允许项目内白名单文本，拒绝 ProjectSettings/Library/Temp/场景/prefab/meta/manifest；
  **保留原始编码与行尾风格（UTF-8 BOM/无 BOM、CRLF/LF）**；临时文件 + 原子替换；备份保存原始字节。
- `save_scene` 必须显式 `confirm=true`（建议配 `expectedPath`），否则拒绝。
- **MCP Server 服务端强制参数 Schema**：类型/必填/范围/枚举/未声明字段全覆盖
  （`capture_view(view:"bogus")`、`pageSize=99999`、`{instanceId:"bad", extra:1}` 等实测全部被拒）。
- **截图空白检测**：均匀纯色画面（方差≈0）判定为失败并返回结构化错误 + 诊断链；
  抓图优先级：编辑器窗口最终合成画面（含 Overlay UI，需面板打开）→ ScreenCapture（仅 Play）→ 相机渲染。
  当前无 GameView 面板的编辑器形态下，`camera-rt` 内容由场景相机决定（空场景纯色会被正确拒绝）。
- 禁止任意 C# 执行、任意菜单执行、任意系统命令（未实现任何此类工具）。
- Play 模式与编译期间写操作返回 `playmode_restricted` / `editor_busy`。
- 桥仅监听 127.0.0.1；未内置鉴权，请勿在不可信环境共享本机。
- 进入/退出 Play 模式与请求编译会触发 domain reload，桥自动重启，客户端自动重连。
- 离线编译产物输出到 `%TEMP%\aitools-offline-build`（不落在交付目录）。
