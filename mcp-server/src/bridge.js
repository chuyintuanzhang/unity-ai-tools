'use strict';
/**
 * Unity 插件本地桥客户端（TCP 127.0.0.1:<port>，换行分隔 JSON）。
 * 内部协议：请求 {"id","tool","params"} → 响应 {"id","result":{envelope}} 或 {"id","error":{code,message}}。
 */
const net = require('net');
const fs = require('fs');
const os = require('os');
const path = require('path');

const DEFAULT_PORT = 8765;
const DEFAULT_HOST = '127.0.0.1';

function readStatusPort() {
  try {
    const dir = process.env.UNITY_AI_TOOLS_STATUS_DIR ||
      path.join(os.homedir(), '.unity-ai-tools');
    const file = path.join(dir, 'unity-ai-tools-status.json');
    if (!fs.existsSync(file)) return null;
    const j = JSON.parse(fs.readFileSync(file, 'utf8'));
    if (j && Number.isInteger(j.port) && j.port > 0) return j.port;
  } catch { /* ignore */ }
  return null;
}

class UnityBridge {
  constructor(opts = {}) {
    this.host = opts.host || DEFAULT_HOST;
    this.port = opts.port || Number(process.env.UNITY_AI_TOOLS_PORT) || readStatusPort() || DEFAULT_PORT;
    this.requestTimeoutMs = opts.requestTimeoutMs || 45000;
    this.socket = null;
    this.buffer = '';
    this.queue = new Map();          // id -> {resolve, reject, timer}
    this.seq = 0;
    this.connected = false;
    this._connecting = null;
  }

  _ensureConnected() {
    if (this.connected && this.socket) return Promise.resolve();
    if (this._connecting) return this._connecting.promise;
    let resolveP;
    let rejectP;
    this._connecting = {
      promise: new Promise((res, rej) => { resolveP = res; rejectP = rej; }),
      reject: (err) => { try { rejectP(err); } catch { } },
    };
    const sock = net.createConnection({ host: this.host, port: this.port }, () => {
      this.socket = sock;
      this.connected = true;
      this._connecting = null;
      resolveP();
    });
    sock.setNoDelay(true);
    sock.on('data', (chunk) => this._onData(chunk));
    sock.on('error', (err) => {
      this._failAll(`桥连接错误: ${err.message}`);
      this.connected = false;
      if (this._connecting) {
        const c = this._connecting;
        this._connecting = null;
        c.reject(err);
      }
    });
    sock.on('close', () => {
      this._failAll('桥连接已关闭');
      this.connected = false;
    });
    sock.setTimeout(0); // 无整体超时；请求级别超时用 requestTimeoutMs
    return this._connecting.promise;
  }

  _onData(chunk) {
    this.buffer += chunk.toString('utf8');
    let idx;
    while ((idx = this.buffer.indexOf('\n')) >= 0) {
      const line = this.buffer.slice(0, idx).trim();
      this.buffer = this.buffer.slice(idx + 1);
      if (!line) continue;
      let msg;
      try { msg = JSON.parse(line); } catch { continue; }
      if (msg.welcome) continue;             // 握手行
      if (msg.id != null && this.queue.has(String(msg.id))) {
        const { resolve, reject, timer } = this.queue.get(String(msg.id));
        this.queue.delete(String(msg.id));
        if (timer) clearTimeout(timer);
        if (msg.error) reject(Object.assign(new Error(msg.error.message || 'bridge error'), { code: msg.error.code }));
        else resolve(msg.result);
      }
    }
  }

  _failAll(reason) {
    for (const [, v] of this.queue) {
      if (v.timer) clearTimeout(v.timer);
      v.reject(new Error(reason));
    }
    this.queue.clear();
  }

  /**
   * 调用工具，返回 {success, data, error, warnings, verification} 信封。
   * 连接失败会抛出 {code:'bridge_unreachable'}。
   */
  async call(tool, params = {}) {
    for (let attempt = 0; attempt < 2; attempt++) {
      try {
        await this._ensureConnected();
        const id = 'r' + (++this.seq);
        // 先登记回调再写入，防止本地环回响应先于登记到达
        const pending = new Promise((resolve, reject) => {
          const timer = setTimeout(() => {
            this.queue.delete(id);
            reject(Object.assign(new Error(`桥请求超时（${this.requestTimeoutMs}ms）tool=${tool}`), { code: 'timeout' }));
          }, this.requestTimeoutMs);
          this.queue.set(id, { resolve, reject, timer });
        });
        await this._writeLine({ id, tool, params });
        return await pending;
      } catch (err) {
        // 断开类错误重连一次
        if (err && (err.code === 'bridge_unreachable' || /连接|closed/i.test(err.message || '')) && attempt === 0) {
          this.connected = false;
          try { this.socket && this.socket.destroy(); } catch { }
          continue;
        }
        throw err;
      }
    }
  }

  async _writeLine(obj) {
    if (!this.socket || !this.connected) throw Object.assign(new Error('桥未连接'), { code: 'bridge_unreachable' });
    const line = JSON.stringify(obj);
    await new Promise((resolve, reject) => {
      this.socket.write(line + '\n', (err) => err ? reject(err) : resolve());
    });
  }

  /** 连通性探测：优先 __ping；失败则返回错误详情。 */
  async ping() {
    try {
      const r = await this.call('__ping', {});
      return { ok: true, data: r.data };
    } catch (err) {
      return { ok: false, error: err.message, hint: '请确认 Unity 编辑器已打开且 AiTools 插件编译成功。' };
    }
  }

  /** 列出 Unity 侧已注册工具（用于一致性校验）。 */
  async discover() {
    const r = await this.call('__discover', {});
    return r.data ? r.data.tools : [];
  }

  close() {
    this._failAll('bridge closed');
    try { this.socket && this.socket.destroy(); } catch { }
    this.connected = false;
  }
}

module.exports = { UnityBridge, DEFAULT_PORT, readStatusPort };
