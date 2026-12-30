import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

// 仅检查部署产物，任何开发机都可以运行，无需注册用户的 CLI。
const dir = fs.mkdtempSync(path.join(os.tmpdir(),"F2U 安装 "));
const env = {...process.env,FIGMA2UNITY_DATA_DIR:dir,FIGMA2UNITY_BRIDGE_PORT:"0"};
const setup = fileURLToPath(new URL("../src/setup.js",import.meta.url));
const run = action => JSON.parse(execFileSync(process.execPath,[setup,action],{env,encoding:"utf8"}));
const client = new Client({name:"setup",version:"1"});
try {
  const {config,entry} = run("config");
  const server = JSON.parse(config).mcpServers.figma2unity;
  assert.deepEqual(server,{command:process.execPath,args:[entry]});
  assert.equal(run("config").config,config);
  assert.equal(run("check").installed,true);
  // 模拟 CLI 没有继承安装时的环境变量。
  await client.connect(new StdioClientTransport({...server,stderr:"pipe"}));
  const tools = (await client.listTools()).tools;
  assert.ok(!tools.some(t=>t.name==="figma2unity_resolve_id"));
  // 托管进程也必须暴露恢复参数，避免验证时悄悄复用旧版入口。
  assert.equal(tools.length,14);
  const argsFor = name => tools.find(t=>t.name==="figma2unity_"+name).inputSchema.properties;
  assert.ok(argsFor("import_packages").resumeJobId);
  assert.ok(argsFor("job_status").projectPath);
  assert.ok(tools.some(t=>t.name==="figma2unity_cleanup_imports"));
  const status = JSON.parse((await client.callTool({name:"figma2unity_status",arguments:{}})).content[0].text);
  assert.equal(status.bridge.dataDir,dir);
  assert.equal(status.pairing,undefined);
  assert.equal(run("start").bridge.port,status.bridge.port);
  assert.equal(fs.existsSync(path.join(dir,"bridge.json")),true);
  console.log("Managed installation and stdio passed.");
} finally {
  await client.close();
  if (fs.existsSync(path.join(dir,"bridge.json"))) run("stop");
  fs.rmSync(dir,{recursive:true,force:true,maxRetries:3});
}
