import { analyzeVisualDifferences } from "./visual.js";
import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { PNG } from "pngjs";

// 同一参考图分别合成在黑底和白底上。Linear 工程先在线性空间合成再转回 sRGB。
function matte(c, alpha, linear, white = false) {
  if (alpha === 255) return c;
  const background = white ? 255 - alpha : 0;
  if (!linear) return Math.round(c * alpha / 255 + background);
  const x = c / 255;
  const y = ((x <= .04045 ? x / 12.92 : ((x + .055) / 1.055) ** 2.4) * alpha + background) / 255;
  return Math.round(255 * (y <= .0031308 ? 12.92 * y : 1.055 * y ** (1 / 2.4) - .055));
}

/** 只在相同画布上按像素比较，按 128 像素网格定位主要偏差。 */
export function comparePixels(reference, actual, threshold, linear, white) {
  const { width, height } = reference;
  if (width !== actual.width || height !== actual.height || white && (width !== white.width || height !== white.height))
    throw new Error("Screen dimensions differ.");
  const diff = new PNG({ width, height });
  const regions = new Map();
  const changedMask = new Uint8Array(width * height);
  let changed = 0, sum = 0, blackChanged = 0, whiteChanged = 0;
  for (let i = 0; i < reference.data.length; i += 4) {
    let blackPeak = 0, whitePeak = 0;
    for (let k = 0; k < 3; k++) {
      const expected = matte(reference.data[i + k], reference.data[i + 3], linear);
      const blackDelta = Math.abs(expected - actual.data[i + k]);
      const whiteDelta = white ? Math.abs(matte(reference.data[i + k], reference.data[i + 3], linear, true) - white.data[i + k]) : 0;
      blackPeak = Math.max(blackPeak, blackDelta);
      whitePeak = Math.max(whitePeak, whiteDelta);
      // 差异图及 MAE 取每通道较大误差，像素掩码只统计两次检测的并集。
      const delta = Math.max(blackDelta, whiteDelta);
      sum += delta;
      diff.data[i + k] = Math.min(255, delta * 3);
    }
    diff.data[i + 3] = 255;
    if (blackPeak > threshold) blackChanged++;
    if (whitePeak > threshold) whiteChanged++;
    if (Math.max(blackPeak, whitePeak) <= threshold) continue;
    changed++;
    changedMask[i / 4] = 1;
    const x = Math.floor(i / 4 % width / 128) * 128, y = Math.floor(i / 4 / width / 128) * 128;
    const key = x + "," + y;
    if (!regions.has(key)) regions.set(key, { x, y, width: Math.min(width - x, 128), height: Math.min(height - y, 128), changed: 0 });
    regions.get(key).changed++;
  }
  return { diff, changedMask, threshold, changed, changedRatio: changed / (width * height), mae: sum / (width * height * 3),
    backgrounds: white ? ["black","white"] : ["black"], blackChanged, whiteChanged: white ? whiteChanged : null,
    topRegions: [...regions.values()].sort((a,b) => b.changed - a.changed).slice(0, 5) };
}

function local(project, relative, prefix) {
  const resolved = fs.realpathSync(path.resolve(project, relative));
  if (!resolved.startsWith(path.resolve(project, prefix) + path.sep)) throw new Error("Unexpected report location.");
  return resolved;
}

// 与 Unity 的共享键解析保持一致。只允许固定层级的公共库，短名需另查完整摘要。
function readReference(project, page, token) {
  const shared = /^@shared\/(common\/)?((?:(?:None|Normal)_([a-f0-9]{64})|[uc]_([a-f0-9]{16}))\.png)$/.exec(token);
  if (!shared && (token.startsWith("@shared/") || token.includes("\\") || token.split("/").includes("..")))
    throw new Error("Invalid reference path.");
  let root = path.resolve(page, "../..");
  if (shared?.[1]) {
    if (path.basename(root) === "Shared" || path.basename(path.dirname(root)) !== "FigmaImports")
      throw new Error("Invalid common library.");
    root = path.dirname(root);
  }
  const source = local(project, shared ? path.join(root, "Shared/Sprites", shared[2]) : path.join(page, token), "Assets");
  const bytes = fs.readFileSync(source);
  if (shared) {
    const hash = createHash("sha256").update(bytes).digest("hex");
    const expected = shared[3] || fs.readFileSync(local(project, source + ".sha256~", "Assets"), "utf8");
    if (hash !== expected || shared[4] && !hash.startsWith(shared[4])) throw new Error("Shared reference has changed.");
  }
  return {source, bytes};
}

export async function inspect(bridge, args, mode) {
  const unity = bridge.requireUnity(args.projectPath);
  const summary = await bridge.sendUnityCommand(unity, { type: mode === "diagnostics" ? "get-diagnostics" : "render-unity",
    payload: { prefabPath: args.prefabPath, ...(mode === "render" && args.viewport || {}),
      ...(mode === "compare" ? {dualBackground:true} : {}) } }, 120000);
  if (mode === "render") return summary;
  if (mode === "diagnostics") {
    const report = JSON.parse(fs.readFileSync(local(unity.id, summary.diagnosticReportPath, "Assets"), "utf8"));
    return { ...summary, warnings: report.warnings, nodes: report.nodes?.filter(n => n.role || n.fontDecision) };
  }
  // 纯参考页没有独立可验收的还原图层，避免与自身比对得到零差异。
  if (summary.referenceOnly) throw new Error("Reference-only Prefab has no independent layers to compare.");
  if (!summary.referenceDisabled) throw new Error("Reference must be disabled.");
  const manifestPath = local(unity.id, summary.manifestPath, "Assets");
  const manifest = JSON.parse(fs.readFileSync(manifestPath, "utf8"));
  if (!manifest.referenceImage) throw new Error("Package lacks a reference image.");
  const {source, bytes} = readReference(unity.id, path.dirname(manifestPath), manifest.referenceImage);
  const target = local(unity.id, summary.path, "Library/Figma2Unity/Renders");
  const actual = PNG.sync.read(fs.readFileSync(target));
  let reference = PNG.sync.read(bytes);
  const b = manifest.rootBounds, e = manifest.rootExportBounds;
  if (e?.width > 0 && e.height > 0) {
    const sx = reference.width / e.width, sy = reference.height / e.height;
    const x = Math.round((b.x - e.x) * sx), y = Math.round((b.y - e.y) * sy);
    const width = Math.round(b.width * sx), height = Math.round(b.height * sy);
    if (x < 0 || y < 0 || x + width > reference.width || y + height > reference.height ||
        width !== actual.width || height !== actual.height) throw new Error("Use a 1x export containing the entire root.");
    const cropped = new PNG({ width, height });
    PNG.bitblt(reference, cropped, x, y, width, height, 0, 0);
    reference = cropped;
  }
  // 旧版 Unity 不返回白底图，显式保留单背景检测范围。
  const white = summary.whitePath ? PNG.sync.read(fs.readFileSync(local(unity.id, summary.whitePath, "Library/Figma2Unity/Renders"))) : null;
  const { diff, changedMask, ...metrics } = comparePixels(reference, actual, args.threshold, summary.colorSpace === "Linear", white);
  const diffPath = target + ".diff.png";
  fs.writeFileSync(diffPath, PNG.sync.write(diff));
  const {visualLayers, ...screen} = summary;
  const analysis = analyzeVisualDifferences(manifest, visualLayers, changedMask, actual.width, actual.height);
  return { ...screen, referencePath: source, diffPath, ...metrics, analysis };
}
