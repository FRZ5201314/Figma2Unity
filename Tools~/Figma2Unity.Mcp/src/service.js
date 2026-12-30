import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import net from "node:net";
import os from "node:os";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { readBridgeInfo } from "./pairing.js";

// 独立于浏览器 HTTP 接口。随机管道名只保存在本机用户的连接文件中。
function endpoint(ipc) {
  return process.platform === "win32" ? "\\\\.\\pipe\\f2u-" + ipc : path.join(os.tmpdir(),"f2u-" + ipc);
}

async function host(bridge, attach) {
  const ipc = randomBytes(24).toString("hex");
  let lastActive = Date.now();
  const sockets = new Set();
  function busy() {
    return bridge.sessions > 0 || bridge.pending.size > 0 ||
      [...bridge.jobs.values()].some(job => ["running","cancelling"].includes(job.status));
  }
  function stop() {
    server.close();
    for (const socket of sockets) socket.destroy();
    bridge.stop();
    clearInterval(timer);
  }
  bridge.sessions = 0;
  const server = net.createServer(socket => {
    sockets.add(socket);
    socket.on("error", () => socket.destroy());
    socket.once("close", () => sockets.delete(socket));
    socket.setTimeout(5000, () => socket.destroy());
    // 客户端等待单字节确认后才发送 MCP，首条消息不会被握手吞掉。
    socket.once("data", async bytes => {
      socket.setTimeout(0);
      const op = bytes.toString();
      if (op === "X") {
        if (busy()) return socket.end("busy");
        return socket.end("stopped", stop);
      }
      if (op === "S") {
        const {bridge:info,figmaClients,unityClients,pendingCommands} = bridge.getStatus();
        lastActive = Date.now();
        return socket.end(JSON.stringify({bridge:info,figmaClients,unityClients,pendingCommands}));
      }
      if (op !== "M") return socket.destroy();
      bridge.sessions++;
      socket.once("close",() => { bridge.sessions--; lastActive = Date.now(); });
      try {
        await attach(socket);
        socket.write("1");
      } catch { socket.destroy(); }
    });
  });
  const timer = setInterval(() => {
    bridge.cleanupStaleClients();
    if (busy() || bridge.pluginClients.size || bridge.unityClients.size) lastActive = Date.now();
    // 临时端口供自动化测试使用。正常桌面允许切换窗口和编译重载。
    const grace = process.env.FIGMA2UNITY_BRIDGE_PORT === "0" ? 1500 : 90000;
    if (Date.now() - lastActive > grace) stop();
  }, 1000);
  timer.unref();
  await new Promise((resolve,reject) => server.once("error",reject).listen(endpoint(ipc),resolve));
  try { await bridge.start(ipc); }
  catch (error) { server.close(); throw error; }
  process.once("SIGTERM",stop);
  process.once("SIGINT",stop);
}

async function open(bridge) {
  const info = readBridgeInfo();
  if (!info || (bridge.port && info.port !== bridge.port) || !/^[0-9a-f]{48}$/.test(info.ipc)) return null;
  const socket = await new Promise(resolve => {
    const client = net.createConnection(endpoint(info.ipc));
    client.once("connect",() => resolve(client));
    client.on("error",() => {client.destroy(); resolve(null);});
  });
  if (socket && bridge.version !== info.version && process.argv[2] !== "--stop") {
    socket.destroy();
    throw new Error("Bridge version differs. Stop the previous service before upgrading.");
  }
  return socket;
}

async function ensure(bridge, start) {
  const socket = await open(bridge);
  if (socket) return socket;
  if (!start) throw new Error("Service offline.");
  // 并发启动由 HTTP 端口裁决，未抢到端口的进程不会改写 bridge.json。
  const child = spawn(process.execPath,[process.argv[1],"--host"],{
    detached:true, windowsHide:true,stdio:"ignore",
  });
  let failed;
  child.on("error",error => { failed = error; });
  child.unref();
  for (let i=0;i<80;i++) {
    await delay(100);
    if (failed) throw failed;
    const ready = await open(bridge);
    if (ready) return ready;
    if (i > 12 && child.exitCode !== null) break;
  }
  throw new Error("Cannot start Figma2Unity on 127.0.0.1:" + bridge.port + ". Check port, permissions and previous MCP versions.");
}

/** Unity 只调用管理命令。默认入口保留 stdio 兼容性，不向标准输出写日志。 */
export async function run(bridge, attach) {
  const mode = process.argv[2] || "--stdio";
  if (mode === "--host") return host(bridge,attach);
  if (!["--stdio","--start","--status","--stop"].includes(mode)) throw new Error("Unknown service option.");
  const socket = await ensure(bridge,mode === "--stdio" || mode === "--start");
  if (mode !== "--stdio") {
    socket.write(mode === "--stop" ? "X" : "S");
    let result = "";
    for await (const chunk of socket) result += chunk;
    if (result === "busy") throw new Error("Service in use. Close MCP clients and finish running jobs first.");
    if (!result) throw new Error("No response from service.");
    console.log(result);
    return;
  }
  socket.once("close",() => { process.stdin.pause(); process.exitCode = 0; });
  socket.once("data",bytes => {
    if (bytes.toString() !== "1") return socket.destroy();
    process.stdin.pipe(socket).pipe(process.stdout);
  });
  socket.write("M");
}
