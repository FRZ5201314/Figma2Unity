import assert from "node:assert/strict";
import fs from "node:fs";
import test from "node:test";
import { planSchema, validatePlan } from "../src/plan.js";

test("the documented ImportPlan example conforms to the MCP schema", () => {
  // 直接校验用户会复制的示例，避免协议升级后说明文档失效。
  const doc = fs.readFileSync(new URL("../README.md", import.meta.url), "utf8");
  const section = doc.split("## Legacy import plan example")[1];
  const json = section.split("```json")[1].split("```")[0];
  const plan = planSchema.parse(JSON.parse(json));
  assert.equal(plan.schemaVersion, 1);
});

test("removal review checks same-document ids including unselected pages", async () => {
  const plan=planSchema.parse({schemaVersion:1,documentId:"doc",targetCanvasPath:"@prefab-only",savePrefab:true,
    screens:[{nodeId:"new",name:"N",action:"create",reason:"new screen"}]});
  const bridge={
    requirePlugin:()=>({id:"figma",fileKey:"doc"}), requireUnity:()=>({id:"unity"}),
    sendUnityCommand:async(_,{type})=>type==="list-targets"?{prefabOnlyTarget:"@prefab-only"}:
      {items:["old","missing"].map(selectedNodeId=>({fileKey:"doc",selectedNodeId})).concat({fileKey:"other",selectedNodeId:"unrelated"})},
    sendPluginCommand:async(_,{payload})=>({fileKey:"doc",screens:payload.nodeIds.filter(id=>id!=="missing").map(nodeId=>({nodeId,name:"N"}))}),
  };
  assert.deepEqual((await validatePlan(bridge,{plan})).missingScreens,[]);
  const result=await validatePlan(bridge,{plan,checkRemoved:true});
  assert.equal(result.valid,true);
  assert.deepEqual(result.missingScreens,["missing"]);
});

test("mixed shop plan separates authorized updates from new nodes and defers variants", async () => {
  const screens = [
    { nodeId: "1:1", name: "商城首页", action: "update", reason: "已有同源清单且用户要求更新" },
    { nodeId: "1:2", name: "购买确认", action: "create", reason: "购买流程弹窗" },
    { nodeId: "1:3", name: "空状态", action: "variant", reason: "同页状态" },
    { nodeId: "1:4", name: "商品卡片", action: "reuse", reason: "通用组件" },
  ];
  // 只允许查询命令，不能在计划校验阶段产生导出或导入。
  const target = { canvases: [{ canvasPath: "Main:Canvas" }], prefabOnlyTarget: "@prefab-only", prefabSyncVersion: 2 };
  const previous = { fileKey: "shop", selectedNodeId: "1:1", hasBaseline: true };
  const bridge = {
    requirePlugin: () => ({ id: "figma", fileKey: "shop" }),
    requireUnity: () => ({ id: "project" }),
    sendUnityCommand: async (_, { type }) => {
      if (type === "list-targets") return target;
      assert.equal(type, "list-imported");
      return { items: [previous, { fileKey: "other", selectedNodeId: "1:2" }] };
    },
    sendPluginCommand: async (_, { type, payload }) => {
      assert.equal(type, "check-screens");
      assert.deepEqual(payload.nodeIds, ["1:1", "1:2"]);
      return { fileKey: "shop", screens };
    },
  };
  const plan = planSchema.parse({ schemaVersion: 1, documentId: "shop", screens, targetCanvasPath: "@prefab-only", savePrefab: true });
  assert.equal((await validatePlan(bridge, { plan })).valid, false);
  assert.equal((await validatePlan(bridge, { plan: { ...plan, targetCanvasPath: "Main:Canvas" }, allowUpdate: true })).valid, false);
  target.prefabSyncVersion = 1;
  assert.equal((await validatePlan(bridge, { plan, allowUpdate: true })).valid, false);
  target.prefabSyncVersion = 2;
  previous.hasBaseline = false;
  assert.equal((await validatePlan(bridge, { plan, allowUpdate: true })).valid, false);
  previous.hasBaseline = true;
  const result = await validatePlan(bridge, { plan, allowUpdate: true });
  assert.equal(result.valid, true);
  assert.equal(result.deferred.length, 2);
  assert.deepEqual(result.batches.map((batch) => batch.exportArgs.nodeIds), [["1:2"], ["1:1"]]);
  assert.deepEqual(result.batches.map((batch) => batch.preflightArgs.overwrite), [false, true]);
});
