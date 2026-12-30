import test from "node:test";
import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { promisify } from "node:util";
import { createServer } from "node:net";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const entry = fileURLToPath(new URL("../src/server.js",import.meta.url));
async function environment() {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(),"f2u-service-"));
  const blocker = createServer(socket=>socket.destroy());
  await new Promise(resolve=>blocker.listen(0,"127.0.0.1",resolve));
  const env = {...process.env,FIGMA2UNITY_DATA_DIR:dir, FIGMA2UNITY_BRIDGE_PORT:String(blocker.address().port)};
  const run = option=>promisify(execFile)(process.execPath,[entry,option],{env,timeout:12000});
  return {dir,env,run,blocker};
}

test("two simultaneous stdio clients share one service, preserve pairing and cannot interrupt each other",async t=>{
  const {run,env,blocker,dir}=await environment();
  await new Promise(resolve=>blocker.close(resolve));
  const clients = [0,1].map(n=>new Client({name:"f2u"+n,version:"1"}));
  t.after(async()=>{
    await Promise.allSettled(clients.map(client=>client.close()));
    await run("--stop").catch(()=>{});
  });
  await Promise.all(clients.map(client=>client.connect(new StdioClientTransport({
    command:process.execPath,args:[entry],env,stderr:"pipe",
  }))));
  const get = async c => JSON.parse((await c.callTool({name:"figma2unity_status",arguments:{}})).content[0].text);
  const a = await get(clients[0]);
  assert.equal(a.bridge.sessions,2);
  assert.equal(a.bridge.startedAt,(await get(clients[1])).bridge.startedAt);
  await assert.rejects(run("--stop"),/in use/);
  const token = fs.readFileSync(path.join(dir,"bridge-token"),"utf8");
  await clients[0].close();
  assert.equal((await get(clients[1])).bridge.sessions,1);
  assert.equal((await run("--status")).stdout.includes(token),false);
  await clients[1].close();
  await run("--stop");
  await run("--start");
  assert.equal(fs.readFileSync(path.join(dir,"bridge-token"),"utf8"),token);
  assert.notEqual(JSON.parse((await run("--status")).stdout).bridge.startedAt,a.bridge.startedAt);
});

test("occupied port does not publish credentials or replace a foreign listener",async t=>{
  const {run,blocker,dir}=await environment();
  t.after(()=>blocker.close());
  await assert.rejects(run("--start"),/Check port/);
  assert.equal(fs.existsSync(path.join(dir,"bridge.json")),false);
  assert.equal(fs.existsSync(path.join(dir,"bridge-token")),false);
});

// 两次启动使用同一隔离目录，第二次通过模拟 Unity 注册后读取工程记录。
test("a restarted MCP service finds a checkpoint without the previous in-memory job", async t => {
  const {run,env,blocker,dir} = await environment();
  await new Promise(resolve => blocker.close(resolve));
  const client = new Client({name:"recovery",version:"1"});
  t.after(async () => {
    await client.close();
    await run("--stop").catch(()=>{});
  });
  await run("--start");
  const jobId = "2d387916-67d9-459f-bdcf-a62199cb454f";
  const projectPath = path.join(dir,"Project");
  const folder = path.join(projectPath,"Library","Figma2Unity","Imports");
  fs.mkdirSync(folder,{recursive:true});
  fs.writeFileSync(path.join(folder,jobId+".json"), JSON.stringify({
    version:1,id:jobId,entries:["imported","restored","skipped"].map(state => ({state})),
  }));
  await run("--stop");
  await client.connect(new StdioClientTransport({command:process.execPath,args:[entry],env,stderr:"pipe"}));
  const token = fs.readFileSync(path.join(dir,"bridge-token"),"utf8");
  const register = await fetch("http://127.0.0.1:"+env.FIGMA2UNITY_BRIDGE_PORT+"/unity/register",{
    method:"POST",headers:{"Content-Type":"application/json"},
    body:JSON.stringify({token,projectPath,projectName:"Recovery",unityVersion:"2021.3"}),
  });
  assert.equal(register.status,200);
  const read = args => client.callTool({name:"figma2unity_job_status",arguments:args});
  assert.equal((await read({jobId})).isError,true);
  const result = JSON.parse((await read({jobId,projectPath})).content[0].text);
  assert.equal(result.status,"checkpoint");
  assert.deepEqual(result.checkpoint.entries.map(r=>r.state),["imported","restored","skipped"]);
  assert.equal((await read({projectPath,jobId:"../bad"})).isError,true);
});
