import assert from "node:assert/strict";
import { sourceId } from "../src/ids.js";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const rootDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const ONE_PIXEL_PNG =
  "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9Zl1sAAAAASUVORK5CYII=";

function jsonPost(url, body) {
  return fetch(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
}

function parseToolResult(result) {
  return JSON.parse(result.content[0].text);
}

async function startFakePlugin(baseUrl, token, clientId, fileKey = "file-key") {
  const register = await jsonPost(`${baseUrl}/plugin/register`, {
    token,
    clientId,
    fileKey,
    fileName: "Test Design",
  });
  assert.equal(register.status, 200);

  const controller = new AbortController();
  const done = (async () => {
    while (!controller.signal.aborted) {
      let response;
      try {
        response = await fetch(
          `${baseUrl}/plugin/poll?token=${token}&clientId=${clientId}&wait=2000`,
          { signal: controller.signal }
        );
      } catch {
        return;
      }

      if (response.status === 204) {
        continue;
      }

      if (response.status !== 200) {
        return;
      }

      const { command } = await response.json();
      let result;
      if (command.type === "list-pages") {
        result = { fileKey, pages: [{ pageId: "0:1", pageName: "Screens" }] };
      } else if (command.type === "resolve-id") {
        result = { fileKey, sourceId:command.payload.id, pageId:"0:1" };
      } else if (command.type === "check-screens") {
        result = { fileKey, screens: [{ nodeId: "1:1", name: "Home", pageId:"0:1" }] };
      } else if (command.type === "get-screen-details") {
        result = { nodes: [{ nodeId: command.payload.nodeId }], depth: command.payload.depth };
      } else if (command.type === "list-screens") {
        result = {
          fileKey,
          fileName: "Test Design",
          pages: [
            {
              pageId: "0:1",
              pageName: "Screens",
              screens: [
                {
                  nodeId: "1:1",
                  name: "Home",
                  type: "FRAME",
                  pageId: "0:1",
                  pageName: "Screens",
                  bounds: { x: 0, y: 0, width: 375, height: 812 },
                  textDigest: ["Home"],
                  fontFamilies: ["Inter"],
                },
              ],
            },
          ],
          totalScreens: 1,
          cursorReceived: command.payload.cursor,
        };
      } else if (command.type === "render-screens") {
        result = {
          items: [
            {
              nodeId: "1:1",
              name: "Home",
              width: 1,
              height: 1,
              pngBase64: ONE_PIXEL_PNG,
            },
          ],
        };
      } else if (command.type === "export-screen") {
        result = {
          nodeId: "1:1",
          nodeName: "Home",
          package: {
            schemaVersion: 2,
            exportedAt: new Date().toISOString(),
            fileKey,
            imageScale: 1,
            manifest: {
              sourcePageId: "0:1",
              selectedNodeId: "1:1",
              selectedNodeName: "Home",
              selectedNodeType: "FRAME",
              rootBounds: { x: 0, y: 0, width: 375, height: 812 },
              layers: [],
            },
            assets: [],
          },
        };
      } else {
        result = { ok: true };
      }

      await jsonPost(`${baseUrl}/plugin/result`, {
        token,
        clientId,
        requestId: command.requestId,
        ok: true,
        result,
      });
    }
  })().catch(() => {});

  return {
    async stop() {
      controller.abort();
      await done;
    },
  };
}

async function startFakeUnity(baseUrl, token, projectPath, capabilities) {
  const register = await jsonPost(`${baseUrl}/unity/register`, {
    token,
    projectPath,
    projectName: "FakeUnity",
    unityVersion: "2021.3",
  });
  assert.equal(register.status, 200);

  const controller = new AbortController();
  const done = (async () => {
    while (!controller.signal.aborted) {
      let response;
      try {
        response = await fetch(
          `${baseUrl}/unity/poll?token=${token}&projectPath=${encodeURIComponent(projectPath)}&wait=2000`,
          { signal: controller.signal }
        );
      } catch {
        return;
      }

      if (response.status === 204) {
        continue;
      }

      if (response.status !== 200) {
        return;
      }

      const { command } = await response.json();
      let result;
      if (command.type === "list-targets") {
        result = {
          projectPath,
          projectName: "FakeUnity",
          unityVersion: "2021.3",
          activeScene: "Main",
          prefabOnlyTarget: "@prefab-only",
          prefabSyncVersion: capabilities.version,
          prefabStructureVersion: capabilities.structure,
          importRecoveryVersion: capabilities.recovery,
          sceneDirty: false,
          canvases: [
            {
              canvasPath: "Main:Canvas",
              sceneName: "Main",
              hierarchyPath: "Canvas",
              renderMode: "ScreenSpaceOverlay",
              active: true,
            },
          ],
          existingRoots: [],
        };
      } else if (command.type === "audit-shared") {
        result = { total: 2, items: [{ path: "Shared/Sprites/a.png" }, { path: "Shared/Sprites/b.png" }] };
      } else if (["list-reusable-assets","catalog-assets","extract-component","cleanup-imports"].includes(command.type)) {
        result = { command: command.type, ...JSON.parse(command.payloadJson) };
      } else if (command.type === "list-imported") {
        result = { items: [], unreadable: [], folder: JSON.parse(command.payloadJson).outputFolder };
      } else if (command.type === "resume-batch") {
        const request = JSON.parse(command.payloadJson);
        capabilities.retry = request;
        result = {results:request.packages.map(packagePath => ({packagePath,success:true, state:"validated"}))};
      } else if (command.type === "import-batch") {
        const { packages, settings, jobId } = JSON.parse(command.payloadJson);
        // 模拟 Unity 在包之间检查取消标记，避免使用固定等待来制造时序。
        const marker = path.join(projectPath, "Library", "Figma2Unity", "Cancel", jobId);
        if (!settings.dryRun) {
          for (let i = 0; i < 250 && !fs.existsSync(marker); i++) {
            await new Promise((resolve) => setTimeout(resolve, 10));
          }
        }
        result = { results: packages.map((packagePath) => ({
          packagePath,
          dryRun: settings.dryRun,
          success: settings.dryRun && !settings.allowDirtyScene,
          state: fs.existsSync(marker) ? "skipped" : "validated",
        })) };
      } else if (command.type === "import-package") {
        const request = JSON.parse(command.payloadJson || "{}");
        if (request.settings?.approvedStructure) capabilities.receivedStructure = request.settings.approvedStructure;
        result = {
          packagePath: JSON.parse(command.payloadJson || "{}").packagePath,
          nodeId: "1:1",
          nodeName: "Home",
          success: true,
          dryRun: true,
          layerCount: 0,
          rootObjectPath: "Canvas/FigmaImport_Home_1_1",
          mergedProperties: ["node:1:2/x"],
          preservedProperties: ["node:1:2/text"],
        };
      } else {
        result = { ok: true };
      }

      // Unity 端实际用 resultJson 字符串回传，这里特意走同一条路径验证解析。
      await jsonPost(`${baseUrl}/unity/result`, {
        token,
        projectPath,
        requestId: command.requestId,
        ok: true,
        resultJson: JSON.stringify(result),
      });
    }
  })().catch(() => {});

  return {
    async stop() {
      controller.abort();
      await done;
    },
  };
}

test("AI can list, render, export, and import through MCP", async (t) => {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(), "figma2unity-e2e-"));
  const projectPath = path.join(dataDir, "UnityProject");
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: ["src/server.js"],
    cwd: rootDir,
    env: {
      ...process.env,
      FIGMA2UNITY_DATA_DIR: dataDir,
      FIGMA2UNITY_BRIDGE_PORT: "0", FIGMA2UNITY_LEGACY:"1",
    },
    stderr: "pipe",
  });

  const client = new Client({ name: "figma2unity-e2e", version: "1.0.0" });
  t.after(async () => {
    await client.close();
  });

  await client.connect(transport);

  const status = parseToolResult(await client.callTool({ name: "figma2unity_status", arguments: { includeToken: true } }));
  const port = status.bridge.port;
  const token = status.pairing.token;
  assert.equal(port > 0, true);
  assert.equal(token.length >= 24, true);

  const baseUrl = `http://127.0.0.1:${port}`;
  const plugin = await startFakePlugin(baseUrl, token, "fake-plugin");
  const capabilities = { version: 1 };
  const unity = await startFakeUnity(baseUrl, token, projectPath, capabilities);
  t.after(async () => {
    await plugin.stop();
    await unity.stop();
  });

  const call = async (name, args = {}) => parseToolResult(await client.callTool({
    name: "figma2unity_" + name, arguments: args,
  }));
  const pages = await call("list_pages");
  const audit = await call("audit_shared", { projectPath, outputFolder: "Assets/Imports", assetNames: ["a.png", "gone.png"] });
  assert.equal(audit.total, 2);
  assert.deepEqual(audit.items, [{ path: "Shared/Sprites/a.png" }]);
  assert.deepEqual(audit.notFound, ["gone.png"]);
  // 默认必须预检。拒绝没有明确范围、摘要或混合目标的清理。
  const cleanup = {projectPath,outputFolder:"Assets/Imports"};
  const preview = await call("cleanup_imports",cleanup);
  assert.equal(preview.command,"cleanup-imports");
  assert.equal(preview.apply,false);
  assert.equal(preview.projectPath,projectPath);
  const assetNames = ["u_123456789abcdef0.png"];
  const manifestPaths = ["Assets/Imports/doc/node/manifest.json"];
  const apply = {...cleanup,version:"b".repeat(64),dryRun:false};
  assert.equal((await call("cleanup_imports",{...apply,assetNames})).apply,true);
  assert.deepEqual((await call("cleanup_imports",{...apply,manifestPaths})).manifestPaths,manifestPaths);
  for (const args of [apply,{...cleanup,dryRun:false,assetNames},{...apply,assetNames,manifestPaths},
    {...apply,assetNames:["../bad.png"]},{...apply,manifestPaths:["Assets/../manifest.json"]},
    {...apply,assetNames:[...assetNames,...assetNames]},{...cleanup,projectPath:undefined}]) {
    assert.equal((await client.callTool({name:"figma2unity_cleanup_imports",arguments:args})).isError,true);
  }
  // 复用查询只发送指定的工程、设计资源及分页参数。
  const catalog = await call("catalog_assets", {projectPath, outputFolder:"Assets/UI", kind:"family", query:"Size"});
  assert.equal(catalog.command,"catalog-assets");
  assert.equal(catalog.kind,"family");
  assert.equal(catalog.query,"Size");
  const source = { projectPath, prefabPath: "Assets/Design/View.prefab" };
  const extraction = {...source,nodeId:"part"};
  assert.equal((await call("extract_component",extraction)).apply,false);
  assert.equal((await call("extract_component",{...extraction,version:"a".repeat(64),dryRun:false})).apply,true);
  assert.equal((await client.callTool({name:"figma2unity_extract_component",arguments:{...extraction,dryRun:false}})).isError,true);
  assert.deepEqual(await call("list_reusable_assets", source), {
    command: "list-reusable-assets", prefabPath: source.prefabPath, offset: 0, limit: 50,
  });
  assert.equal((await call("list_reusable_assets", { ...source, offset: 10, limit: 5 })).offset, 10);
  for (const change of [{ projectPath: undefined }, { prefabPath: "Packages/UI.prefab" },
    { offset: -1 }, { limit: 101 }, { limit: 0 }]) {
    const invalid = await client.callTool({ name: "figma2unity_list_reusable_assets", arguments: { ...source, ...change } });
    assert.equal(invalid.isError, true);
  }
  assert.equal(pages.pages[0].pageId, "0:1");
  const plan = {
    schemaVersion: 1, documentId: pages.documentId, targetCanvasPath: "Main:Canvas", savePrefab: true,
    screens: [
      { nodeId: "1:1", name: "Home", action: "create", reason: "正式主界面" },
      { nodeId: "1:3", name: "Home v1", action: "skip", reason: "旧稿" },
      { nodeId: "1:4", name: "Home B", action: "review", reason: "方案未确定" },
    ],
  };
  const id = sourceId("file-key","P","0:1");
  const resolved = await call("resolve_id",{id,projectPath});
  assert.equal(resolved.clientId,"fake-plugin");
  assert.equal(resolved.documentId,pages.documentId);
  assert.deepEqual(resolved.history.items,[]);
  const planResult = await call("validate_plan", { plan,sourceId:id });
  assert.equal(planResult.batches[0].exportArgs.sourceId,id);
  const otherPage = sourceId("file-key","P","0:2");
  assert.equal((await call("validate_plan",{plan,sourceId:otherPage})).valid,false);
  assert.equal((await call("validate_plan",{plan,sourceId:sourceId("file-key","N","1:3")})).valid,false);
  assert.equal(planResult.valid, true);
  assert.deepEqual(planResult.batches[0].exportArgs.nodeIds, ["1:1"]);
  assert.equal(planResult.batches[0].preflightArgs.dryRun, true);
  assert.equal(planResult.batches[0].preflightArgs.overwrite, false);
  assert.equal(planResult.deferred.length, 2);
  const isolated = await call("validate_plan", { plan: { ...plan, targetCanvasPath: "@prefab-only" } });
  assert.equal(isolated.valid, true);
  assert.equal(isolated.batches[0].preflightArgs.targetCanvasPath, "@prefab-only");
  assert.equal(fs.existsSync(path.join(projectPath, "Library")), false);
  for (const change of [
    { documentId: "wrong-file" },
    { targetCanvasPath: "Other:Canvas" },
    { targetCanvasPath: "@prefab-only", savePrefab: false },
    { screens: [plan.screens[0], plan.screens[0]] },
    { screens: [{ ...plan.screens[0], name: "Renamed" }] },
    { screens: [{ ...plan.screens[0], action: "update" }] },
  ]) {
    const invalid = await call("validate_plan", { plan: { ...plan, ...change } });
    assert.equal(invalid.valid, false);
    assert.equal(invalid.batches.length, 0);
  }
  const noReason = { ...plan, screens: [{ ...plan.screens[0], reason: "  " }] };
  assert.equal((await client.callTool({ name: "figma2unity_validate_plan", arguments: { plan: noReason } })).isError, true);
  const screens = await call("list_screens", { pageId: "0:1", cursor: "test-cursor" });
  assert.equal(screens.cursorReceived, "test-cursor");
  const details = await call("get_screen_details", { nodeId: "1:1", depth: 2 });
  assert.equal(details.nodes[0].nodeId, "1:1");
  assert.equal(details.depth, 2);
  assert.equal(screens.pages[0].screens[0].nodeId, "1:1");
  assert.equal(screens.pages[0].screens[0].name, "Home");

  const rendered = await client.callTool({
    name: "figma2unity_render_screens",
    arguments: { nodeIds: ["1:1"], scale: 0.25 },
  });
  assert.equal(rendered.content.some((item) => item.type === "image"), true);

  const exported = parseToolResult(
    await client.callTool({
      name: "figma2unity_export_screens",
      arguments: { projectPath, nodeIds: ["1:1"], scale: 1 },
    })
  );
  assert.equal(exported.packages.length, 1);
  assert.equal(fs.existsSync(exported.packages[0].path), true);
  assert.equal(exported.packages[0].path.includes(path.join("Library", "Figma2Unity", "Outbox")), true);
  assert.equal(exported.packages[0].identity, "fileKey");
  assert.equal((await call("export_screens",{...planResult.batches[0].exportArgs, sourceId:otherPage})).packages.length,0);
  assert.equal((await call("export_screens",planResult.batches[0].exportArgs)).packages.length,1);
  // 旧导出器会忽略新参数，服务必须核对合成结果，避免悄悄退回未合成的包。
  const unsupported = await call("export_screens", {
    projectPath, nodeIds: ["1:1"], bakeBackgroundThrough: "1:2",
  });
  assert.equal(unsupported.packages.length, 0);
  assert.equal(unsupported.errors.length, 1);
  assert.match(JSON.stringify(unsupported.errors), /did not confirm background baking/);
  assert.equal((await call("list_imported", { projectPath })).folder, "Assets/FigmaImports");
  const local = await startFakePlugin(baseUrl, token, "local-plugin", "figma-local-file");
  t.after(() => local.stop());
  const exportLocal = (documentAlias) => call("export_screens", {
    projectPath, clientId: "local-plugin", nodeIds: ["1:1"], documentAlias,
  });
  const bySession = (await exportLocal()).packages[0];
  const byAlias = (await exportLocal("game")).packages[0];
  assert.equal(bySession.identity, "session");
  assert.equal(byAlias.identity, "alias");
  assert.notEqual(bySession.path, byAlias.path);
  assert.notEqual(bySession.documentId, byAlias.documentId);
  assert.equal(JSON.parse(fs.readFileSync(byAlias.path, "utf8")).manifest.fileKey, "local-game");
  assert.equal(JSON.parse(fs.readFileSync(bySession.path, "utf8")).manifest.fileKey, bySession.documentId);

  const targets = parseToolResult(
    await client.callTool({ name: "figma2unity_list_unity_targets", arguments: { projectPath } })
  );
  assert.equal(targets.canvases[0].canvasPath, "Main:Canvas");

  const imported = parseToolResult(
    await client.callTool({
      name: "figma2unity_import_packages",
      arguments: {
        projectPath,
        packages: [exported.packages[0].path],
        targetCanvasPath: "Main:Canvas",
        dryRun: true,
      },
    })
  );
  assert.equal(imported.results[0].success, true);
  assert.equal(imported.results[0].rootObjectPath, "Canvas/FigmaImport_Home_1_1");
  const options = { ...isolated.batches[0].preflightArgs, packages: [exported.packages[0].path] };
  assert.equal((await call("import_packages", options)).results[0].success, true);
  // 旧桥仍能新建页面，但更新必须由支持逐层合并的编辑器处理。
  const update = { ...options, overwrite: true };
  assert.equal((await client.callTool({ name: "figma2unity_import_packages", arguments: update })).isError, true);
  capabilities.version = 2;
  const approval = "b".repeat(64);
  assert.equal((await client.callTool({name:"figma2unity_import_packages",
    arguments:{...options,approvedReorder:approval}})).isError,true);
  assert.equal((await client.callTool({name:"figma2unity_import_packages",
    arguments:{...update,approvedReorder:approval,packages:[...options.packages,...options.packages]}})).isError,true);
  // 缺少新能力、重复令牌、批量更新均须在发送导入命令前拒绝。
  const structural = { ...update, approvedStructure: approval };
  for (const args of [structural, { ...structural, overwrite:false }, { ...structural, approvedReorder:approval },
    { ...structural, packages: [...options.packages,...options.packages] }])
    assert.equal((await client.callTool({name:"figma2unity_import_packages",arguments:args})).isError,true);
  capabilities.structure = 1;
  assert.equal((await call("import_packages",structural)).results[0].success,true);
  assert.equal(capabilities.receivedStructure,approval);
  const merged = (await call("import_packages", update)).results[0];
  assert.deepEqual(merged.mergedProperties, ["node:1:2/x"]);
  assert.deepEqual(merged.preservedProperties, ["node:1:2/text"]);
  assert.equal((await client.callTool({ name: "figma2unity_import_packages",
    arguments: { ...update, targetCanvasPath: "Main:Canvas" } })).isError, true);
  assert.equal((await client.callTool({ name: "figma2unity_import_packages",
    arguments: { ...options, savePrefab: false } })).isError, true);

  const second = path.join(projectPath, "other.figma2unity.json");
  fs.copyFileSync(exported.packages[0].path, second);
  const batch = { projectPath, packages: [exported.packages[0].path, second], targetCanvasPath: "Main:Canvas" };
  const checked = await call("import_packages", { ...batch, dryRun: true });
  assert.equal(checked.status, "completed");
  assert.deepEqual(checked.results.map((item) => item.packagePath), batch.packages);
  assert.ok(checked.results.every((item) => item.state === "validated"));

  const started = await call("import_packages", { ...batch, background: true });
  assert.equal(started.status, "running");
  const jobId = started.jobId;
  assert.equal((await call("cancel", { jobId })).cancellationRequested, true);
  let job;
  for (let i = 0; i < 100; i++) {
    job = await call("job_status", { jobId });
    if (job.status === "cancelled") break;
    await new Promise((resolve) => setTimeout(resolve, 20));
  }
  assert.equal(job.status, "cancelled");
  assert.ok(job.result.results.every((item) => item.state === "skipped"));
  assert.equal(fs.existsSync(path.join(projectPath, "Library", "Figma2Unity", "Cancel", jobId)), false);
  const repeated = await client.callTool({ name: "figma2unity_cancel", arguments: { jobId } });
  assert.equal(repeated.isError, true);
  assert.equal((await call("job_status", { jobId })).status, "cancelled");

  // 服务内存里没有这个任务，模拟重启后依赖工程内的逐包记录。
  const previous = "b72cb69c-684a-4893-a13b-fe5cff7f23b4";
  const dir = path.join(projectPath,"Library","Figma2Unity","Imports");
  fs.mkdirSync(dir,{recursive:true});
  const file = path.join(dir,previous+".json");
  fs.writeFileSync(file,JSON.stringify({id:previous,version:1,entries:[
    {state:"imported",input:"hidden"}, {state:"unconfirmed"}]}));
  const found = await call("job_status",{projectPath});
  assert.equal(found.imports[0].jobId,previous);
  const saved = await call("job_status",{projectPath,jobId:previous});
  assert.equal(saved.status,"checkpoint");
  assert.equal(saved.checkpoint.completed,1);
  assert.deepEqual(saved.checkpoint.entries,[{index:0,state:"imported"},{index:1,state:"unconfirmed"}]);
  const retry = { ...batch, resumeJobId:previous };
  assert.equal((await client.callTool({name:"figma2unity_import_packages",arguments:retry})).isError,true);
  assert.equal(capabilities.retry,undefined);
  capabilities.recovery = 1;
  assert.equal((await call("import_packages",retry)).dryRun,true);
  assert.equal(capabilities.retry.resumeJobId,previous);
  assert.equal(capabilities.retry.recoveryVersion,1);
  assert.notEqual(capabilities.retry.jobId,previous);
  assert.deepEqual(capabilities.retry.packages,batch.packages);
  fs.writeFileSync(file,"{}");
  assert.equal((await client.callTool({name:"figma2unity_import_packages",arguments:retry})).isError,true);
});
