import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import { EventEmitter } from "node:events";

import { Bridge } from "../src/bridge.js";

const TOKEN = "test-token-0123456789abcdef";

function post(url, body) {
  return fetch(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
}

test("bridge routes a plugin command through long-poll", async (t) => {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(), "figma2unity-bridge-"));
  process.env.FIGMA2UNITY_DATA_DIR = dataDir;

  const bridge = new Bridge({ port: 0, token: TOKEN, legacy:true });
  await bridge.start();
  t.after(() => bridge.stop());

  const base = `http://127.0.0.1:${bridge.port}`;
  const register = await post(`${base}/plugin/register`, {
    token: TOKEN,
    clientId: "plugin-1",
    fileKey: "file-key",
    fileName: "Test Design",
  });
  assert.equal(register.status, 200);

  const pollPromise = fetch(`${base}/plugin/poll?clientId=plugin-1&wait=5000`, {
    headers: { Authorization: "Bearer " + TOKEN },
  }).then((response) => response.json());

  const client = bridge.requirePlugin("plugin-1");
  const commandPromise = bridge.sendPluginCommand(client, {
    type: "ping",
    payload: { value: 42 },
  }, 5000);

  const poll = await pollPromise;
  assert.equal(poll.command.type, "ping");
  assert.deepEqual(poll.command.payload, { value: 42 });

  await post(`${base}/plugin/result`, {
    token: TOKEN,
    clientId: "plugin-1",
    requestId: poll.command.requestId,
    ok: true,
    result: { pong: true },
  });

  assert.deepEqual(await commandPromise, { pong: true });
});

test("bridge routes a Unity command and reports status", async (t) => {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(), "figma2unity-bridge-unity-"));
  process.env.FIGMA2UNITY_DATA_DIR = dataDir;

  const bridge = new Bridge({ port: 0, token: TOKEN, legacy:true });
  await bridge.start();
  t.after(() => bridge.stop());

  const base = `http://127.0.0.1:${bridge.port}`;
  const projectPath = path.join(dataDir, "UnityProject");
  const register = await post(`${base}/unity/register`, {
    token: TOKEN,
    projectPath,
    projectName: "Demo",
    unityVersion: "2022.3",
  });
  assert.equal(register.status, 200);

  const pollPromise = fetch(
    `${base}/unity/poll?token=${TOKEN}&projectPath=${encodeURIComponent(projectPath)}&wait=5000`
  ).then((response) => response.json());

  const client = bridge.requireUnity(projectPath);
  const commandPromise = bridge.sendUnityCommand(client, {
    type: "list-targets",
    payload: {},
  }, 5000);

  const poll = await pollPromise;
  assert.equal(poll.command.type, "list-targets");

  await post(`${base}/unity/result`, {
    token: TOKEN,
    projectPath,
    requestId: poll.command.requestId,
    ok: true,
    result: { targets: [] },
  });

  assert.deepEqual(await commandPromise, { targets: [] });

  const status = bridge.getStatus({ includeToken: true });
  assert.equal(status.pairing.token, TOKEN);
  assert.equal(status.unityClients.length, 1);
  assert.equal(status.figmaClients.length, 0);
});

test("closed polls cannot swallow a command or clear a replacement poll", async (t) => {
  process.env.FIGMA2UNITY_DATA_DIR = fs.mkdtempSync(path.join(os.tmpdir(), "f2u-reconnect-"));
  const bridge = new Bridge({ port: 0, token: TOKEN, legacy:true });
  t.after(() => bridge.stop());
  const client = bridge.registerPlugin({ clientId: "desktop" });
  const poll = () => Object.assign(new EventEmitter(), { writeHead() {}, end() {} });
  const first = poll();
  const next = poll();
  bridge.pollPlugin(client.id, first, 5000);
  bridge.pollPlugin(client.id, next, 5000);
  first.emit("close");
  assert.equal(client.waiter.res, next);
  next.emit("close");
  assert.equal(client.waiter, null);
  const task = bridge.sendCommand(client, { type: "list-pages" }, 5000);
  assert.equal(client.queue.length, 1);
  const reply = poll();
  reply.end = (body) => {
    const { requestId } = JSON.parse(body).command;
    bridge.handleResult("plugin", { requestId, result: { pages: [] } });
  };
  bridge.pollPlugin(client.id, reply, 5000);
  assert.deepEqual(await task, { pages: [] });
});

test("Unity selection forgets idle editors but retains long imports", async (t) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "f2u-unity-"));
  process.env.FIGMA2UNITY_DATA_DIR = dir;
  const bridge = new Bridge({ port: 0, token: TOKEN, legacy:true });
  t.after(() => bridge.stop());
  const first = bridge.registerUnity({ projectPath: path.join(dir, "first") });
  const second = bridge.registerUnity({ projectPath: path.join(dir, "second") });
  assert.throws(() => bridge.requireUnity(), /Multiple Unity/);
  const done = bridge.sendCommand(first, { type: "import-batch" }, 5000);
  const { requestId } = first.queue.shift();
  bridge.markDelivered(requestId);
  first.lastSeen -= 90000;
  assert.equal(bridge.requireUnity(first.id), first);
  assert.equal(bridge.getStatus().unityClients[0].connected, true);
  bridge.handleResult("unity", { requestId, result: {} });
  await done;
  first.lastSeen -= 90000;
  assert.equal(bridge.requireUnity(), second);
  assert.throws(() => bridge.requireUnity(first.id), /not connected/);
});

test("default service exposes Unity only and cannot pair a design plugin", async t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(),"unity-mcp-"));
  process.env.FIGMA2UNITY_DATA_DIR = dir;
  const bridge = new Bridge({port:0,token:TOKEN});
  await bridge.start();
  t.after(() => {
    bridge.stop();
    fs.rmSync(dir,{recursive:true,force:true});
  });
  const res = await post("http://127.0.0.1:" + bridge.port + "/plugin/register",{token:TOKEN,clientId:"test"});
  assert.equal(res.status,404);
  const status = bridge.getStatus({includeToken:true});
  assert.equal(status.pairing,undefined);
  assert.equal(status.figmaClients,undefined);
  assert.deepEqual(status.designVersions,[1]);
});
