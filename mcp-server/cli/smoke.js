#!/usr/bin/env node
'use strict';
/**
 * 最小 MCP 客户端验证（零依赖）：以任何 AI 客户端相同的方式连接本 MCP Server。
 *
 * 组织方式（行为断言，非名称存在性计数）：
 *   A. 协议与发现（1 条：工具名集合一致）
 *   B. 只读"眼睛"（状态/层级）
 *   C. 写操作闭环 —— 全程在桥内部工具创建的【临时 additive 场景】执行，
 *      结束后丢弃场景；任何失败立即中止，绝不触碰用户场景/全局 Undo 缓存
 *   D. 服务端参数 Schema 强制（含审查指出的攻击面：enum 非法值、类型错误、
 *      未声明字段、越界 — 全部必须结构化拒绝）
 *   E. 权限契约（save_scene 无 confirm 拒绝）
 *   F. 编译状态
 */
const { spawn } = require('child_process');
const path = require('path');
const readline = require('readline');

const SERVER = process.argv[2] || path.join(__dirname, '..', 'src', 'server.js');

let failures = 0;
let okCount = 0;
let aborted = false;

function ok(name, cond, detail) {
  if (cond) { okCount++; console.log(`  ✓ ${name}`); }
  else { failures++; aborted = true; console.error(`  ✗ ${name} ${detail || ''} —— 中止后续步骤`); }
}

class McpClient {
  constructor() {
    this.child = spawn(process.execPath, [SERVER], { stdio: ['pipe', 'pipe', 'inherit'] });
    this.rl = readline.createInterface({ input: this.child.stdout });
    this.pending = new Map();
    this.seq = 0;
    this.rl.on('line', (line) => {
      line = line.trim();
      if (!line) return;
      let msg; try { msg = JSON.parse(line); } catch { return; }
      if (msg.id !== undefined && this.pending.has(msg.id)) {
        const p = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) p.reject(new Error(`${msg.error.code}: ${msg.error.message}`));
        else p.resolve(msg.result);
      }
    });
  }

  request(method, params) {
    const id = ++this.seq;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
      setTimeout(() => {
        if (this.pending.has(id)) { this.pending.delete(id); reject(new Error('请求超时')); }
      }, 90000);
    });
  }

  async initialize() {
    const r = await this.request('initialize', {
      protocolVersion: '2025-06-18',
      capabilities: {},
      clientInfo: { name: 'smoke-test', version: '1.0.0' },
    });
    this.child.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n');
    return r;
  }

  async listTools() {
    const r = await this.request('tools/list', {});
    return r.tools;
  }

  async callTool(name, args) {
    const r = await this.request('tools/call', { name, arguments: args });
    let envelope = null;
    try { envelope = JSON.parse(r.content[0].text); } catch { }
    return { mcpResult: r, envelope };
  }

  close() { try { this.child.kill(); } catch { } }
}

function env(call) {
  return call && typeof call === 'object' && typeof call.success === 'boolean' ? call : null;
}

(async () => {
  const client = new McpClient();
  const t0 = Date.now();

  console.log('\n== A. MCP 握手与工具发现 ==');
  const init = await client.initialize();
  ok('initialize 握手成功(serverInfo=unity-ai-tools)', init && init.serverInfo && init.serverInfo.name === 'unity-ai-tools');
  const tools = await client.listTools();
  const expect = ['get_editor_state', 'get_scene_hierarchy', 'inspect_gameobject', 'capture_view', 'read_console',
    'create_gameobject', 'modify_gameobject', 'add_component', 'remove_component', 'set_serialized_property',
    'save_scene', 'enter_play_mode', 'exit_play_mode', 'undo', 'redo',
    'apply_text_patch', 'request_compilation', 'get_compilation_state', 'refresh_assets'];
  const names = tools.map(t => t.name).sort();
  const missing = expect.filter(n => !names.includes(n));
  ok(`工具目录完整（发现 ${names.length} 个，要求 19；缺失=${missing.length ? missing.join(',') : '无'}）`,
    names.length >= 19 && missing.length === 0);

  console.log('\n== B. 只读"眼睛" ==');
  const st = env((await client.callTool('get_editor_state', {})).envelope);
  ok('get_editor_state 返回信封+真实状态', st && st.success && st.data && st.data.project && st.data.scene && st.data.editor);
  if (!st || !st.success) { aborted = true; }
  if (!aborted) {
    console.log(`    [环境] unity=${st.data.project.unityVersion} scene=${st.data.scene.name} playMode=${st.data.editor.playMode} compiling=${st.data.editor.isCompiling} canOperate=${st.data.canOperate} sceneDirty=${st.data.scene.isDirty}`);
    if (!st.data.canOperate) { console.error('    ⚠ 编辑器不可操作'); aborted = true; }
  }

  console.log('\n== C. 写操作闭环（临时 additive 场景，零污染） ==');
  let objId = 0, compId = 0, testSceneOpen = false;
  if (!aborted) {
    const ts = env((await client.callTool('get_editor_state', {})).envelope);
    const baseDirty = ts && ts.data.scene ? ts.data.scene.isDirty : null;

    // 打开临时场景（桥内部工具，Additive + 丢弃）
    const open = await client.callTool('__test_scene', {});
    const openEnv = open.envelope ? env(open.envelope) : null;
    ok('__test_scene 打开临时场景', openEnv && openEnv.success);
    if (openEnv && openEnv.success) testSceneOpen = true;

    const objName = '__AI_SMOKE_' + Date.now().toString(36);
    const c = env((await client.callTool('create_gameobject', { name: objName, position: [1, 2, 3] })).envelope);
    ok('create_gameobject 成功（instanceId≠0）', c && c.success && typeof c.data.instanceId === 'number' && c.data.instanceId !== 0);
    if (c && c.success) {
      objId = c.data.instanceId;
      const a = env((await client.callTool('add_component', { instanceId: objId, componentType: 'UnityEngine.BoxCollider' })).envelope);
      ok('add_component(BoxCollider) 成功', a && a.success && a.data.componentInstanceId !== 0);
      compId = a && a.success ? a.data.componentInstanceId : 0;

      const s = env((await client.callTool('set_serialized_property', {
        instanceId: objId, componentInstanceId: compId, propertyPath: 'm_Size', value: [1, 2, 3],
      })).envelope);
      ok('set_serialized_property(m_Size=[1,2,3]) 成功', s && s.success);
      const after = s && s.verification && s.verification.valueAfter;
      ok('字段回读验证 [1,2,3]', Array.isArray(after) && Math.abs(after[0] - 1) < 1e-6 && Math.abs(after[2] - 3) < 1e-6);

      const insp = env((await client.callTool('inspect_gameobject', { instanceId: objId })).envelope);
      ok('inspect 验证对象+BoxCollider', insp && insp.success && insp.data.name === objName &&
        JSON.stringify(insp.data.components || []).includes('UnityEngine.BoxCollider'));

      // 安全 Undo：每个写工具 = 一个 AI 组（create/add/set 共 3 组）。逐组撤销直到对象消失
      let undoneGroups = 0;
      for (let i = 0; i < 5; i++) {
        const exists = env((await client.callTool('get_scene_hierarchy', { query: objName })).envelope);
        if (exists && exists.success && exists.data.total === 0) break;
        const u = env((await client.callTool('undo', { steps: 1 })).envelope);
        if (!u || !u.success) break;
        undoneGroups++;
      }
      ok(`undo 按 AI 组撤销（${undoneGroups} 组）后对象消失`, undoneGroups >= 3);
      const h2 = env((await client.callTool('get_scene_hierarchy', { query: objName })).envelope);
      ok('Undo 后测试对象消失（临时场景）', h2 && h2.success && h2.data.total === 0);

      // 无 AI 组可撤时 undo 必须拒绝（保护用户操作）
      const u2 = env((await client.callTool('undo', { steps: 1 })).envelope);
      ok('无可撤 AI 组时 undo 拒绝（不触碰用户操作）', u2 && u2.success === false,
        JSON.stringify(u2 && u2.error && u2.error.code));
    }

    // 关闭并丢弃临时场景（若中途失败也要执行）
    const close = await client.callTool('__close_test_scene', {});
    const closeEnv = close.envelope ? env(close.envelope) : null;
    testSceneOpen = false;
    ok('临时场景关闭并丢弃', closeEnv && closeEnv.success);

    // 零污染断言：活动场景脏状态不得因本轮 smoke 改变
    const ts2 = env((await client.callTool('get_editor_state', {})).envelope);
    ok('零污染：活动场景 dirty 状态未变', ts2 && ts2.data && ts2.data.scene.isDirty === baseDirty,
      `before=${baseDirty} after=${ts2 && ts2.data.scene.isDirty}`);
  } else if (testSceneOpen) {
    await client.callTool('__close_test_scene', {});
  }

  console.log('\n== D. 服务端参数 Schema 强制（攻击面） ==');
  if (!aborted) {
    const cases = [
      ['capture_view 非法枚举 view', 'capture_view', { view: 'bogus' }],
      ['inspect_gameobject 类型错误+未声明字段', 'inspect_gameobject', { instanceId: 'bad', extra: 1 }],
      ['remove_component 未声明字段', 'remove_component', { instanceId: 1, componentType: 'X', extra: 1 }],
      ['get_scene_hierarchy pageSize 越界', 'get_scene_hierarchy', { pageSize: 99999 }],
      ['get_editor_state 未声明字段', 'get_editor_state', { hack: 1 }],
      ['create_gameobject 缺 name', 'create_gameobject', { position: [0, 0, 0] }],
      ['modify_gameobject 缺 changes', 'modify_gameobject', { instanceId: 1 }],
    ];
    for (const [label, tool, args] of cases) {
      const r = env((await client.callTool(tool, args)).envelope);
      ok(`${label} → invalid_argument`, r && r.success === false && r.error && r.error.code === 'invalid_argument',
        JSON.stringify(r && r.error));
    }
  }

  console.log('\n== E. 权限契约 ==');
  if (!aborted) {
    const noConfirm = env((await client.callTool('save_scene', {})).envelope);
    ok('save_scene 无 confirm=true 被拒绝', noConfirm && noConfirm.success === false && noConfirm.error && noConfirm.error.code === 'invalid_argument');
    const notFound = env((await client.callTool('inspect_gameobject', { instanceId: 987654321 })).envelope);
    ok('不存在对象 → not_found（结构化）', notFound && notFound.success === false && notFound.error && notFound.error.code === 'not_found');
  }

  console.log('\n== F. 编译状态 ==');
  if (!aborted) {
    const cs = env((await client.callTool('get_compilation_state', {})).envelope);
    ok('get_compilation_state 返回', cs && cs.success && typeof cs.data.isCompiling === 'boolean');
    if (cs && cs.success) console.log(`    isCompiling=${cs.data.isCompiling} lastSucceeded=${cs.data.lastSucceeded}`);
  }

  const elapsed = ((Date.now() - t0) / 1000).toFixed(1);
  console.log(`\n===== 结果：行为断言通过 ${okCount} 项，失败 ${failures} 项${aborted ? '（已中止）' : ''}（耗时 ${elapsed}s）=====`);
  client.close();
  process.exit(failures > 0 ? 1 : 0);
})().catch((e) => {
  console.error('\n[smoke] 致命错误:', e.message);
  process.exit(2);
});
