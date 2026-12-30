// 独立开发插件。只生成联调样例，正式导出插件不提供写入设计稿的命令。
var font = { family: "Inter", style: "Regular" };
var ink = { r: 0.08, g: 0.13, b: 0.22 };
var accent = { r: 0.16, g: 0.27, b: 0.85 };
var white = { r: 1, g: 1, b: 1 };

function place(parent, node, name, x, y, color) {
  parent.appendChild(node);
  node.name = name;
  node.x = x;
  node.y = y;
  node.fills = [{ type: "SOLID", color: color }];
  return node;
}

function label(parent, text, y, size, color) {
  var node = place(parent, figma.createText(), text, 40, y, color);
  node.fontName = font;
  node.fontSize = size;
  node.characters = text;
}

function screen(parent, x, name, title, action, legacy) {
  var frame = place(parent, figma.createFrame(), name, x, 72, white);
  frame.resize(360, 640);
  var color = legacy ? ink : accent;
  var mark = place(frame, figma.createEllipse(), "Brand", 40, 56, color);
  mark.resize(40, 40);
  label(frame, title, 128, 28, ink);
  label(frame, "Email address", 208, 16, ink);
  var field = place(frame, figma.createRectangle(), "Email field", 40, 240, { r: 0.92, g: 0.94, b: 0.98 });
  field.resize(280, 56);
  field.cornerRadius = 12;
  var button = place(frame, figma.createRectangle(), "Primary", 24, 344, color);
  button.resize(312, 56);
  button.cornerRadius = 16;
  label(frame, action, 361, 18, white);
  return frame;
}

/** 先等待字体，写入前复查空稿，避免重复运行或异步等待期间覆盖用户内容。 */
async function createFixture() {
  await figma.loadFontAsync(font);
  var first = figma.currentPage;
  if (figma.root.children.length !== 1 || first.children.length !== 0) {
    throw new Error("Please run in a new, empty design file.");
  }
  var second = figma.createPage();
  first.name = "Account";
  second.name = "Account recovery";
  var section = figma.createSection();
  first.appendChild(section);
  section.name = "Release";
  section.resizeWithoutConstraints(864, 768);
  var login = screen(section, 48, "登录", "Welcome back", "Sign in", false);
  var signup = screen(section, 456, "注册", "Create account", "Sign up", false);
  screen(second, 0, "找回密码", "Reset password", "Send reset link", false);
  screen(second, 424, "登录旧版", "Welcome back", "Sign in", true);
  figma.viewport.scrollAndZoomIntoView([login, signup]);
}

createFixture().then(function () {
  figma.closePlugin("F2U created 2 pages and 4 screens.");
}).catch(function (error) {
  figma.closePlugin(String(error.message || error));
});
