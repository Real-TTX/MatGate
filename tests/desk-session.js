// A session at a desk (0.91.0, HtmlViews.DeskSession.cs): on a wide window the picture fills the page and the bars are
// cards - tabs, state and areas at the top, the session's tools at the left, zoom and full screen at the bottom. One
// area at a time opens at the right (display, clipboard, files, connection, keys) and never takes room from the
// picture. The bars stand beside the picture or over it, fold into a capsule, and are gone on the start page, on a
// narrow window and in the minimal view - the phone keeps its own bar (phone-bar.js).
const { chromium } = require("playwright-core");
const path = require("path");
const os = require("os");
const BASE = "http://127.0.0.1:18091";
const shots = process.env.SHOTS || os.tmpdir();
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};

(async () => {
  const b = await chromium.launch({ headless: true });
  try {
    const context = await b.newContext({ viewport: { width: 1440, height: 900 }, permissions: ["clipboard-read", "clipboard-write"] });
    const page = await context.newPage();
    page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
    await page.goto(BASE + "/login", { waitUntil: "networkidle" });
    await page.fill("input[name='username']", "admin");
    await page.fill("input[name='password']", "test-only-pw");
    await Promise.all([page.waitForURL(u => !/login/.test(u.toString()), { timeout: 20000 }), page.click(".login-submit")]);
    await sleep(800);

    const servers = () => page.evaluate(async () => {
      const text = await (await fetch("/", { credentials: "same-origin" })).text();
      return JSON.parse(text.match(/const availableServers = (\[.*?\]);/s)[1]);
    });
    // The RDP connection of display.js and an SSH one on MatGate's own engine, made here when they are not there.
    const connection = async (name, protocol, fields) => {
      const existing = (await servers()).find(s => s.name === name);
      if (existing) { return existing; }
      await page.goto(BASE + "/admin/servers/new", { waitUntil: "networkidle" });
      await sleep(400);
      await page.evaluate(([n, p, f]) => {
        document.querySelector("[data-protocol-option='" + p + "']").click();
        const set = (field, value) => {
          const all = [...document.querySelectorAll("[name='" + field + "']")];
          const el = all.find(e => !e.disabled) || all[0];
          if (!el) { return; }
          el.value = value;
          el.dispatchEvent(new Event("input", { bubbles: true }));
          el.dispatchEvent(new Event("change", { bubbles: true }));
        };
        Object.entries({ name: n, ...f }).forEach(([field, value]) => set(field, value));
        document.querySelector("[name='name']").form.requestSubmit();
      }, [name, protocol, fields]).catch(() => {});
      await sleep(1500);
      return (await servers()).find(s => s.name === name);
    };
    const rdp = await connection("Test-RDP", "Rdp", { host: "desktop", port: "3389", targetUserName: "demo", targetPassword: "demo-only-pw", keyboardLayout: "en-us-qwerty", engine: "" });
    const ssh = await connection("Desk-SSH", "Ssh", { host: "ssh", port: "2222", targetUserName: "demo", targetPassword: "demo-only-pw", engine: "" });
    await page.goto(BASE + "/", { waitUntil: "networkidle" });
    await page.evaluate(() => { localStorage.removeItem("matgate.desk.bar"); localStorage.removeItem("matgate.desk.fold"); });
    await page.reload({ waitUntil: "networkidle" });
    await sleep(500);

    const root = () => page.evaluate(() => ({ desk: document.documentElement.dataset.desk || "", at: document.documentElement.dataset.barAt || "", fold: document.documentElement.dataset.deskFold || "", panel: document.documentElement.dataset.deskPanel || "" }));
    const box = selector => page.evaluate(s => {
      const el = document.querySelector(s);
      const r = el && el.getBoundingClientRect();
      return r && r.width > 0 && r.height > 0 && getComputedStyle(el).visibility !== "hidden" ? [r.left, r.top, r.right, r.bottom].map(Math.round) : null;
    }, selector);
    const keysOf = selector => page.evaluate(s => [...document.querySelectorAll(s + " [data-action]")].filter(x => x.offsetWidth).map(x => x.dataset.action), selector);
    const act = key => page.click(`#connection-tab-actions [data-action="${key}"]`);
    const until = async (test, seconds = 8) => { for (let i = 0; i < seconds * 5; i++) { if (await test()) return true; await sleep(200); } return false; };
    const frame = () => page.frames().find(f => /\/display\/.+\/screen/.test(f.url()));
    const inside = () => frame().evaluate(() => ({ w: innerWidth, h: innerHeight }));

    check("the start page has no cards", (await root()).desk, "");

    // --- A remote desktop: the cards.
    await page.evaluate(id => window.MatgateOpenServerTab(id), rdp.id);
    check("a picture arrives", await until(async () => frame() && (await frame().evaluate(() => window.__screen ? window.__screen.frames : 0).catch(() => 0)) >= 1, 45), true);
    await sleep(1200);
    check("a session on a wide window: the cards, beside the picture", await root(), { desk: "1", at: "beside", fold: "", panel: "" });
    const row = await box(".shell-page-row"), tools = await box(".desk-tools"), view = await box(".desk-view");
    check("the three cards are there", [!!row, !!tools, !!view], [true, true, true]);
    const picture = await page.evaluate(() => { const f = [...document.querySelectorAll("iframe")].find(x => /\/screen/.test(x.src) && x.offsetWidth); const r = f.getBoundingClientRect(); return [r.left, r.top, r.right, r.bottom].map(Math.round); });
    check("the picture starts below the top card and right of the tools", [picture[1] >= row[3], picture[0] >= tools[2]], [true, true]);
    check("and reaches the edges of the window", [1440 - picture[2] <= 12, 900 - picture[3] <= 12], [true, true]);
    check("the areas and the way out are in the top card", await keysOf(".desk-row"), ["resolution", "clipboard", "files", "connection", "fold", "disconnect"]);
    check("paste and the keys are the first tools", (await keysOf(".desk-tools")).slice(0, 2), ["paste", "keys"]);
    check("zoom and full screen are in the view card", (await keysOf(".desk-view")).filter(k => ["zoomIn", "zoomOut", "zoomValue", "fullscreen"].includes(k)).length, 4);
    check("the state shows as a capsule in the top card", await page.evaluate(() => { const s = document.getElementById("status-metrics").getBoundingClientRect(), r = document.querySelector(".shell-page-row").getBoundingClientRect(); return s.width > 0 && s.top >= r.top && s.bottom <= r.bottom; }), true);

    // --- The areas: one at a time, over the picture.
    const before = await inside();
    const AREAS = { resolution: ["display", "#resolution-dialog"], clipboard: ["clipboard", "#clip-panel"], files: ["files", "#desk-files"], connection: ["connection", "#status-metrics-panel"], keys: ["keys", "#desk-keys"] };
    for (const [key, [name, selector]] of Object.entries(AREAS)) {
      await act(key);
      await sleep(350);
      const open = [];
      for (const [, [other, sel]] of Object.entries(AREAS)) { if (await box(sel)) open.push(other); }
      const at = await box(selector);
      check(`${name}: open alone, at the right, inside the window`, [open, (await root()).panel, !!at && 1440 - at[2] <= 12 && at[1] >= row[3] && at[3] <= 900], [[name], name, true]);
      check(`${name}: its button says so`, await page.getAttribute(`#connection-tab-actions [data-action="${key}"]`, "aria-expanded"), "true");
    }
    check("the picture kept its size all the while", await inside(), before);
    await act("keys");
    await sleep(300);
    check("the same button closes it", [await box("#desk-keys"), (await root()).panel], [null, ""]);

    // --- Display: a choice leaves the area open and shows it.
    await act("resolution");
    await sleep(300);
    await page.click("#resolution-dialog [data-desk-bar='over']");
    check("over the picture: the picture has the whole window", await until(async () => { const i = await inside(); return i.w === 1440 && i.h === 900; }), true);
    check("the area stayed open and shows the choice", [(await root()).at, (await root()).panel, await page.getAttribute("#resolution-dialog [data-desk-bar='over']", "aria-pressed")], ["over", "display", "true"]);
    await page.screenshot({ path: path.join(shots, "desk-over.png") });
    await page.click("#resolution-dialog [data-desk-bar='beside']");
    check("and beside again", await until(async () => { const i = await inside(); return i.w === before.w && i.h === before.h; }), true);
    await page.click("#resolution-dialog .dialog-x");
    await sleep(300);
    check("its cross closes it", (await root()).panel, "");

    // --- Zoom: a step of 25 %, and back to the window.
    const scale = () => frame().evaluate(() => window.MatgateScreen.state().scale);
    await act("fit");
    await until(async () => (await scale()) === 100);
    await act("zoomIn");
    check("larger: 125 %, said between the buttons", [await until(async () => (await scale()) === 125), await until(async () => /125/.test(await page.textContent("[data-action='zoomValue']")))], [true, true]);
    await act("fit");
    check("fit: 100 % again", await until(async () => (await scale()) === 100), true);
    await until(async () => /100/.test(await page.textContent("[data-action='zoomValue']")));

    // --- Clipboard: what was pasted is listed; a long text is cut, it does not push the list's buttons out of the area.
    await page.evaluate(() => navigator.clipboard.writeText("Angebot 2026-118: drei Arbeitsplätze, Lieferung in Kalenderwoche 3, Aufbau am selben Tag"));
    await act("clipboard");
    await until(async () => page.locator("#clip-panel [data-clip-action='text']").isVisible());
    await page.click("#clip-panel [data-clip-action='text']");
    check("the clipboard's area lists what was pasted", await until(async () => (await page.locator("[data-clip-from='here'] li").count()) === 1), true);
    const again = await box("[data-clip-from='here'] li .desk-list-button"), clips = await box("#clip-panel");
    check("a long text leaves its button in sight", [!!again && again[2] <= clips[2] - 8, await page.evaluate(() => { const body = document.querySelector("#clip-panel .dialog-body, #clip-panel .clip-panel-body") || document.getElementById("clip-panel"); return body.scrollWidth <= body.clientWidth; })], [true, true]);
    await act("clipboard");
    await sleep(300);

    // --- Folded: a capsule is left, the picture has the window.
    await act("fold");
    check("folded: the whole window is the picture", await until(async () => { const i = await inside(); return i.w === 1440 && i.h === 900; }), true);
    check("and only the state and the way back are left", [(await root()).fold, await box(".desk-tools"), await box(".desk-view"), await keysOf(".desk-row")], ["1", null, null, ["fold"]]);
    await page.reload({ waitUntil: "networkidle" });
    await until(async () => (await root()).desk === "1", 20);
    check("kept over a reload", (await root()).fold, "1");
    await until(async () => frame() && (await frame().evaluate(() => window.__screen ? window.__screen.frames : 0).catch(() => 0)) >= 1, 45);
    await act("fold");
    check("unfolded: the cards are back", [await until(async () => !!(await box(".desk-tools"))), (await root()).fold], [true, ""]);

    // --- A terminal: its own tools and keys.
    await page.evaluate(id => window.MatgateOpenServerTab(id), ssh.id);
    const shell = () => page.frames().find(f => /\/ssh\/.+\/terminal/.test(f.url()));
    await until(async () => shell() && (await shell().evaluate(() => (document.querySelector(".xterm-rows") || {}).textContent || "").catch(() => "")).includes("$"), 30);
    await sleep(600);
    check("a terminal has the files beside clipboard and connection, no display", await keysOf(".desk-row"), ["clipboard", "files", "connection", "fold", "disconnect"]);
    const letters = () => shell().evaluate(() => window.MatgateTerminal.fontSize());
    const size = await letters();
    await act("zoomIn");
    check("larger letters, the size between the buttons", [await until(async () => (await letters()) === size + 1), await until(async () => (await page.textContent("[data-action='zoomValue']")).trim() === String(size + 1))], [true, true]);
    await act("zoomOut");
    await act("keys");
    await sleep(300);
    const screenText = () => shell().evaluate(() => document.querySelector(".xterm-rows").textContent);
    await shell().evaluate(() => window.MatgateTerminal.focus());
    await page.keyboard.type("echo desk-$((40+2))");
    await page.click("#desk-keys [data-key='desk-enter']");
    check("a key of the area reaches the shell", await until(async () => /desk-42/.test(await screenText())), true);
    // A held Ctrl counts for the next letter typed: Ctrl+C gives a fresh prompt.
    await page.keyboard.type("not-run");
    await page.click("#desk-keys [data-key='desk-hold-ctrl']");
    await page.keyboard.press("c");
    check("Ctrl held in the area counts for the next letter", await until(async () => /not-run\^C/.test(await screenText())), true);
    await act("connection");
    await sleep(300);
    check("the connection's area offers to connect anew", await page.locator("[data-desk-reconnect]").count(), 1);
    await act("connection");

    // --- The menu beside it, the way back, the narrow window, the minimal view.
    await page.click(".desk-lead [data-shell-nav-toggle]");
    await sleep(500);
    const nav = await box("#server-manager"), rowNow = await box(".shell-page-row");
    check("the menu opens beside the cards, not over them", !!nav && nav[2] <= rowNow[0], true);
    await page.click(".desk-lead [data-shell-nav-toggle]");
    await page.click("#desk-back");
    await sleep(600);
    check("the arrow leads to the start page, without cards", [(await root()).desk, await page.evaluate(() => document.querySelectorAll("#session-tabs .session-tab:not(.session-tab--add)").length)], ["", 2]);
    await page.click("#session-tabs .session-tab:not(.session-tab--add) .session-tab-main");
    check("a tab brings the session and its cards back", await until(async () => (await root()).desk === "1"), true);
    await page.setViewportSize({ width: 820, height: 900 });
    check("a narrow window has no cards", await until(async () => (await root()).desk === ""), true);
    await page.setViewportSize({ width: 1440, height: 420 });
    await until(async () => (await root()).desk === "1");
    await sleep(500);
    const low = await box(".desk-tools"), foot = await box(".desk-view");
    check("a low window: the tools end above the view card, the rest is in a menu", [low[3] <= foot[1], await page.locator(".desk-tools .tab-action-more-trigger").count()], [true, 1]);
    // The session says something at any time, and the bar is built anew: the open menu stays, until something in it is chosen.
    const menu = page.locator("body > .tab-action-overflow-panel:not(.mobile-tab-menu-panel)");
    await page.click(".desk-tools .tab-action-more-trigger");
    await page.setViewportSize({ width: 1440, height: 424 });
    await sleep(700);
    check("the menu stays open when the bar is built anew", await menu.isVisible(), true);
    await page.click(".desk-tools .tab-action-more-trigger");
    check("its button closes it", await menu.isVisible(), false);
    await page.setViewportSize({ width: 1440, height: 900 });
    await sleep(500);

    for (let i = 0; i < 2; i++) { await act("disconnect").catch(() => {}); await sleep(900); }
    await page.evaluate(async name => {
      const list = new DOMParser().parseFromString(await (await fetch("/admin?tab=servers", { credentials: "same-origin" })).text(), "text/html");
      const row = [...list.querySelectorAll("tr")].find(r => ((r.querySelector("td") || {}).textContent || "").trim() === name);
      const form = row && row.querySelector("form[action$='/delete']");
      if (form) { await fetch(form.getAttribute("action"), { method: "POST", body: new FormData(form), credentials: "same-origin", redirect: "manual" }); }
    }, "Desk-SSH");
  } catch (e) {
    console.log("ABORTED: " + e.message);
    failures.push("aborted");
  }
  await b.close();
  console.log(failures.length ? "\n" + failures.length + " failed: " + failures.join(", ") : "\nall ok");
  process.exit(failures.length ? 1 : 0);
})();
