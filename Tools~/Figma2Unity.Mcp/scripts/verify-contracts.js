import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { PNG } from "pngjs";

// 两仓仍可独立安装，仅在联合验收时显式指定另一个检出目录。
const root = fileURLToPath(new URL("../../../",import.meta.url));
if (process.argv.length !== 3) throw new Error("Expected the FigmaBridge checkout directory.");
const bridge = path.resolve(process.argv[2]);
const examples = path.join(bridge,"examples");
const contracts = path.join(root,"Tools~","Contracts");
const names = dir => fs.readdirSync(dir).filter(f=>f.endsWith(".figdesign.json")).sort();
const files = names(contracts);
assert.ok(files.includes("progress.figdesign.json"));
assert.deepEqual(names(examples),files,"Different contract sets");

// 不受 Git 工作区换行设置影响，保留 JSON 内的转义字符。
function compare(a,b) {
  const read = file=>fs.readFileSync(file,"utf8").replace(/\r\n/g,"\n");
  assert.ok(read(a)===read(b),"Content mismatch: "+path.basename(a));
}
compare(path.join(root,"docs","protocol.md"),path.join(bridge,"docs","protocol.md"));
for (const name of files) {
  const file=path.join(contracts,name);
  compare(file,path.join(examples,name));
  const result=JSON.parse(execFileSync(process.execPath,[path.join(bridge,"src","cli.js"),"validate",file],{encoding:"utf8"}));
  const data=JSON.parse(fs.readFileSync(file,"utf8"));
  assert.equal(result.version,1);
  assert.equal(result.assets,data.assets.length);
  for (const asset of data.assets) {
    const image=PNG.sync.read(Buffer.from(asset.dataBase64,"base64"));
    assert.ok(image.width>0 && image.height>0);
  }
  console.log(name,result.nodes,"nodes,",result.assets,"images");
}
console.log("Design protocol and "+files.length+" contracts passed.");
