// 在像素掩码上建立积分图，让多个重叠层的矩形查询保持常数开销。
function counter(mask, width, height) {
  const stride = width + 1;
  const sums = new Uint32Array(stride * (height + 1));
  for (let y = 0; y < height; y++) {
    let count = 0;
    for (let x = 0; x < width; x++) {
      count += mask[y * width + x];
      sums[(y + 1) * stride + x + 1] = sums[y * stride + x + 1] + count;
    }
  }
  return box => {
    if (!(box.width > 0 && box.height > 0)) return 0;
    // 正交相机投影到整数像素边缘时允许微小浮点误差。
    const x = Math.max(0, Math.floor(box.x + .001)), y = Math.max(0, Math.floor(box.y + .001));
    const r = Math.min(width, Math.ceil(right(box) - .001)), b = Math.min(height, Math.ceil(bottom(box) - .001));
    if (r <= x || b <= y) return 0;
    return sums[b * stride + r] - sums[b * stride + x] - sums[y * stride + r] + sums[y * stride + x];
  };
}

function expectedRect(layer, root, text) {
  const b = [text && layer.layoutBounds, layer.exportBounds, layer.bounds]
    .find(rect => rect?.width > 0 && rect.height > 0);
  if (!b || !root) return null;
  return { x:b.x-root.x, y:b.y-root.y, width:b.width, height:b.height };
}

const right = b => b.x + b.width;
const bottom = b => b.y + b.height;
function intersect(a,b) {
  return { x:Math.max(a.x,b.x), y:Math.max(a.y,b.y),
    width:Math.min(right(a),right(b))-Math.max(a.x,b.x),
    height:Math.min(bottom(a),bottom(b))-Math.max(a.y,b.y) };
}

/** 用实际几何和文字排版给出复核依据，重叠区域的像素不能按层相加。 */
export function analyzeVisualDifferences(manifest, layers, mask, width, height) {
  if (!Array.isArray(layers)) return { available:false, reason:"Reload Unity for layer measurements." };
  const count = counter(mask,width,height);
  const design = new Map((manifest.layers || []).map((d,i)=>[d.nodeId,{...d,index:i}]));
  const seen = new Set();
  const candidates = [];
  const previous = [];
  for (const layer of layers) {
    const {nodeId,x,y,width:w,height:h} = layer;
    const d = design.get(nodeId);
    seen.add(nodeId);
    const isText = layer.isText || layer.lines > 0;
    const expected = d && expectedRect(d,manifest.rootBounds,isText);
    const changed = count(layer);
    const atDesign = expected ? count(expected) : 0;
    const evidence = [];
    if (!d) evidence.push({kind:"unexpectedLayer"});
    if (layer.missing) evidence.push({kind:"missingAsset"});
    if (!layer.visible) evidence.push({kind:"hidden"});
    if (w <= 0 || h <= 0) evidence.push({kind:"emptyBounds"});
    if (expected && d.ui?.role !== "ScrollRect" && !d.ui?.followSlider) {
      const delta = [x-expected.x,y-expected.y,w-expected.width,h-expected.height].map(n=>Math.round(n*10)/10);
      if (delta.some(v=>Math.abs(v)>1)) evidence.push({kind:"geometry",delta});
    }
    if (layer.overflow) evidence.push({kind:"textOverflow"});
    if (layer.lines > 0 && d?.text?.characters) {
      const explicitLines = d.text.characters.split(/\r\n?|\n/).length;
      if (layer.lines > explicitLines) evidence.push({kind:"wrapping",lines:layer.lines,explicitLines});
    }
    if (layer.clipped) evidence.push({kind:"maskBoundary"});
    // 仅在有差异的交集检查顺序与重复绘制。层序按实际导入清单遍历顺序比较。
    if (changed && layer.visible) for (const other of previous) {
      const overlap = intersect(layer,other);
      if (overlap.width<=0 || overlap.height<=0 || !count(overlap)) continue;
      const peer = design.get(other.nodeId);
      // 层级化会改变整棵树的遍历顺序，只核对设计中同父级的节点。
      const parent = item => item.ui?.followSlider || item.ui?.parentId || "";
      if (d && peer && peer.index > d.index && parent(d) === parent(peer))
        evidence.push({kind:"order",other:other.nodeId});
      if (layer.sprite && layer.sprite === other.sprite && overlap.width * overlap.height >
          .95 * Math.max(w*h,other.width*other.height)) evidence.push({kind:"duplicateSprite",other:other.nodeId});
      if (evidence.length >= 8) break;
    }
    if (changed && layer.visible) previous.push(layer);
    if (!changed && !atDesign && !layer.missing) continue;
    if (!evidence.length) evidence.push({kind: isText ? "textRendering" : "inspectPixels"});
    candidates.push({nodeId,changed,atDesign,evidence});
  }
  const missingNodes = [...design.keys()].filter(id=>!seen.has(id));
  for (const nodeId of missingNodes) {
    const layer = design.get(nodeId);
    const rect = expectedRect(layer,manifest.rootBounds,layer.kind === "text");
    const atDesign = rect ? count(rect) : 0;
    if (atDesign) candidates.push({nodeId,changed:0,atDesign,evidence:[{kind:"missingLayer"}]});
  }
  const score = row => ["inspectPixels","textRendering"].includes(row.evidence[0].kind) ? 0 : 1;
  candidates.sort((a,b)=>score(b)-score(a) || Math.max(b.changed,b.atDesign)-Math.max(a.changed,a.atDesign));
  return {available:true,missingNodes,total:candidates.length,candidates:candidates.slice(0,20)};
}
