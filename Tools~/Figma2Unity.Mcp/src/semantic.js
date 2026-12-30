import { z } from "zod";
import { PNG } from "pngjs";

const id = z.string().min(1).max(128);
// 业务键独立于图层名。只允许显式选择工程内的字体 GUID。
const binding = z.string().regex(/^[A-Za-z][A-Za-z0-9_.-]{0,63}$/);
export const recipeSchema = z.object({
  responsive: z.boolean().optional(),
  exclude: z.array(id).max(30).default([]),
  layers: z.array(z.object({
    nodeId: id, name: z.string().trim().min(1).max(100).optional(),
    role: z.enum(["Image", "Button", "Toggle", "Slider", "ScrollRect"]).default("Image"),
    anchorX: z.enum(["MIN","CENTER","MAX","STRETCH","SCALE"]).optional(),
    anchorY: z.enum(["MIN","CENTER","MAX","STRETCH","SCALE"]).optional(),
    bindingKey: binding.optional(), percentOf: binding.optional(),
    fallbackFontGuid: z.string().regex(/^[a-f0-9]{32}$/).optional(),
    followSlider: id.optional(), sourceId: id.optional(), stateId: id.optional(), group: id.optional(),
    badge: z.object({ sourceId: id, x: z.number().nonnegative(), y: z.number().nonnegative() }).strict().optional(),
    selected: z.boolean().optional(), value: z.number().min(0).max(1).optional(),
    shared: z.boolean().optional(), viewportHeight: z.number().positive().max(32768).optional(),
  }).strict().superRefine((layer, ctx) => {
    const bad = message => ctx.addIssue({ code: "custom", message });
    if ((layer.percentOf || layer.fallbackFontGuid) && (!layer.bindingKey || layer.role !== "Image" || layer.shared || layer.followSlider || layer.sourceId))
      bad("Text needs a separate bindingKey and original text layer.");
    if (layer.role !== "Toggle" && (layer.group || layer.selected || layer.badge)) bad("Only Toggle can have a group, badge or selected state.");
    if (["Toggle","Slider"].includes(layer.role) && !layer.stateId) bad("State sprite required.");
    if (["ScrollRect","Image"].includes(layer.role) && layer.stateId) bad("Unexpected state sprite.");
    if (layer.shared && !["Button","Image"].includes(layer.role)) bad("Only Button or Image can be shared.");
    if (layer.followSlider && layer.role !== "Image") bad("Slider decoration must be an Image.");
    if (layer.viewportHeight && layer.role !== "ScrollRect") bad("Only ScrollRect has a viewport.");
  })).max(200).default([]),
}).strict().superRefine(({layers,responsive}, ctx) => {
  const keys = new Map();
  for (const layer of layers) {
    if ((layer.anchorX || layer.anchorY) && (!responsive || layer.followSlider))
      ctx.addIssue({code:"custom",message:"Anchors require responsive layout and an independent layer."});
    if (!layer.bindingKey) continue;
    if (keys.has(layer.bindingKey)) ctx.addIssue({code:"custom",message:"Duplicate bindingKey: " + layer.bindingKey});
    keys.set(layer.bindingKey, layer.role);
  }
  for (const layer of layers) {
    if (layer.percentOf && keys.get(layer.percentOf) !== "Slider")
      ctx.addIssue({code:"custom",message:"percentOf requires a Slider bindingKey."});
  }
});

function stateName(name) {
  const match = name.match(/^(.*?)[ _-]*(默认|常态|悬停|选中|normal|default|hover|selected)$/i);
  if (!match) return { key: name, state: "" };
  const state = /默认|常态|normal|default/i.test(match[2]) ? "normal"
    : /悬停|hover/i.test(match[2]) ? "hover" : "selected";
  return { key: match[1].trim(), state };
}

function similarSize(a, b) {
  return a && b && Math.abs(a.width - b.width) <= 2 && Math.abs(a.height - b.height) <= 2;
}

// 比较预乘色和透明度，忽略透明边缘的底色。统一采样网格可兼容少量阴影留白。
export function visualDistance(a, b) {
  let total = 0;
  for (let y = 0; y < 48; y++) for (let x = 0; x < 48; x++) {
    const pos = p => (Math.floor((y + .5) * p.height / 48) * p.width + Math.floor((x + .5) * p.width / 48)) * 4;
    const i = pos(a), j = pos(b);
    const aa = a.data[i + 3], ab = b.data[j + 3];
    total += Math.abs(aa - ab);
    for (let k = 0; k < 3; k++) total += Math.abs(aa * a.data[i + k] - ab * b.data[j + k]) / 255;
  }
  return total / (48 * 48 * 4);
}

// 按 Figma 的实际渲染边界裁掉外部投影，非对称阴影不能用居中裁剪。
function layoutImage(item, bounds, scale) {
  const img = PNG.sync.read(Buffer.from(item.pngBase64, "base64"));
  const r = item.renderBounds;
  if (!r) return img;
  const x = Math.round((bounds.x - r.x) * scale), y = Math.round((bounds.y - r.y) * scale);
  const width = Math.round(bounds.width * scale), height = Math.round(bounds.height * scale);
  if (x < 0 || y < 0 || width < 1 || height < 1 || x + width > img.width || y + height > img.height) return img;
  const cropped = new PNG({ width, height });
  PNG.bitblt(img, cropped, x, y, width, height, 0, 0);
  return cropped;
}

// 小图标的半透明底可能依赖页面背景。只在有明显彩色前景时比较轮廓。
function iconDistance(a,b) {
  if (a.width > 96 || a.height > 96 || a.width !== b.width || a.height !== b.height) return Infinity;
  const mask = (d,i) => (Math.max(d[i],d[i+1],d[i+2])-Math.min(d[i],d[i+1],d[i+2]))*d[i+3]/255 > 80;
  let count = 0, diff = 0;
  for (let i=0; i<a.data.length; i+=4) {
    const x = mask(a.data,i), y = mask(b.data,i);
    if (x || y) count++;
    if (x !== y) diff++;
  }
  return count < 10 || count > a.width*a.height*.55 ? Infinity : 100 * diff / count;
}

/** 只生成候选。调用者确认排除范围和状态关系后再传入导出工具。 */
export async function analyzeScreen(bridge, client, args) {
  const send = (type, payload) => bridge.sendPluginCommand(client, { type, payload }, 120000);
  const tree = await send("get-screen-details", { nodeId: args.nodeId, depth: 10, maxNodes: 500 });
  if (tree.truncated || !tree.nodes?.length) throw new Error("Incomplete tree. Inspect a smaller frame.");
  const [root, ...nodes] = tree.nodes;
  let cursor, screens = [];
  do {
    const page = await send("list-screens", { pageId: args.pageId, cursor, maxScreens: 500 });
    if (page.pageErrors?.length) throw new Error("Page scan incomplete.");
    screens.push(...page.pages.flatMap(p => p.screens));
    cursor = page.nextCursor;
  } while (cursor);
  if (!screens.some(s => s.nodeId === root.nodeId)) throw new Error("Screen is not on requested page.");
  const assets = screens.filter(s => s.nodeId !== root.nodeId && (s.sectionId === args.assetSectionId && args.assetSectionId ||
    !args.assetSectionId && s.ancestorPath?.some(a => /切图|素材|assets?|slices?/i.test(a))));
  const rect = root.bounds;
  const top = nodes.filter(n => n.parentId === root.nodeId);
  const backgrounds = [];
  for (const n of top) {
    const b = n.bounds;
    if (n.type !== "RECTANGLE" || n.isMask || !b || b.x > rect.x + 2 || b.y > rect.y + 2 ||
      b.x + b.width < rect.x + rect.width - 2 || b.y + b.height < rect.y + rect.height - 2) break;
    backgrounds.push({ nodeId: n.nodeId, name: n.name, imageFill: n.imageFill, effects: n.effectTypes });
  }
  const pairs = [], candidates = [], review = [];
  for (const n of nodes) {
    if (!["GROUP", "FRAME", "INSTANCE", "COMPONENT"].includes(n.type)) continue;
    const options = assets.filter(a => similarSize(n.bounds, a.bounds));
    if (options.length) candidates.push({ n, options });
  }
  const ids = [...new Set(candidates.flatMap(({ n, options }) => [n.nodeId, ...options.map(a => a.nodeId)]))];
  if (ids.length > 150) throw new Error("Too many matches. Specify a smaller asset section.");
  const images = new Map();
  // 同尺寸素材始终用相同缩放倍率，避免跨批次抗锯齿差异。
  const scaleFor = id => {
    const b = [...assets, ...nodes].find(n => n.nodeId === id).bounds;
    return Math.max(.02, Math.min(1, 512 / Math.max(b.width, b.height)));
  };
  ids.sort((a,b) => scaleFor(b) - scaleFor(a));
  for (let i = 0; i < ids.length;) {
    const scale = scaleFor(ids[i]);
    const batch = ids.slice(i, i + 10).filter(id => scaleFor(id) === scale);
    i += batch.length;
    const r = await send("render-screens", { nodeIds: batch, scale });
    for (const item of r.items) {
      const match = [...assets, ...nodes].find(n => n.nodeId === item.nodeId);
      images.set(item.nodeId, layoutImage(item, match.bounds, scale));
    }
    if (!batch.every(id => images.has(id))) throw new Error("Missing match thumbnail.");
  }
  const layers = [], used = new Set();
  const parents = new Map(nodes.map(n => [n.nodeId, n.parentId]));
  function covered(id) {
    for (let p = parents.get(id); p; p = parents.get(p)) if (used.has(p)) return true;
    return false;
  }
  for (const { n, options } of candidates) {
    const ranked = options.map(a => ({ nodeId: a.nodeId, name: a.name, ...stateName(a.name),
      distance: Number(Math.min(visualDistance(images.get(n.nodeId), images.get(a.nodeId)),
        iconDistance(images.get(n.nodeId), images.get(a.nodeId))).toFixed(2)) }))
      .sort((a,b) => a.distance - b.distance);
    const best = ranked[0];
    const record = { target: n.nodeId, name: n.name, best, alternatives: ranked.slice(1, 4) };
    // 防止「底图」素材吞掉内容，文字摘要不一致必须复核。
    const digest = options.find(a => a.nodeId === best.nodeId).textDigest || [];
    const descendants = new Set([n.nodeId]);
    for (const child of nodes) if (descendants.has(child.parentId)) descendants.add(child.nodeId);
    const texts = nodes.filter(t => t.type === "TEXT" && descendants.has(t.nodeId))
      .map(t => (t.text || "").replace(/\s+/g," ").trim().slice(0,48)).filter(Boolean);
    const mismatch = texts.length > 12 || JSON.stringify(texts) !== JSON.stringify(digest);
    if (mismatch) record.reason = "text-mismatch";
    if (mismatch || best.distance > 6 || (ranked[1] && ranked[1].distance - best.distance < .45) || covered(n.nodeId)) {
      review.push(record);
      continue;
    }
    const group = ranked.filter(a => a.key === best.key && a.state);
    const normal = group.find(a => a.state === "normal");
    const alt = group.find(a => a.state === "hover" || a.state === "selected");
    const paired = normal && alt && group.length === 2;
    const role = paired ? alt.state === "selected" ? "Toggle" : "Button"
      : /按钮|关闭|button|close/i.test(best.name) ? "Button" : "Image";
    layers.push({ nodeId: n.nodeId, name: best.key || best.name, role,
      sourceId: paired ? normal.nodeId : best.nodeId, stateId: paired ? alt.nodeId : undefined,
      selected: role === "Toggle" ? best.state === "selected" : undefined, shared: role === "Button" });
    used.add(n.nodeId);
    pairs.push(record);
  }
  // 只有同级选项中恰好一项选中，才建议互斥。
  for (const layer of layers.filter(l => l.role === "Toggle")) {
    const parent = parents.get(layer.nodeId);
    const peers = layers.filter(l => l.role === "Toggle" && parents.get(l.nodeId) === parent);
    if (peers.length > 1 && peers.filter(l => l.selected).length === 1) layer.group = "Options_" + parent;
  }
  // 只把选中项内与独立角标一致的图形建议给同组，仍由调用者复核是否已经烘入。
  for (const layer of layers.filter(l => l.group && l.selected)) {
    const card = nodes.find(n => n.nodeId === layer.nodeId);
    const marks = review.filter(r => /^(选中|勾选|checkmark)$/i.test(r.best.name) && r.best.distance < 1 &&
      !r.reason && (!r.alternatives.length || r.alternatives[0].distance - r.best.distance >= .45) &&
      isChildOf(r.target, card.nodeId));
    if (marks.length !== 1) continue;
    const mark = nodes.find(n => n.nodeId === marks[0].target);
    for (const peer of layers.filter(l => l.group === layer.group)) {
      if (!similarSize(card.bounds, nodes.find(n => n.nodeId === peer.nodeId).bounds)) continue;
      peer.badge = { sourceId: marks[0].best.nodeId, x: mark.bounds.x-card.bounds.x, y: mark.bounds.y-card.bounds.y };
    }
  }
  function isChildOf(id, ancestor) {
    for (let p = parents.get(id); p; p = parents.get(p)) if (p === ancestor) return true;
    return false;
  }
  // 轨道和填充一般是同级元素，优先保留原始比例。
  for (const layer of layers) {
    if (!/加载条底|进度条底|track|progress.*background/i.test(layer.name)) continue;
    const track = nodes.find(n => n.nodeId === layer.nodeId);
    const parent = nodes.find(n => n.nodeId === track.parentId);
    const fills = assets.filter(a => /^(加载条|进度条|fill|progress.*fill)$/i.test(a.name)
      && a.bounds.width <= track.bounds.width && a.bounds.width >= track.bounds.width*.9 && a.bounds.height <= track.bounds.height);
    const siblings = nodes.filter(n => n.parentId === track.parentId && n !== track);
    if (!parent || !similarSize(parent.bounds, track.bounds) || siblings.length !== 1 || fills.length !== 1 ||
        Math.abs(siblings[0].bounds?.height - fills[0].bounds.height) > 2 || !siblings[0].bounds ||
        siblings[0].bounds.width > fills[0].bounds.width || layers.some(l => l.nodeId === siblings[0].nodeId)) continue;
    Object.assign(layer, { role: "Slider", name: "Progress", nodeId: parent.nodeId, stateId: fills[0].nodeId,
      value: siblings[0].bounds.width / fills[0].bounds.width });
  }
  // 裁剪框内有单一溢出组时，可直接提取完整内容并用原框高度建立视口。
  for (const n of nodes.filter(n => n.clipsContent && n.bounds && !covered(n.nodeId) && !used.has(n.nodeId))) {
    const children = nodes.filter(c => c.parentId === n.nodeId);
    if (children.length !== 1) continue;
    const c = children[0];
    if (!c.bounds || !["GROUP","FRAME","INSTANCE"].includes(c.type) || c.bounds.height <= n.bounds.height + 2 ||
      Math.abs(c.bounds.width - n.bounds.width) > 2 || Math.abs(c.bounds.y - n.bounds.y) > 1 ||
      layers.some(l => l.nodeId === c.nodeId || isChildOf(l.nodeId, c.nodeId))) continue;
    layers.push({ nodeId: c.nodeId, name: n.name || "Scroll", role: "ScrollRect", viewportHeight: n.bounds.height });
    used.add(c.nodeId);
  }
  // 名称只能提供线索，滚动区域需要确认实际内容高度。
  const controls = nodes.filter(n => n.interactive || /按钮|关闭|button|close|slider|进度|滚动|scroll/i.test(n.name))
    .map(n => ({ nodeId: n.nodeId, name: n.name, role: /slider|进度/i.test(n.name) ? "Slider" :
      /scroll|滚动/i.test(n.name) ? "ScrollRect" : "Button" }));
  for (const l of layers) if (l.role !== "Image") controls.push({ nodeId: l.nodeId, name: l.name, role: l.role });
  const sceneHint = backgrounds.length === 1 && backgrounds[0].imageFill && !backgrounds[0].effects?.length;
  return { suggestedMode: !backgrounds.length ? "panel" : sceneHint && root.clipsContent ? "overlay" : "static",
    nodeId: root.nodeId, assetCount: assets.length, backgrounds, pairs, review, controls,
    overlayExclude: backgrounds.filter(b => b.imageFill).map(b => b.nodeId),
    bakeBackgroundThrough: backgrounds.at(-1)?.nodeId, recipe: { layers } };
}
