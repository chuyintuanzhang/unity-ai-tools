# Unity AI Tools

给 Unity 编辑器做的一套 **AI 可调用工具链**：AI 客户端（DSH / Claude Code / Cursor 等）通过
本地 MCP Server 调用 19 个结构化工具，让 AI 获得 Unity 编辑器的"眼睛"（真实状态/层级/截图/控制台）
、"手"（带安全守卫的创建/修改/组件/序列化字段/Undo）与"反馈闭环"（每次写入自动验证 + 可回滚）。

```
AI 客户端（DSH / Claude Code / Cursor…）
    │  stdio MCP（JSON-RPC 2.0）
    ▼
mcp-server/                      ← Node.js，零第三方依赖
    │  TCP 127.0.0.1:8765（换行分隔 JSON）
    ▼
packages/com.aitools.unity-ai-tools/   ← Unity 嵌入式包（Editor-only）
    所有 Unity API 在编辑器主线程执行；写操作带 AI 专属 Undo 组 + 场景 dirty 标记
```

## 特性

- **19 个工具**：观察（编辑器状态/分页层级/对象检查/受限分辨率截图/控制台）、
  操作（创建/修改/组件增删/序列化字段/保存场景/Play 模式/undo/redo）、
  脚本（unified diff 补丁/请求编译/编译状态/刷新 Assets）。
- **安全契约**：统一返回信封 `{success, data, error, warnings, verification}`；
  8 类结构化错误码；服务端强制参数 Schema（类型/必填/范围/枚举/未声明字段）；
  截图空白检测；补丁保留编码与行尾风格 + 原子替换 + 字节备份；
  `save_scene` 必须显式确认；禁止任意 C#/菜单/系统命令执行。
- **AI 专属 Undo 组**：每次写操作独立分组（`AI:<tool>`）；`undo` 只撤销 AI 组，
  栈顶为用户操作时直接拒绝 —— 永不误撤用户工作。
- **零污染**：测试与验收在临时 additive 场景运行，结束时直接丢弃。
- **零业务耦合**：代码只依赖 UnityEditor / UnityEngine / Newtonsoft.Json，
  可整体复制到任何 Unity 2021.3+ 项目（不引入运行时包体、不改玩家构建行为）。

## 目录

```
mcp-server/                      MCP Server（stdio ↔ Unity 桥转发）
packages/com.aitools.unity-ai-tools/   Unity 插件（嵌入式包，含 package.json）
```

## 快速开始

1. 把 `packages/com.aitools.unity-ai-tools/` 复制到目标项目
   `Packages/com.aitools.unity-ai-tools/`（需 manifest 含 `com.unity.nuget.newtonsoft-json`，
   package.json 已声明依赖，打开编辑器自动解析）。首次导入后桥自动监听 `127.0.0.1:8765`。
2. 启动 MCP Server：`node mcp-server/src/server.js`。
3. AI 客户端接入（DSH `cordis.yml` 或 Claude Code `.mcp.json`）：
   ```json
   { "mcpServers": { "unity": { "command": "node", "args": ["<path>/mcp-server/src/server.js"] } } }
   ```
   模型侧工具名：`mcp__unity__get_scene_hierarchy` 等。

详细工具清单与安全说明见 [mcp-server/README.md](mcp-server/README.md) 与
[包内 README](packages/com.aitools.unity-ai-tools/README.md)。

## 版本兼容

- 目标 Unity **2021.3+**（内部 API 反射均有 null 降级：AI Undo 组不可用时 `undo` 拒绝并提示）。
- 端口可用环境变量 `UNITY_AI_TOOLS_PORT` 覆盖（多项目同机并行请分配不同端口）。

## 许可

MIT —— 见 [LICENSE](mcp-server/LICENSE)。
