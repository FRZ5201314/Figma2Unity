import test from "node:test";
import assert from "node:assert/strict";
import { PNG } from "pngjs";
import { analyzeScreen, recipeSchema, visualDistance } from "../src/semantic.js";
import { comparePixels } from "../src/inspection.js";

test("dynamic keys are unique and percentages require an explicit slider", () => {
  const track = {nodeId:"a",role:"Slider",stateId:"b",bindingKey:"load"};
  const text = {nodeId:"c",bindingKey:"label",percentOf:"load",fallbackFontGuid:"a".repeat(32)};
  assert.ok(recipeSchema.safeParse({layers:[text,track]}).success);
  for (const bad of [{bindingKey:"load"},{percentOf:"missing"},{fallbackFontGuid:"Assets/font.asset"},{shared:true}])
    assert.equal(recipeSchema.safeParse({layers:[track,{...text,...bad}]}).success,false);
});

function pixels(color, width = 8, height = 8) {
  const img = new PNG({ width, height });
  for (let i=0; i<img.data.length; i+=4) img.data.set(color, i);
  return img;
}
const rect = { x: 0, y: 0, width: 8, height: 8 };
const node = (nodeId, parentId, name = nodeId, type = "FRAME", bounds = rect) =>
  ({ nodeId, parentId, name, type, bounds });
const root = { ...node("root","","UI","FRAME",{...rect,width:40,height:30}), clipsContent: true };
const asset = (nodeId, name, bounds) => ({...node(nodeId,"section",name,"FRAME",bounds), ancestorPath:["切图"]});

// 两页游标模拟，使用真实 PNG 编解码和不同位置的投影。
function analyze(nodes, assets, images = {}) {
  const bridge = {
    async sendPluginCommand(_, {type,payload}) {
      if (type === "get-screen-details") return {nodes:[root,...nodes]};
      if (type === "list-screens") return payload.cursor ? { pages:[{screens:assets}] }
        : {pages:[{screens:[root]}], nextCursor:"2"};
      assert.equal(type,"render-screens");
      assert.ok(payload.nodeIds.length <= 10);
      return {items:payload.nodeIds.map(nodeId => ({
        nodeId, pngBase64:PNG.sync.write(images[nodeId] || pixels([0,0,0,255])).toString("base64"),
        renderBounds:images[nodeId]?.bounds,
      }))};
    },
  };
  return analyzeScreen(bridge, {}, {nodeId:"root", pageId:"p"});
}

test("premultiplied samples and visual diff respect alpha, dimensions and threshold", () => {
  const a = pixels([255,0,0,0]), b = pixels([0,128,255,0]);
  assert.equal(visualDistance(a,b),0);
  const c = pixels([0,0,0,255]);
  c.data[0] = 16;
  c.data[5] = 17;
  const result = comparePixels(a,c,16,true);
  assert.equal(result.changed,1);
  assert.equal(result.changedRatio,1/64);
  assert.equal(result.mae,33/192);
  assert.equal(result.topRegions[0].changed,1);
  assert.throws(() => comparePixels(a,pixels([0,0,0,255],9),1,false),/dimensions/);
});

test("recipe validates state pairs, roles, viewport and strict fields", () => {
  const recipe = layer => recipeSchema.safeParse({layers:[{nodeId:"a",...layer}]}).success;
  assert.ok(recipe({role:"Toggle",stateId:"b",group:"tabs",selected:true}));
  assert.ok(recipe({role:"Slider",stateId:"fill",value:.6}));
  for (const layer of [{role:"Toggle"},{role:"Image",stateId:"b"},{role:"Button",selected:true},
    {role:"ScrollRect",viewportHeight:-1},{role:"Slider",value:2},{unknown:"x"}])
    assert.equal(recipe(layer),false);
});

test("cropped silhouette pairs a misnamed icon and flags a possible scene backdrop", async () => {
  const shadow = pixels([0,0,0,0],12,14);
  shadow.bounds = {x:-1,y:-4,width:12,height:14};
  const normal = pixels([255,0,0,255]);
  PNG.bitblt(normal,shadow,0,0,8,8,1,4);
  const result = await analyze([{...node("bg","root","scene","RECTANGLE",root.bounds), imageFill:true},
    node("bad","root","Wrong name")], [asset("normal","返回-默认"),asset("alt","返回-悬停")],
    {bad:shadow,normal,alt:pixels([0,255,255,255])});
  assert.equal(result.suggestedMode,"overlay");
  assert.deepEqual(result.overlayExclude,["bg"]);
  assert.equal(result.recipe.layers[0].sourceId,"normal");
  assert.equal(result.recipe.layers[0].stateId,"alt");
  assert.equal(result.recipe.layers[0].role,"Button");
});

test("ambiguous assets and text-bearing panels cannot be silently replaced", async () => {
  const nodes = [node("candidate","root")];
  const duplicate = await analyze(nodes,[asset("a","icon"),asset("b","icon")]);
  assert.equal(duplicate.review.length,1);
  assert.equal(duplicate.recipe.layers.length,0);
  const panel = await analyze([...nodes,{...node("title","candidate","text","TEXT"),text:"中文"}],[asset("a","panel")]);
  assert.equal(panel.review[0].reason,"text-mismatch");
  assert.equal(panel.recipe.layers.length,0);
});

test("nested matches preserve only the outer asset and infer overflowing scroll content", async () => {
  const nested = await analyze([node("a","root"),node("b","a"),node("c","b")],[asset("icon","icon")]);
  assert.deepEqual(nested.recipe.layers.map(l => l.nodeId),["a"]);
  const scroll = await analyze([{...node("clip","root"),clipsContent:true},node("body","clip","content","GROUP",{...rect,height:30})],[]);
  assert.equal(scroll.recipe.layers[0].viewportHeight,8);
  assert.equal(scroll.recipe.layers[0].role,"ScrollRect");
});

test("anchors are opt-in and slider followers keep driven geometry", () => {
  const layer={nodeId:"a",anchorX:"MIN",anchorY:"SCALE"};
  assert.ok(recipeSchema.safeParse({responsive:true,layers:[layer]}).success);
  assert.ok(!recipeSchema.safeParse({layers:[layer]}).success);
  assert.ok(!recipeSchema.safeParse({responsive:true,layers:[{...layer,followSlider:"b"}]}).success);
});
