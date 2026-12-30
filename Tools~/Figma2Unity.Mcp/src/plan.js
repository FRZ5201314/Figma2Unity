import { z } from "zod";
import { parseSource, sourceId, uniqueSource } from "./ids.js";

export const documentAliasSchema = z.string().regex(/^[A-Za-z0-9_-]{1,64}$/).optional()
  .describe("Use only to keep a previous local alias. Prefer the stable file or plugin identity when available.");

/** 同一套规则用于浏览、预检与导出。临时标识不跨插件会话复用。 */
export function resolveDocument(client, fileKey, alias) {
  if (client.fileKey && client.fileKey !== fileKey) {
    throw new Error("Figma file changed. Refresh the screen list.");
  }
  if (/^f2u-[a-f0-9]{32}$/.test(fileKey) && !alias) return { documentId:fileKey, identity:"plugin" };
  if (fileKey && fileKey !== "figma-local-file" && !/^f2u-[a-f0-9]{32}$/.test(fileKey)) {
    return { documentId: fileKey, identity: "fileKey" };
  }
  return alias
    ? { documentId: "local-" + alias, identity: "alias" }
    : { documentId: "session-" + client.id, identity: "session" };
}

const requiredText = z.string().trim().min(1);
export const planSchema = z.object({
  schemaVersion: z.literal(1),
  documentId: requiredText,
  module: requiredText.optional(),
  targetCanvasPath: requiredText,
  outputFolder: requiredText.default("Assets/FigmaImports"),
  savePrefab: z.boolean().default(false),
  prefabFolder: requiredText.default("Assets/FigmaImports/Prefabs"),
  screens: z.array(z.object({
    nodeId: requiredText,
    name: z.string(),
    category: requiredText.optional(),
    action: z.enum(["create", "update", "skip", "review", "reuse", "variant"]),
    reason: requiredText,
  }).strict()).min(1).max(500),
}).strict();

/** 仅核对计划与当前两端状态。真实包的路径、图片和覆盖冲突仍交给 Unity dryRun 处理。 */
export async function validatePlan(bridge, args) {
  const { plan, documentAlias, allowUpdate } = args;
  const client = bridge.requirePlugin(args.clientId);
  const ref = args.sourceId && parseSource(args.sourceId);
  if (ref) uniqueSource(bridge, client.fileKey);
  const unity = bridge.requireUnity(args.projectPath);
  const errors = [];
  const seen = new Set();
  const selected = [];
  const deferred = [];
  for (const screen of plan.screens) {
    if (seen.has(screen.nodeId)) errors.push("Duplicate node: " + screen.nodeId);
    seen.add(screen.nodeId);
    if (screen.action === "create" || screen.action === "update") {
      selected.push(screen);
      if (screen.action === "update" && !allowUpdate) errors.push("Update not authorized: " + screen.nodeId);
    } else {
      deferred.push(screen);
    }
  }
  if (selected.length > 50) errors.push("Select at most 50 nodes per batch.");
  const targets = await bridge.sendUnityCommand(unity, { type: "list-targets", payload: {} }, 60000);
  // 提前排除无法执行的更新计划，避免无效导出。
  if (selected.some(screen => screen.action === "update")) {
    if (plan.targetCanvasPath !== "@prefab-only") errors.push("Protected updates require @prefab-only.");
    if (targets.prefabSyncVersion !== 2) errors.push("Unity must support prefabSyncVersion 2.");
  }
  // 仅使用当前 Editor 明确声明的目标，不能向旧版回退到业务 Canvas。
  if (plan.targetCanvasPath === "@prefab-only") {
    if (targets.prefabOnlyTarget !== plan.targetCanvasPath) errors.push("Unity does not support prefab-only imports.");
    if (!plan.savePrefab) errors.push("Prefab-only imports require savePrefab.");
  } else {
    const matches = targets.canvases.filter((canvas) => canvas.canvasPath === plan.targetCanvasPath);
    if (matches.length !== 1) errors.push("Expected one matching canvas: " + plan.targetCanvasPath);
    if (matches[0]?.sceneDirty && !args.allowDirtyScene) errors.push("Target scene has unsaved changes.");
  }

  const imports = await bridge.sendUnityCommand(unity, {
    type: "list-imported", payload: { outputFolder: plan.outputFolder },
  }, 60000);
  const records = new Map(imports.items.filter((item) => item.fileKey === plan.documentId)
    .map((item) => [item.selectedNodeId, item]));
  const existing = new Set(records.keys());
  for (const screen of selected) {
    const found = existing.has(screen.nodeId);
    if (found && screen.action === "create") errors.push("Already imported: " + screen.nodeId);
    if (!found && screen.action === "update") errors.push("No matching previous import: " + screen.nodeId);
    if (found && screen.action === "update" && !records.get(screen.nodeId).hasBaseline)
      errors.push("Missing Prefab baseline: " + screen.nodeId);
  }

  // 必须向同一个文档逐一复核历史节点，未选中的界面不等于已删除。
  const missingScreens = [];
  if (selected.length <= 50) {
    const result = await bridge.sendPluginCommand(client, {
      type: "check-screens", payload: { nodeIds: selected.map((screen) => screen.nodeId) },
    }, 60000);
    const { documentId } = resolveDocument(client, result.fileKey, documentAlias);
    if (plan.documentId !== documentId) errors.push("Plan is for a different document.");
    if (ref && sourceId(result.fileKey,"F") !== ref.fileId) errors.push("ID points to a different file.");
    if (!errors.length && args.checkRemoved) {
      const remaining = [...existing].filter(id => !selected.some(s => s.nodeId === id));
      for (let i=0; i<remaining.length; i+=50) {
        const nodeIds = remaining.slice(i,i+50);
        const check = await bridge.sendPluginCommand(client, {type:"check-screens",payload:{nodeIds}}, 60000);
        if (resolveDocument(client,check.fileKey,documentAlias).documentId !== plan.documentId)
          throw new Error("Document changed during removal review.");
        missingScreens.push(...nodeIds.filter(id => !check.screens.some(s => s.nodeId === id)));
      }
    }
    for (const screen of selected) {
      const current = result.screens.find((item) => item.nodeId === screen.nodeId);
      if (ref && ref.kind !== "F" && (ref.kind === "P" ? current?.pageId : screen.nodeId) !== ref.nativeId)
        errors.push("Screen outside requested source: " + screen.nodeId);
      if (!current || current.name !== screen.name) errors.push("Missing or renamed screen: " + screen.nodeId);
    }
  }

  // 更新批次与新建批次分开，避免误把覆盖参数用于新建节点。
  const batches = [];
  for (const action of ["create", "update"]) {
    const nodeIds = selected.filter((item) => item.action === action).map((item) => item.nodeId);
    if (!nodeIds.length || errors.length) continue;
    batches.push({
      action,
      exportArgs: { clientId: client.id, projectPath: unity.id, documentAlias, nodeIds, sourceId:ref?.id, expectedDocumentId:plan.documentId },
      preflightArgs: {
        projectPath: unity.id, targetCanvasPath: plan.targetCanvasPath, outputFolder: plan.outputFolder,
        savePrefab: plan.savePrefab, prefabFolder: plan.prefabFolder, overwrite: action === "update",
        dryRun: true, allowDirtyScene: args.allowDirtyScene === true,
      },
    });
  }
  return { valid: !errors.length, errors, unreadable: imports.unreadable, missingScreens, deferred, batches };
}
