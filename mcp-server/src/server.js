#!/usr/bin/env node
'use strict';
/**
 * MCP stdio Server（零第三方依赖，符合 MCP JSON-RPC stdio 传输规范）。
 * AI 客户端（DSH / Claude Code / Cursor 等）通过 stdin/stdout 连接本进程；
 * 本进程通过 127.0.0.1:8765 桥调用 Unity 编辑器插件，工具均在 Unity 主线程执行。
 */
const readline = require('readline');
const catalog = require('./catalog');
const { validate } = require('./validate');
const { UnityBridge } = require('./bridge');

const SERVER_INFO = { name: 'unity-ai-tools', version: '1.0.0' };
const SUPPORTED_PROTOCOLS = ['2024-11-05', '2025-03-26', '2025-06-18'];
const LATEST_PROTOCOL = '2025-06-18';

const bridge = new UnityBridge();
const toolsByName = new Map(catalog.map(t => [t.name, t]));
// 桥内部工具：不出现在 tools/list（不属于 AI 目录），但允许 call 透传，
// 供验收脚本在隔离的临时场景中执行闭环。
const INTERNAL_TOOLS = new Set(['__test_scene', '__close_test_scene', '__run_self_tests']);

function log(...args) {
  // stderr：调试日志，不得污染 stdio 协议通道
  console.error('[unity-ai-mcp]', ...args);
}

let initialized = false;

function send(obj) {
  process.stdout.write(JSON.stringify(obj) + '\n');
}

function sendResult(id, result) {
  send({ jsonrpc: '2.0', id, result });
}

function sendError(id, code, message, data) {
  const err = { code, message };
  if (data !== undefined) err.data = data;
  send({ jsonrpc: '2.0', id, error: err });
}

async function handleRequest(msg) {
  const id = msg.id;
  const method = msg.method;

  if (method === 'initialize') {
    const clientVer = (msg.params && msg.params.protocolVersion) || '';
    const protocolVersion = SUPPORTED_PROTOCOLS.includes(clientVer) ? clientVer : LATEST_PROTOCOL;
    initialized = true; // 宽松处理：允许客户端在 initialized 通知前就发起请求
    sendResult(id, {
      protocolVersion,
      capabilities: { tools: { listChanged: false } },
      serverInfo: SERVER_INFO,
    });
    log('initialize ok, protocol=', protocolVersion);
    return;
  }

  if (!initialized) {
    // 规范：initialize 之前的其他请求应拒绝
    sendError(id, -32002, 'Server not initialized');
    return;
  }

  switch (method) {
    case 'tools/list': {
      sendResult(id, {
        tools: catalog.map(t => ({
          name: t.name,
          description: t.description,
          inputSchema: t.inputSchema,
        })),
      });
      break;
    }
    case 'tools/call': {
      const name = msg.params && msg.params.name;
      const args = (msg.params && msg.params.arguments) || {};
      const tool = toolsByName.get(name) || (INTERNAL_TOOLS.has(name) ? { name, inputSchema: {} } : undefined);
      if (!tool) {
        sendError(id, -32602, `未知工具：${name}`, { available: catalog.map(t => t.name) });
        break;
      }
      // 服务端强制参数校验（严格 JSON Schema），非法参数直接结构化拒绝
      const schemaError = validate(tool.inputSchema || {}, args);
      if (schemaError) {
        const envelope = {
          success: false,
          data: {},
          error: { code: 'invalid_argument', message: `参数校验失败：${schemaError}` },
          warnings: [],
          verification: {},
        };
        sendResult(id, {
          content: [{ type: 'text', text: JSON.stringify(envelope, null, 2) }],
          isError: true,
        });
        break;
      }
      try {
        const envelope = await bridge.call(name, args);
        sendResult(id, {
          content: [{ type: 'text', text: JSON.stringify(envelope, null, 2) }],
          isError: !envelope.success,
        });
      } catch (err) {
        // 桥不可达/超时 —— 作为工具执行失败返回（结构化信封）
        const envelope = {
          success: false,
          data: {},
          error: {
            code: err.code === 'timeout' ? 'timeout' : 'internal_error',
            message: err.message || String(err),
          },
          warnings: [{ hint: '请确认 Unity 编辑器已打开、插件已编译、桥端口 8765 未冲突' }],
          verification: {},
        };
        sendResult(id, {
          content: [{ type: 'text', text: JSON.stringify(envelope, null, 2) }],
          isError: true,
        });
      }
      break;
    }
    case 'ping': {
      sendResult(id, {});
      break;
    }
    default: {
      sendError(id, -32601, `未知方法：${method}`);
    }
  }
}

const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });

rl.on('line', (line) => {
  line = line.trim();
  if (!line) return;
  let msg;
  try {
    msg = JSON.parse(line);
  } catch {
    // 无法解析：有 id 则回错
    try {
      const idMatch = line.match(/"id"\s*:\s*("?[^,"}]+"?)/);
      const id = idMatch ? JSON.parse(idMatch[1]) : null;
      if (id !== null && id !== undefined) sendError(id, -32700, 'Parse error');
    } catch { /* 静默 */ }
    return;
  }

  if (!msg || typeof msg !== 'object' || msg.jsonrpc !== '2.0') return;

  if (msg.method === 'notifications/initialized') {
    initialized = true;
    return; // 通知不回复
  }
  if (msg.method && msg.id === undefined) {
    return; // 其他通知不回复
  }

  // 每个请求在初始化握手后即可处理；tools/call 异步排队
  handleRequest(msg).catch((err) => {
    log('handler error', err);
    if (msg.id !== undefined) sendError(msg.id, -32603, err.message);
  });
});

// 先完成握手语义：initialize 前 tools/list 会被拒；收到 initialize 后允许
process.stdin.on('end', () => { bridge.close(); process.exit(0); });
process.on('SIGTERM', () => { bridge.close(); process.exit(0); });
process.on('SIGINT', () => { bridge.close(); process.exit(0); });

log('unity-ai-mcp server started');
