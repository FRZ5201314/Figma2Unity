import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";

// 账号样例仍由 Unity 仓维护。生成器必须拒绝已含内容或多页的设计稿。
test("desktop fixture refuses a populated page or a multi-page document", async () => {
  const source = fs.readFileSync(new URL("../../DesktopFixture/code.js", import.meta.url), "utf8");
  for (const pages of [[{ children: [{}] }], [{ children: [] }, { children: [] }]]) {
    let attemptedWrite = false;
    const message = await new Promise((resolve) => {
      const figma = {
        root: { children: pages }, currentPage: pages[0],
        loadFontAsync: async () => {}, closePlugin: resolve,
        createPage() { attemptedWrite = true; throw new Error("unexpected write"); },
      };
      vm.runInNewContext(source, { figma });
    });
    assert.match(message, /empty design file/);
    assert.equal(attemptedWrite, false);
  }
});
