'use strict';
// 确定性重测：改文件 → refresh_assets → 轮询 → 控制台诊断
const fs = require('fs');
const path = require('path');
const { UnityBridge } = require('../src/bridge');
const sleep = (ms) => new Promise(r => setTimeout(r, ms));

const FILE = '<unity-project>/Assets/Editor/AiTools/Core/CompilationTracker.cs';

(async () => {
  const bridge = new UnityBridge({ requestTimeoutMs: 120000 });

  // 0. 触碰文件（追加注释行）；恢复写入 finally —— 任何异常/成功路径都还原原始字节
  const originalBytes = fs.readFileSync(FILE);
  let text = fs.readFileSync(FILE, 'utf8');
  if (!text.endsWith('\n')) text += '\n';
  fs.writeFileSync(FILE, text + `// test-touch ${new Date().toISOString()}\n`, 'utf8');
  console.log('0) file touched (will restore bytes in finally)');

  try {
    console.log('1) refresh_assets ...');
    const rf = await bridge.call('refresh_assets', {});
    console.log('   ', JSON.stringify({ success: rf.success, isCompiling: rf.data && rf.data.isCompiling, newAssets: rf.data && rf.data.newAssets }));

    console.log('2) poll ...');
    let last = null;
    for (let i = 0; i < 100; i++) {
      try {
        const st = await bridge.call('get_compilation_state', {});
        last = st.data;
        if (last && last.isCompiling === false && last.hasResult) break;
      } catch (e) { process.stdout.write('(reloading) '); }
      await sleep(2500);
    }
    if (!last || !last.hasResult) { console.error('\nFAIL: no compile result'); process.exit(1); }
    console.log('3) compile state:', JSON.stringify(last));

    // 3. 诊断：刚结束的编译是否有错误
    const con = await bridge.call('read_console', { severity: 'error', pageSize: 30 });
    const items = (con.data && con.data.items) || [];
    console.log('4) console errors:', con.data && con.data.counts, JSON.stringify(items.slice(0, 5).map(x => ({ m: (x.message || '').slice(0, 120), f: x.file, l: x.line }))));

    if (last.lastSucceeded !== true) console.log('💡 lastSucceeded=false，但工具可用性检查：');
    const disc = await bridge.discover();
    console.log('   tools online =', disc.length);

    console.log(last.lastSucceeded === true ? 'VERIFY: OK (succeeded=true)' : 'VERIFY: lastSucceeded still false');
  } finally {
    // 恢复原始字节（时间戳行移除）—— 无论成功、失败、异常都执行
    fs.writeFileSync(FILE, originalBytes);
    const restored = fs.readFileSync(FILE);
    console.log('   file restored:', Buffer.compare(restored, originalBytes) === 0 ? 'byte-identical' : 'DIFFER!');
  }
  bridge.close();
})().catch(e => { console.error('FAIL:', e.message); process.exit(1); });
