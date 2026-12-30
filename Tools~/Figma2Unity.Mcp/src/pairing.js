import crypto from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";

const BRIDGE_FILE = "bridge.json";
const TOKEN_FILE = "bridge-token";

/**
 * 返回跨平台的本地数据目录。Unity 端会读取同一个目录下的 bridge.json 自动配对。
 */
export function getDataDir() {
  if (process.env.FIGMA2UNITY_DATA_DIR) {
    return path.resolve(process.env.FIGMA2UNITY_DATA_DIR);
  }

  if (process.platform === "win32") {
    const base = process.env.LOCALAPPDATA || path.join(os.homedir(), "AppData", "Local");
    return path.join(base, "Figma2Unity");
  }

  if (process.platform === "darwin") {
    return path.join(os.homedir(), "Library", "Application Support", "Figma2Unity");
  }

  const base = process.env.XDG_CONFIG_HOME || path.join(os.homedir(), ".config");
  return path.join(base, "Figma2Unity");
}

export function ensureDataDir() {
  const dir = getDataDir();
  fs.mkdirSync(dir, { recursive: true });
  return dir;
}

/**
 * Token 持久化：Figma 插件只需首次粘贴，MCP 重启后仍可复用。
 * 需要轮换时删除 bridge-token 文件即可。
 */
export function loadOrCreateToken() {
  const dir = ensureDataDir();
  const tokenPath = path.join(dir, TOKEN_FILE);
  if (fs.existsSync(tokenPath)) {
    const existing = fs.readFileSync(tokenPath, "utf8").trim();
    if (existing.length >= 24) {
      return existing;
    }
  }

  const token = crypto.randomBytes(24).toString("hex");
  fs.writeFileSync(tokenPath, token, { encoding: "utf8", mode: 0o600 });
  return token;
}

export function writeBridgeInfo(info) {
  const dir = ensureDataDir();
  const target = path.join(dir, BRIDGE_FILE);
  const temp = `${target}.${process.pid}.tmp`;
  fs.writeFileSync(temp, JSON.stringify(info, null, 2), { encoding: "utf8", mode: 0o600 });
  fs.renameSync(temp, target);
  return target;
}

export function removeBridgeInfo(startedAt) {
  const info = readBridgeInfo();
  if (info?.pid !== process.pid || info.startedAt !== startedAt) return;
  const target = path.join(getDataDir(), BRIDGE_FILE);
  try {
    fs.unlinkSync(target);
  } catch {
    // 文件不存在时无需处理；关闭 MCP 不应因此报错。
  }
}

export function readBridgeInfo() {
  const target = path.join(getDataDir(), BRIDGE_FILE);
  if (!fs.existsSync(target)) {
    return null;
  }

  try {
    return JSON.parse(fs.readFileSync(target, "utf8"));
  } catch {
    return null;
  }
}
