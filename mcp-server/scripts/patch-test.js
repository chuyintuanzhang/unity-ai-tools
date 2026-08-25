'use strict';
// apply_text_patch 真实测试：scratch 一律用 .txt（不被 Unity 编译/脚本系统导入），
// 测试结束无论成败都清理；不向 Assets 写入任何 .cs。
const fs = require('fs');
const path = require('path');
const { UnityBridge } = require('../src/bridge');

const SCRATCH = 'Assets/Editor/AiTools/_patch_test.txt';
const CRLF_SCRATCH = 'Assets/Editor/AiTools/_patch_crlf_test.txt';
const projRoot = '<unity-project>';

function cleanup(...rels) {
  for (const r of rels) {
    const abs = path.join(projRoot, r.replace(/\//g, path.sep));
    try { if (fs.existsSync(abs)) fs.unlinkSync(abs); } catch { }
    try { if (fs.existsSync(abs + '.meta')) fs.unlinkSync(abs + '.meta'); } catch { }
  }
}

(async () => {
  const bridge = new UnityBridge();
  const abs = path.join(projRoot, SCRATCH.replace(/\//g, path.sep));

  // 0. 建 scratch 文本文件
  fs.writeFileSync(abs, 'alpha\nbeta\ngamma\n', 'utf8');

  // 1. 应用补丁（改装第二行 + 追加一行）
  const patch = [
    '--- a/_patch_test.txt',
    '+++ b/_patch_test.txt',
    '@@ -1,3 +1,4 @@',
    ' alpha',
    '-beta',
    '+BETA',
    ' gamma',
    '+delta',
  ].join('\n');
  const r = await bridge.call('apply_text_patch', { path: SCRATCH, patch });
  console.log('PATCH RESULT:', JSON.stringify({ success: r.success, error: r.error, data: r.data, verification: r.verification }, null, 2));
  if (!r.success) throw new Error('patch failed');

  // 2. 磁盘校验
  const after = fs.readFileSync(abs, 'utf8');
  console.log('CONTENT:', JSON.stringify(after));
  if (after !== 'alpha\nBETA\ngamma\ndelta\n') throw new Error('content mismatch');

  // 3. dryRun 不写入
  const badPatch = '@@ -1,4 +1,4 @@\n alpha\n-BETA\n+XXX\n gamma\n delta\n';
  const dry = await bridge.call('apply_text_patch', { path: SCRATCH, patch: badPatch, dryRun: true });
  console.log('DRY:', JSON.stringify({ success: dry.success }));
  if (!dry.success || fs.readFileSync(abs, 'utf8') !== 'alpha\nBETA\ngamma\ndelta\n') throw new Error('dryRun changed file');

  // 4. 越界路径拒绝
  const evil = await bridge.call('apply_text_patch', { path: 'ProjectSettings/ProjectVersion.txt', patch: badPatch });
  console.log('FORBIDDEN:', JSON.stringify({ success: evil.success, code: evil.error && evil.error.code }));
  if (evil.success !== false) throw new Error('should be forbidden');

  // 5. CRLF + BOM 保留测试（.txt 即可验证行尾/BOM 语义，避免被脚本编译系统导入）
  const crlfAbs = path.join(projRoot, CRLF_SCRATCH.replace(/\//g, path.sep));
  const originalCrlf = '\uFEFF// test file\r\nint a = 1;\r\nint b = 2;\r\n';
  fs.writeFileSync(crlfAbs, originalCrlf, 'utf8');
  const crlfPatch = '@@ -2,2 +2,2 @@\n int a = 1;\n-int b = 2;\n+int b = 3;\n';
  const r2 = await bridge.call('apply_text_patch', { path: CRLF_SCRATCH, patch: crlfPatch });
  console.log('CRLF PATCH:', JSON.stringify({ success: r2.success, data: r2.data, error: r2.error }));
  if (!r2.success) throw new Error('crlf patch failed');
  const afterBytes = fs.readFileSync(crlfAbs);
  const bomOk = afterBytes[0] === 0xEF && afterBytes[1] === 0xBB && afterBytes[2] === 0xBF;
  const hasCrlf = afterBytes.includes(Buffer.from('\r\n'));
  const content = afterBytes.toString('utf8').replace(/^\uFEFF/, '');
  console.log('   BOM:', bomOk, 'CRLF:', hasCrlf, 'content:', JSON.stringify(content));
  if (!bomOk) throw new Error('BOM lost');
  if (!hasCrlf || content.indexOf('int b = 3;') < 0) throw new Error('CRLF/line changed');

  // 6. 清理（无论后续什么结果，finally 兜底）
  cleanup(SCRATCH, CRLF_SCRATCH);
  bridge.close();
  console.log('PATCH TEST: ALL OK');
})().catch(e => {
  cleanup(SCRATCH, CRLF_SCRATCH);
  console.error('PATCH TEST FAIL:', e.message);
  process.exit(1);
});
