// Figma 沙箱只加载一个脚本。此段与 MCP 的 ids.js 由协议测试核对。
function idTag(value) {
  var alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
  var a = 2166136261, b = 5381, text = "";
  for (var i = 0; i < value.length; i++) {
    a = Math.imul(a ^ value.charCodeAt(i), 16777619);
    b = Math.imul(b, 33) ^ value.charCodeAt(i);
  }
  for (var j = 0; j < 4; j++) {
    text += alphabet[(a >>> (j * 5 + 6)) & 31];
  }
  for (var k = 0; k < 4; k++) text += alphabet[(b >>> (k * 5)) & 31];
  return text;
}

// 不把文件名、页面名、配对信息或会话号放进可分享的定位符。
function sourceId(key, kind, id) {
  if (!key || key === "figma-local-file") return "";
  var tag = idTag(key);
  var prefix = "F2U-" + kind + "-" + tag.slice(0, 4) + "-" + tag.slice(4);
  if (kind === "F") return prefix;
  if (!/^I?\d+:\d+(;\d+:\d+)*$/.test(id)) return "";
  var body = prefix + "-" + id.replace(/:/g, "A").replace(/;/g, "B");
  return body + "-" + idTag(body).slice(0, 3);
}

export { sourceId };

/** 先校验输入，再用文件标签缩小范围，禁止广播查询未知节点。 */
export function parseSource(value) {
  const id = value.trim().toUpperCase();
  const match = /^F2U-([FPN])-([0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4})(?:-(I?\d+A\d+(?:B\d+A\d+)*)-([0-9A-Z]{3}))?$/.exec(id);
  if (!match || (match[1] === "F") === !!match[3] ||
      (match[3] && idTag(id.slice(0,-4)).slice(0,3) !== match[4])) {
    throw new Error("Invalid Figma2Unity ID. Copy the full ID from the plugin.");
  }
  return { id, kind: match[1], fileId: "F2U-F-" + match[2],
    nativeId: (match[3] || "").replace(/A/g,":").replace(/B/g,";") };
}

/** 多个副本继承相同 pluginData 时停止，不能用文件名或最后一次活跃时间猜。 */
export function uniqueSource(bridge, key) {
  const fileId = sourceId(key, "F");
  if (!fileId) return;
  const matches = bridge.getStatus().figmaClients.filter(c => c.connected && sourceId(c.fileKey,"F") === fileId);
  if (matches.length > 1)
    throw new Error("Duplicate file ID. Close duplicate sessions or assign the copy a new file ID in Figma.");
}

export async function locate(bridge, ref) {
  const candidates = bridge.getStatus().figmaClients.filter(c => c.connected && sourceId(c.fileKey,"F") === ref.fileId);
  if (!candidates.length) throw new Error("File offline or ID expired. Open the file, run Figma2Unity and check pairing.");
  const client = bridge.requirePlugin(candidates[0].clientId);
  uniqueSource(bridge, client.fileKey);
  const result = await bridge.sendPluginCommand(client, {type:"resolve-id",payload:ref}, 30000);
  if (result.fileKey !== client.fileKey || result.sourceId !== ref.id || sourceId(result.fileKey,"F") !== ref.fileId ||
      (ref.kind === "P" && result.pageId !== ref.nativeId) || (ref.kind === "N" && result.nodeId !== ref.nativeId))
    throw new Error("Source changed. Copy the ID again.");
  uniqueSource(bridge, result.fileKey);
  return { ...result, clientId:client.id };
}

/** 根据原始来源过滤历史，旧清单无页号时单独列出，不能当作此页的更新。 */
export function history(report, ref, documentId) {
  const sameFile = report.items.filter(i => documentId ? i.fileKey === documentId : sourceId(i.fileKey,"F") === ref.fileId);
  if (new Set(sameFile.map(i => i.fileKey)).size > 1) throw new Error("Ambiguous historical file ID.");
  return { ...report, items:sameFile.filter(i => ref.kind === "F" ||
    (ref.kind === "P" ? i.sourcePageId === ref.nativeId : i.selectedNodeId === ref.nativeId)),
    unknownPage:ref.kind === "P" ? sameFile.filter(i => !i.sourcePageId) : [] };
}
