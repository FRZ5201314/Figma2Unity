import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import os from "node:os";
import { createHash } from "node:crypto";
import { PNG } from "pngjs";
import { comparePixels, inspect } from "../src/inspection.js";
import { analyzeVisualDifferences } from "../src/visual.js";

const rootBounds = {x:-30,y:20,width:8,height:8};
const bounds = {x:-29,y:21,width:3,height:2};
const source = nodeId => ({nodeId,bounds});
const actual = nodeId => ({nodeId,x:1,y:1,width:3,height:2,visible:true});

test("black and white renders expose lost transparency and count overlapping errors once", () => {
  const pixel = (v,alpha=255) => ({width:1,height:1,data:Buffer.from([v,v,v,alpha])});
  const black = pixel(0), clear = pixel(0,0);
  const legacy = comparePixels(clear,black,0,false);
  assert.equal(legacy.changed,0);
  assert.equal(legacy.whiteChanged,null);
  const lost = comparePixels(clear,black,0,false,black);
  assert.deepEqual([lost.blackChanged,lost.whiteChanged,lost.changed,lost.mae],[0,1,1,255]);
  for (const linear of [true,false]) {
    // 半透明黑色叠加白底，Gamma 约 127，Linear 转回 sRGB 约 187。
    const match = comparePixels(pixel(0,128),black,1,linear,pixel(linear ? 187 : 127));
    assert.equal(match.changed,0);
    assert.equal(comparePixels(clear,black,0,linear,pixel(255)).changed,0);
    const both = comparePixels(pixel(255),black,16,linear,black);
    assert.deepEqual([both.blackChanged,both.whiteChanged,both.changed,both.topRegions[0].changed],[1,1,1,1]);
  }
  assert.throws(()=>comparePixels(clear,black,0,false,{width:2,height:1}),/dimensions/);
});

test("reference-only pages can be previewed but cannot compare against themselves", async () => {
  const bridge = {requireUnity:()=>({}), sendUnityCommand:async()=>({referenceOnly:true,referenceDisabled:false})};
  assert.equal((await inspect(bridge,{},"render")).referenceOnly,true);
  await assert.rejects(inspect(bridge,{},"compare"),/no independent layers/);
});

test("inspect verifies legacy and compact PNGs in local and common libraries", async t => {
  const id = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(), "f2u-shared-")));
  t.after(() => fs.rmSync(id, {recursive:true, force:true}));
  const root = path.join(id, "Assets/FigmaImports");
  const page = path.join(root, "Module/doc/node");
  const manifestPath = path.join(page, "manifest.json");
  const target = path.join(id, "Library/Figma2Unity/Renders/render.png");
  const bridge = {requireUnity: () => ({id}), sendUnityCommand: async () => ({manifestPath, path:target, referenceDisabled:true})};
  const png = new PNG({width:8,height:8});
  png.data.fill(255);
  const bytes = PNG.sync.write(png);
  const hash = createHash("sha256").update(bytes).digest("hex");
  fs.mkdirSync(page,{recursive:true});
  fs.mkdirSync(path.dirname(target),{recursive:true});
  fs.writeFileSync(target, bytes);
  const compare = referenceImage => {
    fs.writeFileSync(manifestPath, JSON.stringify({rootBounds,referenceImage,layers:[]}));
    return inspect(bridge,{threshold:0},"compare");
  };
  // 构造同名的本地库和公共库，验证路径与最终字节都正确。
  for (const prefix of ["", "common/"]) {
    const folder = path.join(root, prefix ? "" : "Module", "Shared/Sprites");
    fs.mkdirSync(folder,{recursive:true});
    for (const key of ["None_" + hash, "u_" + hash.slice(0,16), "c_" + hash.slice(0,16)]) {
      const image = path.join(folder, key + ".png");
      fs.writeFileSync(image, bytes);
      const token = "@shared/" + prefix + key + ".png";
      if (key.length === 18) fs.writeFileSync(image + ".sha256~", hash);
      const result = await compare(token);
      assert.equal(result.referencePath, image);
      assert.equal(result.changed, 0);
      if (key.length === 18) fs.writeFileSync(image + ".sha256~", hash.slice(0,16) + "0".repeat(48));
      else fs.appendFileSync(image,"changed");
      await assert.rejects(compare(token), /has changed/);
    }
  }
  await assert.rejects(compare("@shared/common/../bad.png"), /Invalid reference/);
});

// 用 8×8 的二值图独立核对像素计数，坐标原点取左上角。
function analyze(design, layers, points) {
  const mask = new Uint8Array(64);
  for (const [x,y] of points) mask[y*8+x] = 1;
  return analyzeVisualDifferences({rootBounds,layers:design},layers,mask,8,8);
}

test("no changed pixels and older Unity responses preserve the comparison", () => {
  const same = analyze([source("a")],[actual("a")],[]);
  assert.deepEqual(same,{available:true,total:0,candidates:[],missingNodes:[]});
  assert.equal(analyze([],undefined,[]).available,false);
  assert.deepEqual(analyze([source("a")],[],[]).missingNodes,["a"]);
});

test("geometry includes the vacated region and clips bounds at the screen edges", () => {
  const moved = {...actual("a"),x:10,y:-9};
  const partial = {...actual("b"),x:-2,y:-1};
  const result = analyze([source("a"),source("b")],[moved,partial],[[0,0],[1,1],[2,2],[4,2]]);
  const row = result.candidates.find(c=>c.nodeId==="a");
  assert.deepEqual(row,{nodeId:"a",changed:0,atDesign:2,evidence:[{kind:"geometry",delta:[9,-10,0,0]}]});
  assert.equal(result.candidates.find(c=>c.nodeId==="b").changed,1);
  assert.equal(analyze([source("a")],[{...actual("a"),x:.99999}],[[0,1]]).total,0);
});

test("text layout, explicit line breaks, overflow and mask evidence remain separate", () => {
  const d = {...source("a"),layoutBounds:{...bounds,height:0},exportBounds:bounds,text:{characters:"a\r\nb"}};
  const layer = {...actual("a"),lines:3,overflow:true,clipped:true};
  const report = analyze([d],[layer],[[1,1]]).candidates[0];
  assert.equal(report.atDesign,1);
  assert.deepEqual(report.evidence,[{kind:"textOverflow"},{kind:"wrapping",lines:3,explicitLines:2},{kind:"maskBoundary"}]);
  const explicit = analyze([d],[{...actual("a"),lines:2}],[[1,1]]);
  assert.deepEqual(explicit.candidates[0].evidence,[{kind:"textRendering"}]);
});

test("duplicate sprites and sibling order need changed pixels in the intersection", () => {
  const a = {...actual("a"),sprite:"same"}, b = {...actual("b"),sprite:"same"};
  const design = [source("a"),source("b")];
  const [first,second] = analyze(design,[b,a],[[1,1]]).candidates;
  assert.equal(first.nodeId,"a");
  assert.equal(first.changed,1);
  assert.equal(second.changed,1);
  assert.deepEqual(first.evidence,[{kind:"order",other:"b"},{kind:"duplicateSprite",other:"b"}]);
  const separate = analyze(design,[b,{...a,x:3}],[[1,1],[5,1]]);
  assert.ok(!separate.candidates.some(c=>c.evidence.some(e=>e.kind==="order")));
  design[0].ui = {parentId:"panel"};
  const nested = analyze(design,[b,a],[[1,1]]);
  assert.ok(!nested.candidates.some(c=>c.evidence.some(e=>e.kind==="order")));
});

test("missing, hidden and unexpected layers are distinguished and candidates are bounded", () => {
  const design = Array.from({length:26},(_,i)=>source(String(i)));
  const result = analyze(design,[{...actual("0"),visible:false},{...actual("extra"),missing:true}],[[2,2]]);
  assert.equal(result.missingNodes.length,25);
  assert.equal(result.total,27);
  assert.equal(result.candidates.length,20);
  assert.deepEqual(result.candidates.slice(0,3).map(c=>c.evidence.map(e=>e.kind)),
    [["hidden"],["unexpectedLayer","missingAsset"],["missingLayer"]]);
});

test("inspect keeps raw projection data only for renders and compares the design viewport", async t => {
  const id = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(),"f2u-visual-")));
  t.after(()=>fs.rmSync(id,{recursive:true,force:true}));
  const assets = path.join(id,"Assets"), renders = path.join(id,"Library/Figma2Unity/Renders");
  fs.mkdirSync(assets);
  fs.mkdirSync(renders,{recursive:true});
  const manifestPath = path.join(assets,"manifest.json");
  const target = path.join(renders,"render.png");
  const png = new PNG({width:8,height:8});
  png.data.fill(0);
  fs.writeFileSync(manifestPath,JSON.stringify({rootBounds,referenceImage:"reference.png",layers:[source("a")]}));
  fs.writeFileSync(path.join(assets,"reference.png"),PNG.sync.write(png));
  png.data[(8+1)*4]=17;
  fs.writeFileSync(target,PNG.sync.write(png));
  const requests = [];
  const bridge = {
    requireUnity:()=>({id}),
    sendUnityCommand:async (_,req)=>{
      requests.push(req.payload);
      return {manifestPath,path:target,referenceDisabled:true,visualLayers:[actual("a")]};
    }
  };
  const args = {prefabPath:"Assets/UI.prefab",viewport:{width:16,height:9},threshold:16};
  assert.equal((await inspect(bridge,args,"render")).visualLayers.length,1);
  const diff = await inspect(bridge,args,"compare");
  assert.deepEqual(requests,[{prefabPath:args.prefabPath,...args.viewport},{prefabPath:args.prefabPath,dualBackground:true}]);
  assert.deepEqual(diff.backgrounds,["black"]);
  assert.equal(diff.changed,1);
  assert.equal(diff.analysis.candidates[0].changed,1);
  assert.ok(fs.existsSync(diff.diffPath));
  for (const key of ["diff","changedMask","visualLayers"]) assert.ok(!(key in diff));
  // 旧版单背景响应和新版双背景响应使用同一个比对入口。
  const whitePath = path.join(renders,"white.png");
  png.data.fill(255);
  png.data[4] = 0;
  fs.writeFileSync(whitePath,PNG.sync.write(png));
  bridge.sendUnityCommand = async () => ({manifestPath,path:target,whitePath,referenceDisabled:true,visualLayers:[actual("a")]});
  const dual = await inspect(bridge,args,"compare");
  assert.deepEqual(dual.backgrounds,["black","white"]);
  assert.deepEqual([dual.changed,dual.blackChanged,dual.whiteChanged],[2,1,1]);
});
