import fs from "node:fs";
import path from "node:path";

const idPattern = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/;
const states = new Set(["pending","unconfirmed","imported","unchanged","failed","restored","skipped"]);
const directory = project => path.join(project, "Library", "Figma2Unity", "Imports");

/** 仅从已连接工程读取进度。日志只提供提示，写入时 Unity 必须重新核实原始输入。 */
export function checkpoint(project, id) {
  if (!idPattern.test(id)) throw new Error("Invalid import job ID.");
  const file = path.join(directory(project), id + ".json");
  let info;
  try { info = fs.lstatSync(file); }
  catch (error) { if (error.code === "ENOENT") return null; throw error; }
  if (!info.isFile() || info.size > 65536) throw new Error("Invalid import checkpoint.");
  const record = JSON.parse(fs.readFileSync(file, "utf8"));
  if (record?.version !== 1 || record.id !== id || !Array.isArray(record.entries) ||
      !record.entries.length || record.entries.length > 50 || record.entries.some(e => !states.has(e?.state)))
    throw new Error("Invalid import checkpoint.");
  const entries = record.entries.map(({state}, index) => ({index, state}));
  return {jobId:id, updatedAt:info.mtime.toISOString(), entries,
    completed:entries.filter(e => ["imported","unchanged"].includes(e.state)).length, total:entries.length};
}

/** 同步调用若在返回任务号前中断，可按时间查回最近的记录。 */
export function recentImports(project) {
  const dir = directory(project);
  if (!fs.existsSync(dir)) return [];
  return fs.readdirSync(dir).filter(name => name.endsWith(".json") && idPattern.test(name.slice(0,-5)))
    .map(name => ({jobId:name.slice(0,-5), updatedAt:fs.statSync(path.join(dir,name)).mtime.toISOString()}))
    .sort((a,b) => b.updatedAt.localeCompare(a.updatedAt)).slice(0,20);
}
