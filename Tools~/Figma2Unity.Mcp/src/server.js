#!/usr/bin/env node
import fs from "node:fs";
import path from "node:path";

import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { z } from "zod";

import { inspect } from "./inspection.js";
import { parseSource, history } from "./ids.js";
import { Bridge } from "./bridge.js";
import { run } from "./service.js";
import { checkpoint, recentImports } from "./recovery.js";
// 兼容进程使用独立版本号，防止静默复用错误的工具表。
const legacy = process.env.FIGMA2UNITY_LEGACY === "1" ? await import("./legacy.js") : null;
const VERSION = legacy ? "0.5.0-legacy" : "0.5.0";
const bridge = new Bridge({ version: VERSION, legacy: !!legacy });

function text(value) {
  let payload = value;
  if (payload === undefined) {
    payload = null;
  }

  return {
    type: "text",
    text: typeof payload === "string" ? payload : JSON.stringify(payload, null, 2),
  };
}

function ok(value, extraContent = []) {
  return { content: [text(value), ...extraContent] };
}

function fail(error) {
  return {
    content: [text(`Error: ${error && error.message ? error.message : String(error)}`)],
    isError: true,
  };
}

function withErrors(handler) {
  return async (args, extra) => {
    try {
      return await handler(args, extra);
    } catch (error) {
      return fail(error);
    }
  };
}

// 每个 stdio 连接单独协商 MCP 协议，共享 Bridge 中的排队、配对和任务。
function createServer() {
const server = new McpServer({ name: "figma2unity", version: VERSION });
const projectPathSchema = z
  .string()
  .optional()
  .describe("Unity project path. Omit when exactly one Unity editor is connected.");

server.registerTool(
  "figma2unity_status",
  {
    title: "Figma2Unity bridge status",
    description:
      "Show connected Unity editors, local service and recent jobs. FigmaBridge connects separately.",
    inputSchema: legacy ? {
      includeToken: z
        .boolean()
        .optional()
        .default(false)
        .describe("Only request the pairing token explicitly for manual pairing. Prefer Unity's Copy pairing info."),
    } : {},
  },
  withErrors(async (args) => {
    // 常规状态检查不让配对凭据进入智能体上下文或 CLI 日志。
    return ok(bridge.getStatus({ includeToken: !!legacy && args.includeToken === true }));
  })
);

const sourceSchema = z.string().trim().min(1).max(2048).describe("Exact F2U-F, F2U-P or F2U-N ID copied from Figma.");
if (legacy) legacy.registerLegacy(server,bridge,{projectPathSchema,sourceSchema,ok,text,withErrors});

server.registerTool(
  "figma2unity_list_unity_targets",
  {
    title: "List Unity import targets",
    description:
      "List Unity canvases and existing roots. Use canvasPath to modify a scene, or prefabOnlyTarget with savePrefab=true to generate assets without modifying the scene or global font mapping.",
    inputSchema: {
      projectPath: projectPathSchema,
    },
  },
  withErrors(async (args) => {
    const unity = bridge.requireUnity(args.projectPath);
    const result = await bridge.sendUnityCommand(
      unity,
      { type: "list-targets", payload: {} },
      60000
    );
    return ok(result);
  })
);

for (const [tool, mode, description] of [
  ["render_unity", "render", "Render on black with the reference disabled except for referenceOnly previews. Optionally resize the page using viewport. Check visualLayers for top-left pixel bounds, clipping and TMP layout."],
  ["get_diagnostics", "diagnostics", "Inspect actual prefab controls, nested components, missing sprites and text decisions."],
  ["compare_screens", "compare", "Compare the original size to its 1x reference on black and white. Check backgrounds for legacy black-only results. Save a diff PNG and rank layer candidates. Counts on overlapping layers are not additive."],
]) {
  server.registerTool("figma2unity_" + tool, {
    description,
    inputSchema: { projectPath: projectPathSchema, prefabPath: z.string().min(1),
      ...(mode === "render" ? { viewport: z.object({width:z.number().int().min(1).max(8192),height:z.number().int().min(1).max(8192)}).strict().optional() } : {}),
      ...(mode === "compare" ? { threshold: z.number().int().min(0).max(255).default(16) } : {}) },
  }, withErrors(async args => ok(await inspect(bridge, args, mode))));
}

server.registerTool(
  "figma2unity_list_imported",
  {
    title: "List imported Figma manifests",
    description: "Read Unity import history, optionally filtered by sourceId even with Figma offline. unknownPage holds legacy records. Inspect unreadable paths.",
    inputSchema: {
      sourceId: sourceSchema.optional(),
      projectPath: projectPathSchema,
      outputFolder: z.string().min(1).optional().default("Assets/FigmaImports"),
    },
  },
  withErrors(async ({ projectPath, outputFolder, sourceId }) => {
    const ref = sourceId && parseSource(sourceId);
    const report = await bridge.sendUnityCommand(bridge.requireUnity(projectPath),
      { type: "list-imported", payload: { outputFolder } }, 60000);
    return ok(ref ? history(report,ref) : report);
  })
);

server.registerTool("figma2unity_audit_shared", {
  description: "Read-only scan of saved Assets, manifests and sync records. Audit FigmaImports to compare the common library and its direct modules. Check duplicateBytes, identicalPaths, incomplete, unreadable and integrity. Matching bytes never authorize deletion. Filter by assetNames for retired sprites.",
  inputSchema: {
    projectPath: z.string().trim().min(1), outputFolder: z.string().min(1),
    assetNames: z.array(z.string().min(1)).min(1).max(100).optional(),
  },
}, withErrors(async ({ projectPath, outputFolder, assetNames }) => {
  const report = await bridge.sendUnityCommand(bridge.requireUnity(projectPath),
    { type: "audit-shared", payload: { outputFolder } }, 120000);
  // 同名过滤只缩减返回结果，所有候选仍按整个工程查引用。
  if (assetNames) {
    const wanted = new Set(assetNames);
    report.items = report.items.filter(item => wanted.has(path.posix.basename(item.path)));
    report.notFound = assetNames.filter(name => !report.items.some(item => path.posix.basename(item.path) === name));
  }
  return ok(report);
}));

// 清理与导入复用同一工程队列。只允许按明确的清单或文件名执行，禁止整目录清空。
server.registerTool("figma2unity_cleanup_imports", {
  description: "Preview unused managed shared assets, or pass exact manifestPaths from list_imported to retire unchanged prefab-only imports. Review candidates, runtime loads and user approval. To quarantine, pass the exact assetNames or manifestPaths, version and dryRun=false. Re-scan shared assets after retiring pages. Never cleans scenes or arbitrary folders.",
  inputSchema: {
    projectPath: z.string().trim().min(1).refine(p=>path.isAbsolute(p),"Use the absolute Unity projectPath from status."),
    outputFolder: z.string().regex(/^Assets\/[^\\:]+$/),
    assetNames: z.array(z.string().regex(/^[A-Za-z0-9_]+\.(png|prefab|asset)$/)).min(1).max(100).optional(),
    manifestPaths: z.array(z.string().regex(/^Assets\/[^\\:]+\/manifest\.json$/)).min(1).max(50).optional(),
    dryRun: z.boolean().default(true),
    version: z.string().regex(/^[a-f0-9]{64}$/).optional(),
  },
  annotations: { destructiveHint: true, openWorldHint: false },
}, withErrors(async ({projectPath,outputFolder,assetNames,manifestPaths,dryRun,version}) => {
  if (assetNames && manifestPaths) throw new Error("Preview pages and shared assets separately.");
  const selected = assetNames || manifestPaths || [];
  if (new Set(selected).size !== selected.length) throw new Error("Duplicate cleanup target.");
  if ([outputFolder,...(manifestPaths || [])].some(p => p.split("/").some(s => !s || s === "." || s === "..")))
    throw new Error("Invalid cleanup path.");
  if (!dryRun && (!selected.length || !version)) throw new Error("Preview cleanup and select exact candidates first.");
  const unity = bridge.requireUnity(projectPath);
  return ok(await bridge.sendUnityCommand(unity, {
    type:"cleanup-imports", payload:{projectPath:unity.id,outputFolder,assetNames,manifestPaths,version,apply:!dryRun},
  }, 240000));
}));

// 默认预检，实际写入必须回传当前内容版本。
server.registerTool("figma2unity_extract_component", {
  description: "Preview a self-contained composite from one saved design layer and its children. Pass the returned version with dryRun=false to save a new shared Prefab. Never replaces the page.",
  inputSchema: {
    projectPath: z.string().trim().min(1), prefabPath: z.string().regex(/^Assets\/.+\.prefab$/i),
    nodeId: z.string().min(1), dryRun: z.boolean().default(true),
    version: z.string().regex(/^[a-f0-9]{64}$/).optional(),
  },
}, withErrors(async ({projectPath,prefabPath,nodeId,dryRun,version}) => {
  if (!dryRun && !version) throw new Error("Preview extraction first.");
  return ok(await bridge.sendUnityCommand(bridge.requireUnity(projectPath),
    { type:"extract-component", payload:{prefabPath,nodeId,version,apply:!dryRun} },60000));
}));

// 跨页目录按已保存的清单限定范围，保留无法读取的页面。
server.registerTool("figma2unity_catalog_assets", {
  description: "Read a cross-screen catalog of components, sprites, TMP fonts and Figma variant families under an import root. Filter by kind or query. Follow nextOffset and check unreadable, skipped and usage counts.",
  inputSchema: {
    projectPath: z.string().trim().min(1), outputFolder: z.string().trim().min(1),
    kind: z.enum(["all","component","sprite","font","family"]).default("all"),
    query: z.string().trim().max(128).default(""),
    offset: z.number().int().min(0).max(2147483647).default(0),
    limit: z.number().int().min(1).max(100).default(25),
  },
}, withErrors(async ({ projectPath, ...payload }) => ok(await bridge.sendUnityCommand(
  bridge.requireUnity(projectPath), { type: "catalog-assets", payload }, 120000
))));

// 一次只读取指定的设计 Prefab，避免日常查找触发全工程引用扫描。
server.registerTool("figma2unity_list_reusable_assets", {
  description: "Read a saved design Prefab's layers, reusable component paths, sprite slots and TMP fonts. Component defaults can differ from instance sprites. Follow nextOffset while hasMore. Does not create missing screens or bind events.",
  inputSchema: {
    projectPath: z.string().trim().min(1), prefabPath: z.string().regex(/^Assets\/.+\.prefab$/i),
    offset: z.number().int().min(0).max(2147483647).default(0),
    limit: z.number().int().min(1).max(100).default(50),
  },
}, withErrors(async ({ projectPath, prefabPath, offset, limit }) => ok(await bridge.sendUnityCommand(
  bridge.requireUnity(projectPath), { type: "list-reusable-assets", payload: { prefabPath, offset, limit } }, 60000
))));

server.registerTool(
  "figma2unity_import_packages",
  {
    title: "Import offline packages into Unity",
    description:
      "Preflight all packages together, then import into a target canvas. Use dryRun=true to preview paths and conflicts without writing. Review syncStatus, changedLayers, removedLayers, retiredAssets, localPrefabChanges, mergedProperties, preservedProperties and mergeConflicts. Unchanged Prefabs skip writes. Conflicts block the batch. Only enable overwrite for authorized prefab-only updates.",
    inputSchema: {
      projectPath: projectPathSchema,
      packages: z.array(z.string()).min(1).max(50).describe("Absolute paths to .figdesign.json or legacy .figma2unity.json packages."),
      resumeJobId: z.string().uuid().optional().describe("Review job_status first. Supply the original complete ordered batch and settings. Preview with dryRun=true before explicitly resuming."),
      targetCanvasPath: z.string().describe("Exact canvasPath or prefabOnlyTarget from list_unity_targets. The latter requires savePrefab=true."),
      outputFolder: z.string().optional().default("Assets/FigmaImports"),
      overwrite: z.boolean().optional().default(false),
      approvedStructure: z.string().regex(/^[a-f0-9]{64}$/).optional().describe("Review removals, parent and mask changes plus referenceKept, referenceBlocked and protected entries. Only with explicit approval, pass structureVersion for this exact prefab-only update."),
      approvedReorder: z.string().regex(/^[a-f0-9]{64}$/).optional().describe("For a single reviewed prefab-only update, pass its exact reorderVersion to allow sibling order changes."),
      savePrefab: z.boolean().optional().default(false),
      prefabFolder: z.string().optional().default("Assets/FigmaImports/Prefabs"),
      textImportMode: z.enum(["Image", "TextMeshPro", "Smart", "Verified"]).optional().default("Smart"),
      sliceMode: z
        .enum([
          "ExportSettingsThenAutoSlice",
          "ExportMarkedNodesOnly",
          "AutoSliceVisibleLayers",
          "FlattenSelectedFrameAsSingleImage",
        ])
        .optional()
        .default("ExportSettingsThenAutoSlice"),
      containerSliceStrategy: z
        .enum(["Auto", "StrictExportSettings", "ExpandContainers"])
        .optional()
        .default("Auto"),
      imageScale: z.number().min(0.01).max(4).optional().default(1),
      compressionMode: z.enum(["None", "Normal"]).optional().default("None"),
      backgroundBlurMode: z.enum(["None", "Baked", "Dynamic"]).optional().default("None"),
      createReference: z.boolean().optional().default(true),
      referenceAlpha: z.number().min(0).max(1).optional().default(0.5),
      disableRaycastTarget: z.boolean().optional().default(true),
      dryRun: z.boolean().optional().describe("Defaults to true on the split service and for all recovery requests."),
      background: z.boolean().optional().default(false).describe("Return jobId immediately and poll job_status for long imports."),
      allowDirtyScene: z
        .boolean()
        .optional()
        .default(false)
        .describe("Allow importing while the active scene has unsaved changes."),
    },
  },
  withErrors(async (args) => {
    const unity = bridge.requireUnity(args.projectPath);
    args.dryRun ??= !!args.resumeJobId || !legacy;
    if (args.resumeJobId) {
      if (!args.projectPath) throw new Error("Recovery requires an explicit project.");
      const original = bridge.getJob(args.resumeJobId);
      if (original && (original.projectPath !== unity.id || !original.result || original.dryRun))
        throw new Error("Wait for the original import and verify its project.");
      if (!checkpoint(unity.id, args.resumeJobId)) throw new Error("Import checkpoint not found.");
    }
    if (args.approvedStructure && (!args.overwrite || args.packages.length !== 1 || args.approvedReorder))
      throw new Error("Review one prefab-only structure change at a time without reorder approval.");
    if (args.approvedReorder && (!args.overwrite || args.packages.length !== 1))
      throw new Error("Review one prefab-only reorder at a time.");
    // 覆盖前一次核实目标与合并版本，避免旧编辑器回退为整页重建。
    if (args.targetCanvasPath === "@prefab-only" || args.overwrite || args.resumeJobId) {
      if (args.overwrite && args.targetCanvasPath !== "@prefab-only") throw new Error("Protected updates require @prefab-only.");
      if (args.targetCanvasPath === "@prefab-only" && !args.savePrefab) throw new Error("Prefab-only imports require savePrefab.");
      const targets = await bridge.sendUnityCommand(unity, { type: "list-targets", payload: {} }, 60000);
      if (args.resumeJobId && targets.importRecoveryVersion !== 1) throw new Error("Upgrade Unity before resuming.");
      if (args.targetCanvasPath === "@prefab-only" && targets.prefabOnlyTarget !== args.targetCanvasPath)
        throw new Error("Unity does not support prefab-only imports.");
      if (args.approvedStructure && targets.prefabStructureVersion !== 1)
        throw new Error("Refresh Unity before applying structure changes.");
      if (args.overwrite && targets.prefabSyncVersion !== 2)
        throw new Error("Refresh Unity before layer-aware updates (prefabSyncVersion 2 required).");
    }
    const packages = [];
    for (const packagePath of args.packages) {
      const resolved = path.resolve(packagePath);
      if (!fs.existsSync(resolved)) {
        throw new Error(`Package not found: ${resolved}`);
      }

      packages.push(resolved);
    }

    const settings = {
      targetCanvasPath: args.targetCanvasPath,
      outputFolder: args.outputFolder,
      overwrite: args.overwrite === true,
      approvedReorder: args.approvedReorder,
      approvedStructure: args.approvedStructure,
      savePrefab: args.savePrefab === true,
      prefabFolder: args.prefabFolder,
      textImportMode: args.textImportMode,
      sliceMode: args.sliceMode,
      containerSliceStrategy: args.containerSliceStrategy,
      imageScale: args.imageScale,
      compressionMode: args.compressionMode,
      backgroundBlurMode: args.backgroundBlurMode,
      createReference: args.createReference !== false,
      referenceAlpha: args.referenceAlpha,
      disableRaycastTarget: args.disableRaycastTarget !== false,
      dryRun: args.dryRun === true,
      allowDirtyScene: args.allowDirtyScene === true,
    };

    const jobId = bridge.createJob("import", {
      projectPath: unity.id,
      packages,
      targetCanvasPath: args.targetCanvasPath,
      dryRun: args.dryRun === true,
    });
    // 同一批只发送一次命令，避免前一个包写入产生的脏场景阻断后续包。
    const execute = async () => {
      const job = bridge.getJob(jobId);
      let results;
      try {
        results = await bridge.runExclusive(unity, async () => {
          if (job.cancelled) {
            return packages.map((packagePath) => ({ packagePath, state: "skipped", success: false, error: "Cancelled." }));
          }
          // 恢复必须走独立命令，防止旧编辑器忽略新增字段后重放整个批次。
          const batch = packages.length > 1 || !!args.resumeJobId;
          const payload = { settings, jobId, recoveryVersion: 1, resumeJobId: args.resumeJobId };
          const command = batch
            ? { type: args.resumeJobId ? "resume-batch" : "import-batch", payload: { packages, ...payload } }
            : { type: "import-package", payload: { packagePath: packages[0], ...payload } };
          bridge.updateJob(jobId, { message: "Unity is processing " + packages.length + " package(s)." });
          const response = await bridge.sendCommand(unity, command, 30 * 60 * 1000, jobId);
          const items = batch ? response?.results : [response];
          if (!Array.isArray(items) || items.length !== packages.length ||
              items.some((item, index) => !item || item.packagePath !== packages[index] || typeof item.success !== "boolean")) {
            throw new Error("Missing or unexpected Unity results. Check the target scene before retrying.");
          }
          return items;
        });
      } catch (error) {
        results = packages.map((packagePath) => ({
          packagePath, state: "unconfirmed", success: false, error: error.message || String(error),
        }));
      }
      const status = job.cancelled && results.some((item) => item.state === "skipped")
        ? "cancelled" : results.some((item) => !item.success) ? "completed-with-errors" : "completed";
      bridge.updateJob(jobId, { progress: 1, message: status });
      bridge.finishJob(jobId, status, { results });
      return { jobId, dryRun: settings.dryRun, status, results };
    };
    if (args.background) {
      void execute();
      return ok({ jobId, dryRun: settings.dryRun, status: "running" });
    }
    return ok(await execute());
  })
);

server.registerTool(
  "figma2unity_job_status",
  {
    title: "Get Figma2Unity job status",
    description: "Return a running or finished job. After restart supply projectPath and jobId for the durable import checkpoint, or projectPath alone for recent IDs. Review unknown results before resuming.",
    inputSchema: {
      jobId: z.string().uuid().optional().describe("Job id returned by export or import."),
      projectPath: projectPathSchema,
    },
  },
  withErrors(async (args) => {
    const job = bridge.getJob(args.jobId);
    const project = args.projectPath ? bridge.requireUnity(args.projectPath).id : undefined;
    if (!args.jobId && project) return ok({ imports: recentImports(project) });
    if (project && job?.projectPath && project !== job.projectPath) throw new Error("Wrong job project.");
    if (job?.type === "import" && !job.dryRun) {
      const saved = checkpoint(job.projectPath, job.id);
      if (saved) return ok({ ...job, checkpoint: saved });
    }
    if (job) return ok(job);
    const saved = project && args.jobId && checkpoint(project, args.jobId);
    if (!saved) throw new Error("Job not found. Supply a connected projectPath to inspect import checkpoints.");
    return ok({ id: args.jobId, type: "import", status: "checkpoint", checkpoint: saved });
  })
);

server.registerTool(
  "figma2unity_cancel",
  {
    title: "Cancel a Figma2Unity job",
    description:
      "Request cancellation of a running export/import job. Cancellation is checked between packages; the currently running screen is allowed to finish.",
    inputSchema: {
      jobId: z.string().describe("Job id returned by export or import."),
    },
  },
  withErrors(async (args) => {
    const cancelled = bridge.cancelJob(args.jobId);
    if (!cancelled) {
      throw new Error(`Job not found or already finished: ${args.jobId}`);
    }

    return ok({ jobId: args.jobId, cancellationRequested: true });
  })
);

return server;
}

try {
  await run(bridge, async socket => {
    const server = createServer();
    socket.once("close", () => void server.close());
    await server.connect(new StdioServerTransport(socket, socket));
  });
} catch (error) {
  console.error("[figma2unity-mcp] " + error.message);
  process.exit(1);
}
