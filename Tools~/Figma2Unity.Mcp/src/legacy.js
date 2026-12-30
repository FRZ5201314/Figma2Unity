import path from "node:path";
import { z } from "zod";
import { locate, parseSource, sourceId, uniqueSource, history } from "./ids.js";
import { analyzeScreen, recipeSchema } from "./semantic.js";
import { documentAliasSchema, planSchema, resolveDocument, validatePlan } from "./plan.js";

// 仅显式兼容旧开发插件时注册。新版本由 FigmaBridge 负责读取和导出。
export function registerLegacy(server, bridge, { projectPathSchema, sourceSchema, ok, text, withErrors }) {
const clientIdSchema = z
  .string()
  .optional()
  .describe("Figma plugin client id. Omit when exactly one plugin is connected.");
server.registerTool("figma2unity_resolve_id", {
  title: "Locate a copied Figma2Unity ID",
  description: "Use first for F2U IDs. Returns clientId, documentId and native pageId/nodeId. Use list_screens on that page or inspect the exact node. Pass sourceId to validate_plan. With projectPath, includes import history. Never guess a disconnected file.",
  inputSchema: { id:sourceSchema, projectPath:projectPathSchema, documentAlias:documentAliasSchema,
    outputFolder:z.string().min(1).default("Assets/FigmaImports") },
}, withErrors(async ({id, projectPath, outputFolder, documentAlias}) => {
  const ref = parseSource(id);
  const found = await locate(bridge,ref);
  const doc = resolveDocument(bridge.requirePlugin(found.clientId),found.fileKey,documentAlias);
  const result = {...found,...doc};
  if (projectPath) {
    const unity = bridge.requireUnity(projectPath);
    result.projectPath = unity.id;
    result.history = history(await bridge.sendUnityCommand(unity,
      { type:"list-imported", payload:{outputFolder} },60000),ref,doc.documentId);
  }
  return ok(result);
}));

// 先读目录，再读取目标页面与候选子树，避免一次返回整份设计稿。
server.registerTool(
  "figma2unity_list_pages",
  {
    title: "List Figma pages",
    description: "Read the current file's page index without loading page contents. Use pageId with list_screens.",
    inputSchema: { clientId: clientIdSchema, documentAlias: documentAliasSchema },
  },
  withErrors(async ({ clientId, documentAlias }) => {
    const client = bridge.requirePlugin(clientId);
    const pages = await bridge.sendPluginCommand(client, { type: "list-pages", payload: {} }, 30000);
    return ok({ ...pages, ...resolveDocument(client, pages.fileKey, documentAlias) });
  })
);

server.registerTool(
  "figma2unity_get_screen_details",
  {
    title: "Inspect Figma screen layers",
    description: "Read a bounded layer tree, text, bounds and layout metadata. If truncated, inspect a child nodeId separately.",
    inputSchema: {
      clientId: clientIdSchema,
      nodeId: z.string().min(1),
      depth: z.number().int().min(0).max(10).optional().default(3),
      maxNodes: z.number().int().min(1).max(500).optional().default(100),
      includeHidden: z.boolean().optional().default(false),
    },
  },
  withErrors(async ({ clientId, ...payload }) => ok(await bridge.sendPluginCommand(
    bridge.requirePlugin(clientId), { type: "get-screen-details", payload }, 60000
  )))
);

server.registerTool(
  "figma2unity_list_screens",
  {
    title: "List Figma screens",
    description:
      "Find frames, components and instances through sections, groups and component sets. Treat componentSet entries as variants for review. Follow nextCursor while hasMore. Check pageErrors on every response. totalScreens counts this response only. Use node ids for later calls.",
    inputSchema: {
      clientId: clientIdSchema,
      pageId: z.string().optional().describe("Only scan one page by id. Omit to scan all pages."),
      cursor: z.string().optional().describe("Exact nextCursor from the preceding response, keeping the same client, pageId and visibility filter."),
      includeHidden: z.boolean().optional().default(false).describe("Include hidden top-level nodes."),
      maxScreens: z.number().int().min(1).max(500).optional().default(200),
      includeTextDigest: z
        .boolean()
        .optional()
        .default(true)
        .describe("Include a short text digest per screen to help identify it."),
    },
  },
  withErrors(async (args) => {
    const client = bridge.requirePlugin(args.clientId);
    const result = await bridge.sendPluginCommand(
      client,
      {
        type: "list-screens",
        payload: {
          pageId: args.pageId || "",
          cursor: args.cursor || "",
          includeHidden: args.includeHidden === true,
          maxScreens: args.maxScreens || 200,
          includeTextDigest: args.includeTextDigest !== false,
        },
      },
      120000
    );
    return ok(result);
  })
);

server.registerTool(
  "figma2unity_render_screens",
  {
    title: "Render Figma screens",
    description:
      "Render selected Figma node ids to PNG using the plugin's exportAsync. Returns image content plus cached file paths so you can inspect layouts before exporting.",
    inputSchema: {
      clientId: clientIdSchema,
      nodeIds: z.array(z.string()).min(1).max(10).describe("Figma node ids to render."),
      scale: z
        .number()
        .min(0.02)
        .max(2)
        .optional()
        .default(0.25)
        .describe("Export scale. Use 0.15-0.25 for thumbnails; 1 for full size."),
      includeImages: z
        .boolean()
        .optional()
        .default(true)
        .describe("Include PNG image content in the tool result. Disable for very large images."),
    },
  },
  withErrors(async (args) => {
    const client = bridge.requirePlugin(args.clientId);
    const uniqueIds = [...new Set(args.nodeIds)];
    const result = await bridge.sendPluginCommand(
      client,
      {
        type: "render-screens",
        payload: {
          nodeIds: uniqueIds,
          scale: args.scale || 0.25,
        },
      },
      180000
    );

    const screens = [];
    const images = [];
    for (const item of result.items || []) {
      if (!item || !item.pngBase64) {
        continue;
      }

      const bytes = Buffer.from(item.pngBase64, "base64").length;
      const filePath = bridge.writeScreenshot(item.pngBase64, item);
      screens.push({
        nodeId: item.nodeId,
        name: item.name,
        width: item.width,
        height: item.height,
        bytes,
        path: filePath,
      });

      // 单张控制在 4MB 内，避免一次工具返回把模型上下文撑爆。
      if (args.includeImages !== false && bytes <= 4 * 1024 * 1024) {
        images.push({ type: "image", data: item.pngBase64, mimeType: "image/png" });
      }
    }

    return {
      content: [text({ screens }), ...images],
    };
  })
);

server.registerTool("figma2unity_analyze_screen", {
  title: "Suggest UI controls and reusable assets",
  description: "Read a Frame and match asset-section thumbnails by geometry and pixels. Review recipe and choose either overlay exclusions or a baked background before exporting.",
  inputSchema: { clientId: clientIdSchema, pageId: z.string().min(1), nodeId: z.string().min(1), assetSectionId: z.string().optional() },
}, withErrors(async args => ok(await analyzeScreen(bridge, bridge.requirePlugin(args.clientId), args))));

server.registerTool(
  "figma2unity_export_screens",
  {
    title: "Export Figma screens offline",
    description:
      "Export selected screens as .figma2unity.json offline packages. This only writes package files; it does not modify Unity. Call figma2unity_list_unity_targets and figma2unity_import_packages afterwards.",
    inputSchema: {
      clientId: clientIdSchema,
      projectPath: projectPathSchema,
      nodeIds: z.array(z.string()).min(1).max(50).describe("Figma node ids to export."),
      sourceId: sourceSchema.optional(),
      expectedDocumentId: z.string().min(1).optional(),
      documentAlias: documentAliasSchema,
      outputDir: z
        .string()
        .optional()
        .describe("Directory for package files. Defaults to the connected Unity project's Library/Figma2Unity/Outbox."),
      mode: z
        .enum(["markedThenAuto", "markedOnly", "autoOnly", "referenceOnly", "noReference"])
        .optional()
        .default("markedThenAuto"),
      containerStrategy: z.enum(["auto", "strict", "expand"]).optional().default("auto"),
      recipe: recipeSchema.optional().describe("Single Frame. Exclude direct background rectangles. Merge listed layers and extract nested rules. Button stateId is hover, Toggle stateId is selected, Slider stateId is fill, ScrollRect uses the node as content and viewportHeight as its visible height. Give dynamic text and controls unique bindingKey values. On text, percentOf references a Slider key. Optional fallbackFontGuid selects an approved TMP asset in Verified mode."),
      bakeBackgroundThrough: z.string().min(1).optional().describe("For one Frame only. Unclipped backgrounds must stay inside the frame. Bake bottom rectangles through this direct child ID into one static background, retaining foreground slices. Inspect layer order first."),
      scale: z.number().min(0.01).max(4).optional().default(1),
    },
  },
  withErrors(async (args) => {
    const client = bridge.requirePlugin(args.clientId);
    const uniqueIds = [...new Set(args.nodeIds)];
    if ((args.recipe || args.bakeBackgroundThrough) && uniqueIds.length !== 1) throw new Error("Use one screen per recipe.");
    const ref = args.sourceId && parseSource(args.sourceId);
    uniqueSource(bridge,client.fileKey);
    if (ref && sourceId(client.fileKey,"F") !== ref.fileId) throw new Error("ID belongs to a different file.");
    const outboxRoot = args.outputDir
      ? path.resolve(args.outputDir)
      : bridge.resolveOutboxDir(args.projectPath);
    const jobId = bridge.createJob("export", {
      clientId: client.id,
      fileName: client.fileName,
      nodeIds: uniqueIds,
    });
    const outboxDir = path.join(outboxRoot, jobId);
    bridge.updateJob(jobId, { outboxDir });

    const packages = [];
    const errors = [];

    await bridge.runExclusive(client, async () => {
      for (let i = 0; i < uniqueIds.length; i += 1) {
        const job = bridge.getJob(jobId);
        if (job && job.cancelled) {
          break;
        }

        const nodeId = uniqueIds[i];
        bridge.updateJob(jobId, {
          progress: i / uniqueIds.length,
          message: `Exporting ${nodeId} (${i + 1}/${uniqueIds.length})...`,
        });

        try {
          const result = await bridge.sendCommand(
            client,
            {
              type: "export-screen",
              payload: {
                nodeId,
                options: {
                  mode: args.mode,
                  containerStrategy: args.containerStrategy,
                  bakeBackgroundThrough: args.bakeBackgroundThrough,
                  recipe: args.recipe,
                  scale: args.scale,
                },
              },
            },
            15 * 60 * 1000,
            jobId
          );

          if (!result || !result.package) {
            throw new Error(`Plugin returned no package for node ${nodeId}.`);
          }

          const pkg = result.package;
          if (args.recipe && pkg.manifest?.recipeVersion !== 1) throw new Error("Reload the Figma plugin for recipe support.");
          if (args.recipe?.responsive && !pkg.manifest.responsive) throw new Error("Reload the Figma plugin for responsive layout.");
          // 防止旧插件静默忽略控件字段，导出时逐项核对。
          for (const rule of args.recipe?.layers || []) {
            if (!rule.bindingKey) continue;
            const ui = pkg.manifest.layers?.find(layer => layer.nodeId === rule.nodeId)?.ui;
            if (["bindingKey","percentOf","fallbackFontGuid"].some(k => (rule[k] || "") !== (ui?.[k] || "")))
              throw new Error("Binding mismatch. Reload the development plugin: " + rule.bindingKey);
          }
          if (args.bakeBackgroundThrough && pkg.manifest?.bakedBackgroundThrough !== args.bakeBackgroundThrough) {
            throw new Error("Figma plugin did not confirm background baking. Reload the development plugin.");
          }
          if (pkg.manifest?.selectedNodeId !== nodeId || (result.nodeId && result.nodeId !== nodeId)) {
            throw new Error("Exported node differs from the requested node. Refresh the screen list.");
          }
          const key = pkg.manifest.fileKey || pkg.fileKey;
          const { identity, documentId } = resolveDocument(client, key, args.documentAlias);
          uniqueSource(bridge,key);
          if (args.expectedDocumentId && args.expectedDocumentId !== documentId) throw new Error("Document changed since validation.");
          if (ref && (sourceId(key,"F") !== ref.fileId ||
              (ref.kind === "P" && pkg.manifest.sourcePageId !== ref.nativeId) ||
              (ref.kind === "N" && nodeId !== ref.nativeId))) throw new Error("Screen outside requested source.");
          pkg.fileKey = pkg.manifest.fileKey = documentId;
          const written = bridge.writePackageFile(pkg, { nodeId, nodeName: result.nodeName }, outboxDir);
          packages.push({
            nodeId,
            documentId,
            identity,
            nodeName: result.nodeName,
            path: written.filePath,
            bytes: written.bytes,
          });
        } catch (error) {
          const message = error.message || String(error);
          errors.push({ nodeId, error: message });
          // 连接类错误继续循环只会让每个界面都等一次超时，直接停止。
          if (message.includes("Timed out") || message.includes("No Figma plugin") || message.includes("Unknown Figma plugin")) {
            break;
          }
        }
      }
    });

    const finalJob = bridge.getJob(jobId);
    const status = finalJob && finalJob.cancelled
      ? "cancelled"
      : errors.length > 0
        ? "completed-with-errors"
        : "completed";
    bridge.updateJob(jobId, { progress: 1, message: status });
    bridge.finishJob(jobId, status, { packages, errors });

    return ok({ jobId, outboxDir, packages, errors });
  })
);

server.registerTool(
  "figma2unity_validate_plan",
  {
    title: "Check a screen selection against Figma and Unity",
    description: "Read-only. Use documentId from list_pages. Check selected node ids and names, canvas and previous imports. Add exported package paths to preflightArgs and run import_packages with dryRun before writing.",
    inputSchema: {
      clientId: clientIdSchema, projectPath: projectPathSchema, documentAlias: documentAliasSchema,
      plan: planSchema,
      sourceId: sourceSchema.optional(),
      checkRemoved: z.boolean().default(false).describe("Recheck previously imported node ids in the same document. Missing screens are review candidates only."),
      allowUpdate: z.boolean().optional().default(false).describe("Only set for authorized updates."),
      allowDirtyScene: z.boolean().optional().default(false),
    },
  },
  withErrors(async (args) => ok(await validatePlan(bridge, args)))
);

}
