import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const rootDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");

test("MCP server exposes the Figma2Unity tools", async (t) => {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(), "figma2unity-mcp-"));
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

  const client = new Client({ name: "figma2unity-test", version: "1.0.0" });
  t.after(async () => {
    await client.close();
  });

  let log = "";
  transport.stderr.on("data", (chunk) => { log += chunk; });
  await client.connect(transport);
  const tools = await client.listTools();
  const names = tools.tools.map((tool) => tool.name).sort();
  assert.deepEqual(names, [
    "figma2unity_analyze_screen",
    "figma2unity_audit_shared",
    "figma2unity_cancel",
    "figma2unity_catalog_assets",
    "figma2unity_cleanup_imports",
    "figma2unity_compare_screens",
    "figma2unity_export_screens",
    "figma2unity_extract_component",
    "figma2unity_get_diagnostics",
    "figma2unity_get_screen_details",
    "figma2unity_import_packages",
    "figma2unity_job_status",
    "figma2unity_list_imported",
    "figma2unity_list_pages",
    "figma2unity_list_reusable_assets",
    "figma2unity_list_screens",
    "figma2unity_list_unity_targets",
    "figma2unity_render_screens",
    "figma2unity_render_unity",
    "figma2unity_resolve_id",
    "figma2unity_status",
    "figma2unity_validate_plan",
  ]);

  const status = await client.callTool({ name: "figma2unity_status", arguments: {} });
  assert.equal(status.isError, undefined);
  const payload = JSON.parse(status.content[0].text);
  assert.equal(payload.bridge.port > 0, true);
  assert.equal(payload.pairing.token, undefined);
  // 仍兼容显式配对，启动日志中不能出现同一凭据。
  const manual = await client.callTool({ name: "figma2unity_status", arguments: { includeToken: true } });
  const token = JSON.parse(manual.content[0].text).pairing.token;
  assert.equal(token.length >= 24, true);
  assert.equal(log.includes(token), false);
});
