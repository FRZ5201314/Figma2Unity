// 此文件只使用 Node 内置模块。Git 安装目录视为只读，不在 PackageCache 运行 npm。
import fs from "node:fs";
import path from "node:path";
import { createHash, randomUUID } from "node:crypto";
import { spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import { getDataDir } from "./pairing.js";

const src = path.dirname(fileURLToPath(import.meta.url));
const root = path.dirname(src);
const data = getDataDir();
const home = path.join(data,"runtime");
const entry = path.join(home,"figma2unity.cjs");
const files = ["package.json","package-lock.json",...fs.readdirSync(src).filter(f=>f.endsWith(".js")).sort().map(f=>"src/"+f)];
const hash = createHash("sha256");
for (const file of files) hash.update(file).update(fs.readFileSync(path.join(root,file)));
const version = hash.update(process.env.FIGMA2UNITY_BRIDGE_PORT || "45813").digest("hex").slice(0,20);
const release = path.join(home,version);
const pointer = path.join(home,"current");
const config = {mcpServers:{figma2unity:{command:process.execPath,args:[entry]}}};

function installed() {
  return fs.existsSync(entry) && fs.existsSync(pointer) && fs.readFileSync(pointer,"utf8") === version &&
    fs.existsSync(path.join(release,"node_modules/@modelcontextprotocol/sdk/package.json"));
}

function run(binary,args,cwd=home,timeout=20000) {
  // 常用 Windows npm 启动器可直接调用其程序，参数始终按独立字符串传递。
  let command = binary;
  if (process.platform === "win32" && binary !== process.execPath) {
    const mapped = { npm:"npm/bin/npm-cli.js",codex:"@openai/codex/bin/codex.js",claude:"@anthropic-ai/claude-code/bin/claude.exe" };
    for (const dir of process.env.PATH.split(path.delimiter).filter(Boolean)) {
      const exe = path.join(dir,binary+".exe");
      const program = path.join(dir,"node_modules",mapped[binary]);
      if (fs.existsSync(exe)) { command=exe; break; }
      if (!fs.existsSync(path.join(dir,binary+".cmd"))) continue;
      if (fs.existsSync(program)) {
        command = program;
        if (program.endsWith(".js")) { command=process.execPath; args=[program,...args]; }
      } else {
        const words = [path.join(dir,binary+".cmd"),...args];
        if (words.some(w=>/["%\r\n!]/.test(w))) throw new Error("Unsupported Windows launcher path.");
        command = process.env.ComSpec;
        args = ["/d","/s","/c",'"'+words.map(word=>'"'+word+'"').join(" ")+'"'];
      }
      break;
    }
  }
  const proc = spawnSync(command,args,{cwd,timeout,windowsHide:true,encoding:"utf8",
    windowsVerbatimArguments:command===process.env.ComSpec,env:{...process.env,CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC:"1"}});
  return {ok:proc.status===0,stdout:(proc.stdout||"").trim(),stderr:(proc.stderr||"").trim(),error:proc.error?.code};
}

function replace(file,content) {
  const temp = file+"."+randomUUID();
  fs.writeFileSync(temp,content);
  fs.renameSync(temp,file);
}

function deploy() {
  if (Number(process.versions.node.split(".")[0])<20) throw new Error("Node.js 20+ required.");
  fs.mkdirSync(home,{recursive:true});
  if (!installed()) {
    const stage = fs.mkdtempSync(path.join(home,"stage-"));
    try {
      fs.mkdirSync(path.join(stage,"src"));
      for (const name of files) fs.copyFileSync(path.join(root,name),path.join(stage,name));
      const npm = run("npm",["ci","--ignore-scripts","--no-audit","--no-fund","--prefer-offline"],stage,180000);
      if (!npm.ok) throw new Error("npm ci failed ("+(npm.error || "check the npm registry and cache")+").");
      const check = run(process.execPath,["--input-type=module","-e",
        'await import("@modelcontextprotocol/sdk/server/mcp.js");await import("./src/inspection.js");'],stage);
      if (!check.ok) throw new Error("MCP dependency check failed.");
      if (fs.existsSync(release) && !fs.existsSync(path.join(release,"node_modules/@modelcontextprotocol/sdk/package.json")))
        fs.renameSync(release,release+".incomplete-"+randomUUID());
      if (!fs.existsSync(release)) fs.renameSync(stage,release);
      // 固定入口只引用已验证完成的版本。更新时旧会话可继续使用原目录。
      replace(entry,[
        'const fs=require("node:fs"),path=require("node:path");',
        // CLI 可以过滤环境变量。入口与服务数据始终在同一个用户目录下。
        'process.env.FIGMA2UNITY_DATA_DIR=path.dirname(__dirname);',
        'process.env.FIGMA2UNITY_BRIDGE_PORT='+JSON.stringify(process.env.FIGMA2UNITY_BRIDGE_PORT || "45813")+';',
        'const id=fs.readFileSync(path.join(__dirname,"current"),"utf8");',
        'if(!/^[a-f0-9]{20}$/.test(id))throw Error("Invalid Figma2Unity installation.");',
        'process.env.FIGMA2UNITY_MANAGED_BUILD=id;',
        'process.argv[1]=path.join(__dirname,id,"src","server.js");',
        'import(require("node:url").pathToFileURL(process.argv[1]));',
      ].join("\n"));
      replace(pointer,version);
    } finally { fs.rmSync(stage,{recursive:true,force:true}); }
  }

}

// 通过客户端自己的配置命令写入用户作用域，不解析或重写整份用户配置。
function configure(name) {
  const codex = name === "codex";
  const get = () => run(name,["mcp","get","figma2unity",...(codex ? ["--json"] : [])]);
  function matches(result) {
    if (!result.ok) return false;
    if (codex) {
      const info = JSON.parse(result.stdout);
      return info.enabled && info.transport.command===process.execPath &&
        JSON.stringify(info.transport.args)===JSON.stringify([entry]);
    }
    const lines = result.stdout.split(/\r?\n/).map(line=>line.trim());
    return lines.includes("Command: "+process.execPath) && lines.includes("Args: "+entry) &&
      lines.some(line=>line.startsWith("Scope: User"));
  }
  const previous = get();
  if (previous.ok) {
    if (matches(previous)) return "unchanged";
    throw new Error("Existing figma2unity configuration differs. Review with "+name+" mcp get figma2unity.");
  }
  if (!/No MCP server named ['"]figma2unity['"]/.test(previous.stdout+previous.stderr))
    throw new Error("Cannot check "+name+" MCP configuration. Check installation and PATH.");
  const added = run(name,["mcp","add",...(codex?[]:["--scope","user"]),"figma2unity","--",process.execPath,entry]);
  if (!added.ok || !matches(get())) throw new Error("Could not verify configuration. Check "+name+" mcp get figma2unity.");
  return "added";
}

function manage(action) {
  if (action === "check") {
    const versions = ["npm","codex","claude"].map(name=>{
      const result = run(name,["--version"],root,6000);
      return name+" "+(result.ok?result.stdout.split("\n")[0]:"—");
    });
    return {message:["Node "+process.version,...versions].join(" · "),installed:installed()};
  }
  if (!["start","stop","codex","claude","config"].includes(action)) throw new Error("Unknown setup command.");
  if (action !== "stop") deploy();
  if (action==="config") return {config:JSON.stringify(config,null,2)};
  if (!fs.existsSync(entry)) throw new Error("No managed installation. Stop the service from its original installation.");
  const result = run(process.execPath,[entry,action==="stop"?"--stop":"--start"]);
  if (!result.ok) throw new Error(result.stderr.slice(0,300) || "Service unavailable.");
  if (action==="stop") return {message:"stopped"};
  const status = JSON.parse(result.stdout);
  if (status.bridge.build && status.bridge.build !== version)
    throw new Error("A different package build is running. Close MCP clients, stop the shared service, then start again.");
  const message = action==="start"?"started":configure(action);
  return {message, ...status};
}

try {
  const result = manage(process.argv[2]);
  console.log(JSON.stringify({ok:true,entry,...result}));
} catch (error) {
  console.log(JSON.stringify({ok:false,message:error.message}));
  process.exitCode = 1;
}
