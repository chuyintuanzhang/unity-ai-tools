'use strict';
/**
 * 工具目录：18 个工具 + 严格 JSON Schema（additionalProperties:false，类型/范围约束）。
 * 与 Unity 插件 Assets/Editor/AiTools 中的工具一一对应。
 */

const vec3 = {
  oneOf: [
    { type: 'array', items: { type: 'number' }, minItems: 3, maxItems: 3, description: '[x,y,z]' },
    { type: 'object', properties: { x: { type: 'number' }, y: { type: 'number' }, z: { type: 'number' } }, required: ['x', 'y', 'z'], additionalProperties: false },
  ],
  description: '位置/旋转(欧拉角)/缩放',
};

const target = {
  description: '目标定位：instanceId（整数）或 path（层级路径，如 SceneRoot/Child）。建议优先 instanceId。',
  oneOf: [
    { type: 'object', properties: { instanceId: { type: 'integer', description: '来自 get_scene_hierarchy/inspect_gameobject' } }, required: ['instanceId'], additionalProperties: false },
    { type: 'object', properties: { path: { type: 'string' } }, required: ['path'], additionalProperties: false },
  ],
};

module.exports = [
  // ============================================================ 观察类
  {
    name: 'get_editor_state',
    description: '返回 Unity 版本、当前场景、PlayMode、是否编译、是否可操作、控制台错误计数、桥状态。AI 每次操作前应首先调用。',
    inputSchema: {
      type: 'object',
      properties: {},
      additionalProperties: false,
    },
  },
  {
    name: 'get_scene_hierarchy',
    description: '分页返回场景 GameObject 层级（instanceId、名称、路径、active、tag、layer、组件类型）。支持名称/路径过滤、深度限制、分页。',
    inputSchema: {
      type: 'object',
      properties: {
        query: { type: 'string', description: '按名称或路径子串过滤（可选）' },
        includeInactive: { type: 'boolean', description: '是否包含非激活对象，默认 true' },
        depth: { type: 'integer', minimum: 1, maximum: 32, description: '递归深度限制（可选）' },
        page: { type: 'integer', minimum: 1, description: '页码，默认 1' },
        pageSize: { type: 'integer', minimum: 1, maximum: 200, description: '每页条数，默认 50' },
      },
      additionalProperties: false,
    },
  },
  {
    name: 'inspect_gameobject',
    description: '按 instanceId 或唯一层级路径检查 GameObject：Transform、组件实例 ID、可序列化字段与值、Prefab 来源。',
    inputSchema: {
      type: 'object',
      properties: {
        ...target.oneOf[0].properties,
        ...target.oneOf[1].properties,
        includeComponents: { type: 'boolean', description: '是否包含组件字段细节，默认 true' },
      },
      oneOf: [
        { required: ['instanceId'] },
        { required: ['path'] },
      ],
      additionalProperties: false,
    },
  },
  {
    name: 'capture_view',
    description: '截取 Game View 或 Scene View（PNG 到项目 Temp/，不进入游戏包体），返回路径与尺寸；maxWidth/maxHeight 限制分辨率（上限 2048）。取图优先级：①编辑器窗口最终合成画面（含 Screen Space Overlay UI，需对应面板已打开）→ ②ScreenCapture → ③场景相机渲染（via=camera-rt，无 Overlay UI，页面白/空由场景内容决定）。',
    inputSchema: {
      type: 'object',
      properties: {
        view: { type: 'string', enum: ['game', 'scene'], description: 'Game View 或 Scene View，默认 game' },
        maxWidth: { type: 'integer', minimum: 64, maximum: 2048, description: '最大宽度，默认 1280' },
        maxHeight: { type: 'integer', minimum: 64, maximum: 2048, description: '最大高度，默认 720' },
        includeBase64: { type: 'boolean', description: '是否在结果中附带 base64 图片（>4MB 时跳过），默认 false' },
      },
      additionalProperties: false,
    },
  },
  {
    name: 'read_console',
    description: '读取 Unity 控制台结构化日志/警告/错误及堆栈（新→旧），支持 severity 过滤与分页。',
    inputSchema: {
      type: 'object',
      properties: {
        severity: { type: 'string', enum: ['all', 'error', 'warning', 'log'], description: '过滤级别，默认 all' },
        page: { type: 'integer', minimum: 1, description: '页码，默认 1' },
        pageSize: { type: 'integer', minimum: 1, maximum: 200, description: '每页条数，默认 50' },
      },
      additionalProperties: false,
    },
  },

  // ============================================================ 操作类（全部带 Undo + dirty + 守卫）
  {
    name: 'create_gameobject',
    description: '创建空 GameObject（Undo 可撤销）。返回 instanceId 供后续定位。Play 模式/编译期间拒绝执行。',
    inputSchema: {
      type: 'object',
      properties: {
        name: { type: 'string', minLength: 1, description: '新对象名称（必需）' },
        parent: { ...target.oneOf[0], description: '父级定位：路径或 instanceId' },
        position: vec3,
        rotation: vec3,
        scale: vec3,
        active: { type: 'boolean', description: '默认 true' },
      },
      required: ['name'],
      additionalProperties: false,
    },
  },
  {
    name: 'modify_gameobject',
    description: '修改 GameObject 字段（changes 对象：name/active/tag/layer/parent/position/rotation/scale）。Play 模式/编译期间拒绝执行。tag 修改不支持 Undo。',
    inputSchema: {
      type: 'object',
      properties: {
        ...target.oneOf[0].properties,
        ...target.oneOf[1].properties,
        changes: {
          type: 'object',
          properties: {
            name: { type: 'string' },
            active: { type: 'boolean' },
            tag: { type: 'string' },
            layer: { type: 'integer', minimum: 0, maximum: 31 },
            parent: { ...target.oneOf[0], description: '新的父级（路径或 instanceId）' },
            position: vec3,
            rotation: vec3,
            scale: vec3,
          },
          additionalProperties: false,
          minProperties: 1,
        },
      },
      required: ['changes'],
      oneOf: [{ required: ['instanceId'] }, { required: ['path'] }],
      additionalProperties: false,
    },
  },
  {
    name: 'add_component',
    description: '为 GameObject 添加组件。componentType 支持完整类型名（如 UnityEngine.BoxCollider）或唯一短名；同 GameObject 已有同类型组件会出错。',
    inputSchema: {
      type: 'object',
      properties: {
        ...target.oneOf[0].properties,
        ...target.oneOf[1].properties,
        componentType: { type: 'string', minLength: 1, description: '组件类型名（必需）' },
      },
      required: ['componentType'],
      oneOf: [{ required: ['instanceId'] }, { required: ['path'] }],
      additionalProperties: false,
    },
  },
  {
    name: 'remove_component',
    description: '移除组件。componentType 或 componentInstanceId 二选一；同类型多个时必须用 componentInstanceId。不能移除 Transform。',
    inputSchema: {
      type: 'object',
      properties: {
        ...target.oneOf[0].properties,
        ...target.oneOf[1].properties,
        componentType: { type: 'string', description: '组件类型名' },
        componentInstanceId: { type: 'integer', description: '来自 inspect_gameobject 的组件 instanceId' },
      },
      oneOf: [{ required: ['instanceId'] }, { required: ['path'] }],
      anyOf: [{ required: ['componentType'] }, { required: ['componentInstanceId'] }],
      additionalProperties: false,
    },
  },
  {
    name: 'set_serialized_property',
    description: '设置组件可序列化字段。propertyPath 为序列化字段路径（如 m_IsTrigger、m_Size、m_Enabled）。支持 String/Int/Float/Bool/Enum/Vector2/3/4/Color/ObjectReference(资源路径)/Array。',
    inputSchema: {
      type: 'object',
      properties: {
        ...target.oneOf[0].properties,
        ...target.oneOf[1].properties,
        componentType: { type: 'string', description: '组件类型名（与该组件由 componentInstanceId 二选一）' },
        componentInstanceId: { type: 'integer', description: '组件 instanceId（与 componentType 二选一）' },
        propertyPath: { type: 'string', minLength: 1, description: '序列化字段路径（必需）' },
        value: { description: '字段值（类型匹配字段；Object 引用传资源路径字符串；数组传数组）' },
      },
      required: ['propertyPath', 'value'],
      oneOf: [{ required: ['instanceId'] }, { required: ['path'] }],
      anyOf: [{ required: ['componentType'] }, { required: ['componentInstanceId'] }],
      additionalProperties: false,
    },
  },
  {
    name: 'save_scene',
    description: '保存当前场景到磁盘（覆盖 .unity 文件）。高危险操作：必须传 confirm=true；建议同时传 expectedPath 锁定目标场景路径。未命名场景会报错。',
    inputSchema: {
      type: 'object',
      properties: {
        confirm: { type: 'boolean', description: '显式确认覆盖当前场景（必需，默认 false 拒绝）' },
        expectedPath: { type: 'string', description: '期望场景路径（如 Assets/Scene/Entry.unity），防误存' },
      },
      required: ['confirm'],
      additionalProperties: false,
    },
  },
  {
    name: 'enter_play_mode',
    description: '请求进入 Play 模式（异步）。进入后 domain reload，桥会在数百毫秒内自动重启。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
  {
    name: 'exit_play_mode',
    description: '请求退出 Play 模式（异步）。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
  {
    name: 'undo',
    description: '撤销【仅限 AI 专属 Undo 组】（每次写操作打标 AI:<tool>，一组=一个撤销单元）。栈顶不是 AI 组时拒绝执行，绝不触碰用户操作。',
    inputSchema: {
      type: 'object',
      properties: {
        steps: { type: 'integer', minimum: 1, maximum: 50, description: '撤销步骤数（每步=一个 AI 组），默认 1' },
      },
      additionalProperties: false,
    },
  },
  {
    name: 'redo',
    description: '重做最近一步（Redo 为全局重做栈，无法预知组归属；建议紧随 Undo 使用并以 verifyInstanceId/expect 锚点核对）。',
    inputSchema: {
      type: 'object',
      properties: {
        steps: { type: 'integer', minimum: 1, maximum: 50, description: '重做步数，默认 1' },
        verifyInstanceId: { type: 'integer', description: '锚点对象 instanceId：重做后核对存在性' },
        expect: { type: 'string', enum: ['gone', 'exists'], description: '期望锚点状态' },
      },
      additionalProperties: false,
    },
  },

  // ============================================================ 脚本类
  {
    name: 'apply_text_patch',
    description: '对项目内文本文件应用 unified diff（仅白名单扩展名；禁止 ProjectSettings/Library/Temp/场景/prefab/meta/manifest）。dryRun=true 只校验不写入；写入前自动备份到 Temp/AiToolsPatches/。',
    inputSchema: {
      type: 'object',
      properties: {
        path: { type: 'string', minLength: 1, description: '项目内路径，如 Assets/Scripts/xxx.cs 或 Assets/xxx.json' },
        patch: { type: 'string', minLength: 1, description: 'unified diff（@@ -a,b +c,d @@ 格式）' },
        dryRun: { type: 'boolean', description: '只校验不写入，默认 false' },
      },
      required: ['path', 'patch'],
      additionalProperties: false,
    },
  },
  {
    name: 'request_compilation',
    description: '请求 Unity 脚本编译。会触发 domain reload 与桥自动重连；编译中置为 editor_busy/幂等。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
  {
    name: 'get_compilation_state',
    description: '返回编译状态：isCompiling、上次编译是否成功、错误/警告数、失败程序集列表。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
  {
    name: 'refresh_assets',
    description: '真实导入 Assets（等效菜单 Assets ▸ Refresh），脚本变更后自动触发编译。修改任何脚本/资产文件后调用本工具，无需手动刷新。',
    inputSchema: {
      type: 'object',
      properties: {
        forceSynchronous: { type: 'boolean', description: '同步导入（默认 true）' },
      },
      additionalProperties: false,
    },
  },
];
