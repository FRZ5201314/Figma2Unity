import crypto from "node:crypto";
import { sourceId } from "./ids.js";
import fs from "node:fs";
import http from "node:http";
import path from "node:path";

import {
  ensureDataDir,
  getDataDir,
  loadOrCreateToken,
  removeBridgeInfo,
  writeBridgeInfo,
} from "./pairing.js";

const DEFAULT_PORT = 45813;
const MAX_BODY_BYTES = Number(process.env.FIGMA2UNITY_MAX_BODY_MB || 256) * 1024 * 1024;
// 两端每 25 秒轮询。Unity 构建期间阻塞主线程，未完成的任务仍保留连接。
const CLIENT_STALE_MS = 75000;

const CORS_HEADERS = {
  "Access-Control-Allow-Methods": "GET,POST,OPTIONS",
  "Access-Control-Allow-Headers": "Content-Type, Authorization",
  "Access-Control-Allow-Private-Network": "true",
};

/** 把字符串压成安全的文件名，避免桥写盘时被节点名里的特殊字符影响。 */
function safeFile(value, fallback = "item") {
  const text = String(value || fallback)
    .replace(/[\\/:*?"<>|\r\n\t]/g, "_")
    .replace(/\s+/g, " ")
    .trim();
  return (text || fallback).slice(0, 96);
}

function sendJson(res, status, payload) {
  if (res.writableEnded) {
    return;
  }

  const body = payload === undefined ? "" : JSON.stringify(payload);
  res.writeHead(status, {
    ...CORS_HEADERS,
    "Content-Type": "application/json; charset=utf-8",
    "Content-Length": Buffer.byteLength(body),
  });
  res.end(body);
}

function sendNoContent(res) {
  if (res.writableEnded) {
    return;
  }

  res.writeHead(204, CORS_HEADERS);
  res.end();
}

function readJson(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    req.on("data", (chunk) => {
      size += chunk.length;
      if (size > MAX_BODY_BYTES) {
        reject(new Error(`Request body exceeds ${Math.round(MAX_BODY_BYTES / 1024 / 1024)} MB.`));
        req.destroy();
        return;
      }

      chunks.push(chunk);
    });
    req.on("end", () => {
      if (chunks.length === 0) {
        resolve({});
        return;
      }

      try {
        resolve(JSON.parse(Buffer.concat(chunks).toString("utf8")));
      } catch (error) {
        reject(new Error(`Invalid JSON: ${error.message}`));
      }
    });
    req.on("error", reject);
  });
}

function authToken(req, url, body) {
  const header = req.headers.authorization || "";
  if (header.startsWith("Bearer ")) {
    return header.slice("Bearer ".length).trim();
  }

  return String(url.searchParams.get("token") || (body && body.token) || "");
}

/**
 * 本地桥：唯一监听方。Figma 插件和 Unity Editor 都主动连入，
 * 因此 Unity 域重载、Figma 插件重开都只需要重连，不涉及端口重新绑定。
 */
export class Bridge {
  constructor(options = {}) {
    this.legacy = !!options.legacy;
    this.version = options.version || "0.1.0";
    this.build = process.env.FIGMA2UNITY_MANAGED_BUILD || "";
    // 注意 port=0 是合法值（由系统分配），不能用 || 直接回退到默认端口。
    const configuredPort = options.port !== undefined
      ? options.port
      : process.env.FIGMA2UNITY_BRIDGE_PORT;
    this.port = configuredPort === undefined || configuredPort === ""
      ? DEFAULT_PORT
      : Number(configuredPort);
    this.token = options.token;
    this.startedAt = new Date().toISOString();
    this.dataDir = ensureDataDir();
    this.screenshotDir = path.join(this.dataDir, "screenshots");
    this.defaultOutboxDir = path.join(this.dataDir, "outbox");
    this.pluginClients = new Map();
    this.unityClients = new Map();
    this.pending = new Map();
    this.jobs = new Map();
    this.server = null;
    this.cleanupTimer = null;
  }

  async start(ipc) {
    this.server = http.createServer((req, res) => {
      this.handleRequest(req, res).catch((error) => {
        sendJson(res, 500, { ok: false, error: error.message || String(error) });
      });
    });

    await new Promise((resolve, reject) => {
      const onError = (error) => {
        this.server.off("listening", onListening);
        reject(error);
      };
      const onListening = () => {
        this.server.off("error", onError);
        resolve();
      };
      this.server.once("error", onError);
      this.server.once("listening", onListening);
      this.server.listen(this.port, "127.0.0.1");
    });

    const address = this.server.address();
    if (address && typeof address === "object" && address.port) {
      // 传入 0 时由系统分配端口；测试和自定义端口场景都能拿到真实监听端口。
      this.port = address.port;
    }

    // 抢到监听端口的进程才有权创建凭据或发布连接信息。
    this.token ||= loadOrCreateToken();
    const bridgeInfo = {
      ipc,
      port: this.port,
      token: this.token,
      pid: process.pid,
      version: this.version,
      startedAt: this.startedAt,
    };
    const infoPath = writeBridgeInfo(bridgeInfo);
    this.cleanupTimer = setInterval(() => this.cleanupStaleClients(), 60 * 1000);
    this.cleanupTimer.unref();
    return { ...bridgeInfo, infoPath };
  }

  stop() {
    if (this.cleanupTimer) {
      clearInterval(this.cleanupTimer);
      this.cleanupTimer = null;
    }

    for (const pending of this.pending.values()) {
      clearTimeout(pending.timer);
      pending.reject(new Error("Bridge stopped."));
    }
    this.pending.clear();

    for (const client of [...this.pluginClients.values(), ...this.unityClients.values()]) {
      if (client.waiter) {
        clearTimeout(client.waiter.timer);
        sendNoContent(client.waiter.res);
        client.waiter = null;
      }
    }

    if (this.server) {
      this.server.close();
      // 关闭 keep-alive 连接，避免测试或快速重启时端口被旧连接占用。
      if (typeof this.server.closeAllConnections === "function") {
        this.server.closeAllConnections();
      }
      this.server = null;
    }

    removeBridgeInfo(this.startedAt);
  }

  async handleRequest(req, res) {
    const url = new URL(req.url || "/", `http://${req.headers.host || "127.0.0.1"}`);
    // 回显 Origin 比固定 * 更容易通过 Chrome 的 Private Network Access 预检。
    res.setHeader("Access-Control-Allow-Origin", req.headers.origin || "*");
    res.setHeader("Vary", "Origin");

    if (req.method === "OPTIONS") {
      sendNoContent(res);
      return;
    }

    if (req.method === "GET" && url.pathname === "/health") {
      sendJson(res, 200, { ok: true, service: "figma2unity-mcp", version: this.version, port: this.port });
      return;
    }

    const body = req.method === "POST" ? await readJson(req) : null;
    const token = authToken(req, url, body);
    if (!this.isValidToken(token)) {
      sendJson(res, 401, { ok: false, error: "Invalid bridge token." });
      return;
    }

    if (req.method === "GET" && url.pathname === "/status") {
      const summary = url.searchParams.get("summary") === "1";
      const status = this.getStatus({ includeToken: !summary && url.searchParams.get("includeToken") === "1" });
      if (summary) { delete status.jobs; delete status.pairing; }
      sendJson(res, 200, status);
      return;
    }

    if (!this.legacy && url.pathname.startsWith("/plugin/")) {
      sendJson(res, 404, {ok:false, error:"Use the standalone FigmaBridge service."});
      return;
    }

    if (req.method === "POST" && url.pathname === "/plugin/register") {
      const client = this.registerPlugin(body || {});
      sendJson(res, 200, { ok: true, clientId: client.id, port: this.port });
      return;
    }

    if (req.method === "POST" && url.pathname === "/plugin/disconnect") {
      const client = this.pluginClients.get(body.clientId);
      if (client && !this.hasPendingCommand(client)) {
        if (client.waiter) {
          clearTimeout(client.waiter.timer);
          sendNoContent(client.waiter.res);
        }
        this.pluginClients.delete(client.id);
      }
      sendJson(res, 200, { ok:true });
      return;
    }

    if (req.method === "POST" && url.pathname === "/plugin/info") {
      this.updatePluginInfo(body || {});
      sendJson(res, 200, { ok: true });
      return;
    }

    if (req.method === "GET" && url.pathname === "/plugin/poll") {
      const clientId = url.searchParams.get("clientId") || "";
      const waitMs = Math.max(1000, Math.min(30000, Number(url.searchParams.get("wait") || 25000)));
      this.pollPlugin(clientId, res, waitMs);
      return;
    }

    if (req.method === "POST" && url.pathname === "/plugin/result") {
      this.handleResult("plugin", body || {});
      sendJson(res, 200, { ok: true });
      return;
    }

    if (req.method === "POST" && url.pathname === "/plugin/progress") {
      this.handleProgress("plugin", body || {});
      sendJson(res, 200, { ok: true });
      return;
    }

    if (req.method === "POST" && url.pathname === "/unity/register") {
      const client = this.registerUnity(body || {});
      sendJson(res, 200, { ok: true, projectPath: client.id, port: this.port });
      return;
    }

    if (req.method === "GET" && url.pathname === "/unity/poll") {
      const projectPath = url.searchParams.get("projectPath") || "";
      const waitMs = Math.max(1000, Math.min(30000, Number(url.searchParams.get("wait") || 25000)));
      this.pollUnity(projectPath, res, waitMs);
      return;
    }

    if (req.method === "POST" && url.pathname === "/unity/result") {
      this.handleResult("unity", body || {});
      sendJson(res, 200, { ok: true });
      return;
    }

    if (req.method === "POST" && url.pathname === "/unity/progress") {
      this.handleProgress("unity", body || {});
      sendJson(res, 200, { ok: true });
      return;
    }

    sendJson(res, 404, { ok: false, error: `Unknown route: ${req.method} ${url.pathname}` });
  }

  isValidToken(token) {
    if (!token || !this.token || token.length !== this.token.length) {
      return false;
    }

    try {
      return crypto.timingSafeEqual(Buffer.from(token), Buffer.from(this.token));
    } catch {
      return false;
    }
  }

  registerPlugin(body) {
    const clientId = String(body.clientId || crypto.randomUUID());
    const existing = this.pluginClients.get(clientId);
    if (existing) {
      existing.closedPoll = null;
      existing.fileKey = body.fileKey || existing.fileKey || "";
      existing.fileName = body.fileName || existing.fileName || "";
      existing.pluginVersion = body.pluginVersion || existing.pluginVersion || "";
      existing.lastSeen = Date.now();
      return existing;
    }

    const client = {
      kind: "plugin",
      id: clientId,
      fileKey: body.fileKey || "",
      fileName: body.fileName || "",
      pluginVersion: body.pluginVersion || "",
      lastSeen: Date.now(),
      queue: [],
      waiter: null,
      lock: Promise.resolve(),
    };
    this.pluginClients.set(clientId, client);
    return client;
  }

  updatePluginInfo(body) {
    const client = this.pluginClients.get(String(body.clientId || ""));
    if (!client) {
      return;
    }

    client.fileKey = body.fileKey || client.fileKey || "";
    client.fileName = body.fileName || client.fileName || "";
    client.lastSeen = Date.now();
  }

  registerUnity(body) {
    if (!body.projectPath) {
      throw new Error("Unity registration is missing a valid projectPath.");
    }

    const projectPath = path.resolve(String(body.projectPath));
    if (projectPath === path.parse(projectPath).root) {
      throw new Error("Unity registration is missing a valid projectPath.");
    }

    const existing = this.unityClients.get(projectPath);
    if (existing) {
      existing.projectName = body.projectName || existing.projectName || "";
      existing.unityVersion = body.unityVersion || existing.unityVersion || "";
      existing.lastSeen = Date.now();
      return existing;
    }

    const client = {
      kind: "unity",
      id: projectPath,
      projectName: body.projectName || "",
      unityVersion: body.unityVersion || "",
      lastSeen: Date.now(),
      queue: [],
      waiter: null,
      lock: Promise.resolve(),
    };
    this.unityClients.set(projectPath, client);
    return client;
  }

  pollPlugin(clientId, res, waitMs) {
    const client = this.pluginClients.get(clientId);
    if (!client) {
      sendJson(res, 404, { ok: false, error: "Unknown Figma plugin client. Reconnect the plugin." });
      return;
    }

    client.lastSeen = Date.now();
    client.closedPoll = null;
    this.deliverOrWait(client, res, waitMs);
  }

  pollUnity(projectPath, res, waitMs) {
    const client = this.unityClients.get(path.resolve(projectPath));
    if (!client) {
      sendJson(res, 404, { ok: false, error: "Unknown Unity client. Reconnect the editor bridge." });
      return;
    }

    client.lastSeen = Date.now();
    this.deliverOrWait(client, res, waitMs);
  }

  markDelivered(requestId) {
    const pending = this.pending.get(String(requestId || ""));
    if (pending) {
      pending.delivered = true;
    }
  }

  deliverOrWait(client, res, waitMs) {
    const queued = client.queue.shift();
    if (queued) {
      // 同一客户端只保留一个长轮询；旧请求先结束，避免重连后出现两个等待者。
      if (client.waiter) {
        clearTimeout(client.waiter.timer);
        sendNoContent(client.waiter.res);
        client.waiter = null;
      }
      this.markDelivered(queued.requestId);
      sendJson(res, 200, { command: queued });
      return;
    }

    if (client.waiter) {
      clearTimeout(client.waiter.timer);
      sendNoContent(client.waiter.res);
    }

    const timer = setTimeout(() => {
      client.waiter = null;
      sendNoContent(res);
    }, waitMs);
    client.waiter = { res, timer };
    // 插件重开或 Editor 退出会提前关闭请求。旧请求不能清掉重连后的等待者。
    res.once("close", () => {
      if (client.waiter?.res !== res) return;
      clearTimeout(timer);
      client.waiter = null;
      // 未正常响应的轮询多为关闭窗口。短暂保留重连机会，不把旧窗口长期当成副本。
      if (client.kind === "plugin" && !res.writableEnded) {
        const closed = client.closedPoll = {};
        setTimeout(() => {
          if (client.closedPoll === closed && !client.waiter && !this.hasPendingCommand(client)
              && this.pluginClients.get(client.id) === client) this.pluginClients.delete(client.id);
        }, 1500).unref();
      }
    });
  }

  handleResult(kind, body) {
    const pending = this.pending.get(String(body.requestId || ""));
    if (!pending || pending.kind !== kind) {
      return;
    }

    clearTimeout(pending.timer);
    this.pending.delete(pending.requestId);
    pending.client.lastSeen = Date.now();

    if (body.ok === false) {
      pending.reject(new Error(body.error || "Command failed."));
      return;
    }

    // 插件直接返回 JSON 对象；Unity 用 JsonUtility 序列化成字符串，这里统一解回对象。
    let result = body.result;
    if (result === undefined && body.resultJson) {
      try {
        result = JSON.parse(body.resultJson);
      } catch {
        result = body.resultJson;
      }
    }

    pending.resolve(result);
  }

  handleProgress(kind, body) {
    const pending = this.pending.get(String(body.requestId || ""));
    if (!pending || pending.kind !== kind) {
      return;
    }

    pending.client.lastSeen = Date.now();
    if (pending.jobId) {
      this.updateJob(pending.jobId, {
        progress: Number(body.progress || 0),
        message: body.message || "",
      });
    }
  }

  requirePlugin(clientId) {
    this.cleanupStaleClients();
    if (clientId) {
      const client = this.pluginClients.get(String(clientId));
      if (!client) {
        throw new Error(`Figma plugin client not found: ${clientId}`);
      }

      return client;
    }

    const clients = [...this.pluginClients.values()].filter((item) => Date.now() - item.lastSeen < CLIENT_STALE_MS);
    if (clients.length === 0) {
      throw new Error(
        "No Figma plugin is connected. Run Figma2Unity Offline Exporter and connect AI Bridge with pairing info copied from Unity."
      );
    }

    if (clients.length > 1) {
      const names = clients.map((client) => `${client.fileName || "(unknown file)"} [${client.id}]`).join(", ");
      throw new Error(`Multiple Figma plugin clients are connected: ${names}. Pass clientId explicitly.`);
    }

    return clients[0];
  }

  requireUnity(projectPath) {
    this.cleanupStaleClients();
    if (projectPath) {
      const client = this.unityClients.get(path.resolve(String(projectPath)));
      if (!client) {
        throw new Error(`Unity project is not connected: ${projectPath}`);
      }

      return client;
    }

    const clients = [...this.unityClients.values()];
    if (clients.length === 0) {
      throw new Error(
        "No Unity editor is connected. Open the Unity project, enable Tools / Figma2Unity AI Bridge, and make sure this MCP server is running."
      );
    }

    if (clients.length > 1) {
      const names = clients.map((client) => `${client.projectName || client.id} [${client.id}]`).join(", ");
      throw new Error(`Multiple Unity editors are connected: ${names}. Pass projectPath explicitly.`);
    }

    return clients[0];
  }

  async runExclusive(client, fn) {
    const previous = client.lock || Promise.resolve();
    let release;
    client.lock = new Promise((resolve) => {
      release = resolve;
    });

    await previous.catch(() => {});
    try {
      return await fn();
    } finally {
      release();
    }
  }

  async sendPluginCommand(client, command, timeoutMs, jobId) {
    return this.runExclusive(client, () =>
      this.sendCommand(client, command, timeoutMs, jobId)
    );
  }

  async sendUnityCommand(client, command, timeoutMs, jobId) {
    return this.runExclusive(client, () =>
      this.sendCommand(client, command, timeoutMs, jobId)
    );
  }

  sendCommand(client, command, timeoutMs, jobId) {
    const requestId = command.requestId || crypto.randomUUID();
    // payloadJson 给 Unity 的 JsonUtility 用；插件继续读 payload 对象。
    const fullCommand = {
      ...command,
      requestId,
      payloadJson: JSON.stringify(command.payload || {}),
    };

    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        const pending = this.pending.get(requestId);
        if (pending && !pending.delivered) {
          const index = client.queue.findIndex((item) => item.requestId === requestId);
          if (index >= 0) {
            client.queue.splice(index, 1);
          }
        }

        this.pending.delete(requestId);
        reject(new Error(`Timed out waiting for ${client.kind} command "${command.type}".`));
      }, timeoutMs);

      this.pending.set(requestId, {
        requestId,
        kind: client.kind,
        client,
        jobId,
        delivered: false,
        resolve,
        reject,
        timer,
      });

      const waiter = client.waiter;
      if (waiter && !waiter.res.destroyed && !waiter.res.writableEnded) {
        clearTimeout(waiter.timer);
        client.waiter = null;
        this.markDelivered(requestId);
        sendJson(waiter.res, 200, { command: fullCommand });
        return;
      }

      client.queue.push(fullCommand);
    });
  }

  createJob(type, meta = {}) {
    const id = crypto.randomUUID();
    this.jobs.set(id, {
      id,
      type,
      status: "running",
      progress: 0,
      message: "",
      cancelled: false,
      startedAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      ...meta,
    });
    return id;
  }

  updateJob(id, patch) {
    const job = this.jobs.get(id);
    if (!job) {
      return;
    }

    Object.assign(job, patch, { updatedAt: new Date().toISOString() });
  }

  finishJob(id, status, result) {
    const job = this.jobs.get(id);
    // 未确认的超时任务可能还在执行，保留其停止标记。
    if (job?.type === "import" && job.cancelled && !result.results.some((item) => item.state === "unconfirmed")) {
      try {
        fs.unlinkSync(path.join(job.projectPath, "Library", "Figma2Unity", "Cancel", id));
      } catch {
        // 排队中的任务可能没有产生标记。
      }
    }
    this.updateJob(id, { status, result });
    // 常驻进程只保留近期结果，执行中的任务始终可查。
    const finished = [...this.jobs.values()].filter(item => item.result);
    for (const old of finished.slice(0,-100)) this.jobs.delete(old.id);
  }

  cancelJob(id) {
    const job = this.jobs.get(id);
    if (!job || !["running", "cancelling"].includes(job.status)) {
      return false;
    }

    // Unity 同步构建期间无法轮询，按任务 ID 写入一次性停止标记。
    if (job.type === "import" && !job.dryRun) {
      const dir = path.join(job.projectPath, "Library", "Figma2Unity", "Cancel");
      fs.mkdirSync(dir, { recursive: true });
      fs.writeFileSync(path.join(dir, job.id), "");
    }
    job.cancelled = true;
    this.updateJob(id, { status: "cancelling", message: "Cancellation requested." });
    return true;
  }

  getJob(id) {
    return this.jobs.get(id) || null;
  }

  resolveOutboxDir(projectPath) {
    if (projectPath) {
      return path.join(path.resolve(String(projectPath)), "Library", "Figma2Unity", "Outbox");
    }

    const unityClients = [...this.unityClients.values()];
    if (unityClients.length === 1) {
      return path.join(unityClients[0].id, "Library", "Figma2Unity", "Outbox");
    }

    return this.defaultOutboxDir;
  }

  writePackageFile(packageData, meta, outboxDir) {
    const dir = outboxDir || this.defaultOutboxDir;
    fs.mkdirSync(dir, { recursive: true });
    const fileName = `${safeFile(meta.nodeName, "screen")}_${safeFile(meta.nodeId, "node")}.figma2unity.json`;
    const filePath = path.join(dir, fileName);
    const json = typeof packageData === "string" ? packageData : JSON.stringify(packageData);
    // 冲突时保留旧包，避免预检与正式导入之间悄悄换包。
    fs.writeFileSync(filePath, json, { encoding: "utf8", flag: "wx" });
    return { filePath, bytes: Buffer.byteLength(json) };
  }

  writeScreenshot(base64, meta) {
    const runDir = path.join(this.screenshotDir, new Date().toISOString().replace(/[:.]/g, "-"));
    fs.mkdirSync(runDir, { recursive: true });
    const filePath = path.join(runDir, `${safeFile(meta.nodeId, "node")}.png`);
    fs.writeFileSync(filePath, Buffer.from(base64 || "", "base64"));
    return filePath;
  }

  getStatus(options = {}) {
    const now = Date.now();
    const pluginClients = [...this.pluginClients.values()].map((client) => ({
      clientId: client.id,
      fileKey: client.fileKey,
      fileId: sourceId(client.fileKey,"F"),
      fileName: client.fileName,
      pluginVersion: client.pluginVersion,
      connected: now - client.lastSeen < CLIENT_STALE_MS || this.hasPendingCommand(client),
      lastSeenSecondsAgo: Math.round((now - client.lastSeen) / 1000),
    }));
    const unityClients = [...this.unityClients.values()].map((client) => ({
      projectPath: client.id,
      projectName: client.projectName,
      unityVersion: client.unityVersion,
      connected: now - client.lastSeen < CLIENT_STALE_MS || this.hasPendingCommand(client),
      lastSeenSecondsAgo: Math.round((now - client.lastSeen) / 1000),
    }));

    const result = {
      bridge: {
        sessions: this.sessions || 0,
        build: this.build,
        version: this.version,
        port: this.port,
        url: `http://127.0.0.1:${this.port}`,
        startedAt: this.startedAt,
        dataDir: this.dataDir,
      },
      pairing: {
        port: this.port,
        token: options.includeToken ? this.token : undefined,
        instructions:
          "Open the Figma2Unity Offline Exporter plugin, expand AI Bridge, paste the port and token, then click Connect.",
      },
      figmaClients: pluginClients,
      unityClients,
      pendingCommands: this.pending.size,
      jobs: [...this.jobs.values()]
        .sort((a, b) => String(b.updatedAt).localeCompare(String(a.updatedAt)))
        .slice(0, 20),
    };

    if (!this.legacy) {
      delete result.pairing;
      delete result.figmaClients;
      result.designVersions = [1];
    }
    return result;
  }

  hasPendingCommand(client) {
    return [...this.pending.values()].some((pending) => pending.client === client);
  }

  cleanupStaleClients() {
    const cutoff = Date.now() - CLIENT_STALE_MS;
    for (const clients of [this.pluginClients, this.unityClients]) {
      for (const [id, client] of clients) {
        if (client.lastSeen < cutoff && !client.waiter && !client.queue.length && !this.hasPendingCommand(client)) {
          clients.delete(id);
        }
      }
    }
  }
}

export { getDataDir };
