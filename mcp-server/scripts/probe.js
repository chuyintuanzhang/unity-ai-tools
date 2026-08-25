'use strict';
// 直连 Unity 桥探针：验证握手、工具注册、get_editor_state 真实数据
const { UnityBridge } = require('../src/bridge');

(async () => {
  const bridge = new UnityBridge();
  const ping = await bridge.ping();
  console.log('PING:', JSON.stringify(ping));

  const tools = await bridge.discover();
  console.log(`DISCOVER: ${tools.length} tools`);
  for (const t of tools) console.log('  -', t.name);

  const state = await bridge.call('get_editor_state', {});
  console.log('STATE:', JSON.stringify({
    success: state.success,
    error: state.error,
    unity: state.data && state.data.project && state.data.project.unityVersion,
    scene: state.data && state.data.scene && state.data.scene.name,
    playMode: state.data && state.data.editor && state.data.editor.playMode,
    compiling: state.data && state.data.editor && state.data.editor.isCompiling,
    canOperate: state.data && state.data.canOperate,
  }, null, 2));
  bridge.close();
})().catch(e => { console.error('PROBE FAIL:', e.message); process.exit(1); });
