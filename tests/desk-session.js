// A session at a desk (HtmlViews.DeskSession.cs): on a wide window the picture has everything below the one bar, up to
// the edges, and the session's tools stand in that bar - the few used all the time, the others with their names behind
// "...", then full screen, max view, disconnect. One area at a time opens at the right (display, clipboard, files,
// connection, keys) and never takes room from the picture. The bar can lie on the picture instead; in the max view a
// capsule is left of it: the session's name, latency and frames, with the pointer on it the tools and the way to the
// other sessions. Gone on the start page and on a narrow window - the phone keeps its own bar (phone-bar.js).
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
    // A tool stands in the bar or, with its name, in the menu behind "...".
    const act = async key => {
      const button = page.locator(`#connection-tab-actions [data-action="${key}"]`);
      if (await button.count()) { return button.click(); }
      const other = page.locator(`.desk-menu [data-action="${key}"]`);
      if (!(await other.isVisible())) { await page.click(".desk-tools .tab-action-more-trigger"); }
      return other.click();
    };
    const until = async (test, seconds = 8) => { for (let i = 0; i < seconds * 5; i++) { if (await test()) return true; await sleep(200); } return false; };
    const frame = () => page.frames().find(f => /\/display\/.+\/screen/.test(f.url()));
    const inside = () => frame().evaluate(() => ({ w: innerWidth, h: innerHeight }));

    check("the start page has no tools", (await root()).desk, "");

    // --- A remote desktop: the bar.
    const places = () => page.evaluate(() => ["[data-nav-home]", "[data-nav-list]", "#tab-plus", ".account-trigger"].map(selector => Math.round(document.querySelector(selector).getBoundingClientRect().left)));
    const atHome = await places();
    await page.evaluate(id => window.MatgateOpenServerTab(id), rdp.id);
    check("a picture arrives", await until(async () => frame() && (await frame().evaluate(() => window.__screen ? window.__screen.frames : 0).catch(() => 0)) >= 1, 45), true);
    await sleep(1200);
    check("a session on a wide window: at a desk, the picture beside the bar", await root(), { desk: "1", at: "beside", fold: "", panel: "" });
    const now = await places();
    check("the bar is the one of the start page: places and account where they were, the plus behind the new tab", [now[0] === atHome[0], now[1] === atHome[1], now[3] === atHome[3], now[2] > atHome[2]], [true, true, true, true]);
    const row = await box(".shell-page-row"), tools = await box(".desk-tools"), last = await box(".desk-row"), search = await box(".shell-nav-search");
    check("tools and the last three stand in it, side by side; the search makes room for them", [tools[1] >= row[1] && tools[3] <= row[3], last[0] >= tools[2], search], [true, true, null]);
    const picture = await page.evaluate(() => { const f = [...document.querySelectorAll("iframe")].find(x => /\/screen/.test(x.src) && x.offsetWidth); const r = f.getBoundingClientRect(); return [r.left, r.top, r.right, r.bottom].map(Math.round); });
    check("the picture has everything below the bar, up to the edges", [picture[0], picture[1] - row[3] <= 2 && picture[1] >= row[3], picture[2], picture[3]], [0, true, 1440, 900]);
    check("in the bar: the few tools used all the time", (await keysOf(".desk-tools")).filter(k => k !== "sound"), ["clipboard", "keys", "resolution", "files"]);
    check("at its end full screen, max view, disconnect", await keysOf(".desk-row"), ["fullscreen", "fold", "disconnect"]);
    await page.click(".desk-tools .tab-action-more-trigger");
    await sleep(300);
    const more = await page.evaluate(() => [...document.querySelectorAll(".desk-menu [data-action]")].filter(b => b.offsetWidth).map(b => [b.dataset.action, !!b.closest(".desk-view") || b.textContent.trim().length > 2]));
    check("the others behind \"...\", with their names, and the zoom", [["paste", "cad", "connection", "popOut", "zoomOut", "zoomValue", "zoomIn", "fit"].filter(k => !more.some(([key]) => key === k)), more.every(([, named]) => named)], [[], true]);
    await page.click(".desk-tools .tab-action-more-trigger");
    check("the state shows as a capsule in the bar", await page.evaluate(() => { const s = document.getElementById("status-metrics").getBoundingClientRect(), r = document.querySelector(".shell-page-row").getBoundingClientRect(); return s.width > 0 && s.top >= r.top && s.bottom <= r.bottom; }), true);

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
      check(`${name}: its button says so`, await page.getAttribute(`:is(#connection-tab-actions, .desk-menu) [data-action="${key}"]`, "aria-expanded"), "true");
    }
    check("the picture kept its size all the while", await inside(), before);
    await act("keys");
    await sleep(300);
    check("the same button closes it", [await box("#desk-keys"), (await root()).panel], [null, ""]);

    // The numbers in the bar lead to the connection's area as well.
    await page.click("#status-metrics");
    await sleep(300);
    check("a press on the numbers opens the connection's area", (await root()).panel, "connection");
    await page.click("#status-metrics");
    await sleep(300);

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
    check("larger: 125 %, said between the buttons - and the menu stays for the next step", [await until(async () => (await scale()) === 125), await until(async () => /125/.test(await page.textContent("[data-action='zoomValue']"))), await page.locator(".desk-menu").isVisible()], [true, true, true]);
    await act("fit");
    check("fit: 100 % again", await until(async () => (await scale()) === 100), true);
    await until(async () => /100/.test(await page.textContent("[data-action='zoomValue']")));
    if (await page.locator(".desk-menu").isVisible()) { await page.click(".desk-tools .tab-action-more-trigger"); }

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

    // --- The max view: a capsule is left, the picture has the window.
    await act("fold");
    await page.mouse.move(700, 600);
    check("max view: the whole window is the picture", await until(async () => { const i = await inside(); return i.w === 1440 && i.h === 900; }), true);
    const capsule = async () => ({ at: await box(".shell-page-row"), name: (await page.textContent("#desk-switch")).trim(), tools: await keysOf(".desk-tools"), end: await keysOf(".desk-row"), others: [await box(".shell-nav-links"), await box("#session-tabs"), await box(".shell-nav-end")] });
    await sleep(400);
    const rest = await capsule();
    check("a capsule in the middle of the top: the session's name and its numbers, nothing else", [(await root()).fold, rest.name, rest.tools, rest.end, rest.others, Math.abs(rest.at[0] + rest.at[2] - 1440) <= 2, !!(await box("#status-metrics"))], ["1", "Test-RDP", [], [], [null, null, null], true, true]);
    check("one sees through it", await page.evaluate(() => Number((getComputedStyle(document.querySelector(".shell-page-row")).backgroundColor.match(/[\d.]+\)$/) || ["1"])[0].replace(")", "")) <= .4), true);
    await page.mouse.move(720, rest.at[1] + 10);
    await sleep(300);
    const open = await capsule();
    check("with the pointer on it: the tools, and the way back", [open.tools.filter(k => k !== "sound"), open.end, open.at[2] - open.at[0] > rest.at[2] - rest.at[0]], [["clipboard", "keys", "resolution", "files"], ["fullscreen", "fold", "disconnect"], true]);
    await act("clipboard");
    await sleep(300);
    await page.mouse.move(400, 700);
    await sleep(300);
    const clip = await box("#clip-panel");
    check("an area opens below it, and the capsule stays open with it", [!!clip && clip[1] >= open.at[3], (await capsule()).tools.length > 0], [true, true]);
    await act("clipboard");
    await page.mouse.move(400, 700);
    await sleep(300);
    check("closed, the capsule rests again", (await capsule()).tools, []);
    await page.reload({ waitUntil: "networkidle" });
    await until(async () => (await root()).desk === "1", 20);
    check("kept over a reload", (await root()).fold, "1");
    await until(async () => frame() && (await frame().evaluate(() => window.__screen ? window.__screen.frames : 0).catch(() => 0)) >= 1, 45);
    await page.click("#desk-switch");
    await sleep(300);
    const others = await page.evaluate(() => [...document.querySelectorAll(".toolbar-menu-panel[data-menu-dynamic]:not([hidden]) .toolbar-menu-item")].map(item => item.textContent.trim()));
    check("its name leads to the other sessions, Home and a new connection", others, ["Test-RDP", "Home", "New connection"]);
    await page.click("#desk-switch");
    await sleep(300);
    check("a second press closes that", await page.locator(".toolbar-menu-panel[data-menu-dynamic]:not([hidden])").count(), 0);
    await page.hover(".shell-page-row");
    await act("fold");
    check("back: the bar is there again", [await until(async () => !!(await box(".shell-nav-links")) && !!(await box("#session-tabs"))), (await root()).fold], [true, ""]);

    // --- A terminal: its own tools and keys.
    await page.evaluate(id => window.MatgateOpenServerTab(id), ssh.id);
    const shell = () => page.frames().find(f => /\/ssh\/.+\/terminal/.test(f.url()));
    await until(async () => shell() && (await shell().evaluate(() => (document.querySelector(".xterm-rows") || {}).textContent || "").catch(() => "")).includes("$"), 30);
    await sleep(600);
    check("a terminal has clipboard, keys and files, no display", await keysOf(".desk-tools"), ["clipboard", "keys", "files"]);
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

    // --- The way to the start page and back, the narrow window, many tabs.
    await page.click("[data-nav-home]");
    await sleep(600);
    check("Home leads to the start page, without tools, the tabs still there", [(await root()).desk, await page.evaluate(() => document.querySelectorAll("#session-tabs .session-tab:not(.session-tab--add)").length)], ["", 2]);
    await page.click("#session-tabs .session-tab:not(.session-tab--add) .session-tab-main");
    check("a tab brings the session and its tools back", await until(async () => (await root()).desk === "1"), true);
    await page.setViewportSize({ width: 820, height: 900 });
    check("a narrow window has them in its own row", await until(async () => (await root()).desk === ""), true);
    await page.setViewportSize({ width: 940, height: 700 });
    await until(async () => (await root()).desk === "1");
    await sleep(500);
    const tight = await page.evaluate(() => { const bar = document.querySelector(".shell-page-row"); return [bar.scrollWidth <= bar.clientWidth + 1, document.querySelectorAll(".desk-tools > [data-action]").length >= 3, document.documentElement.hasAttribute("data-nav-icons"), document.querySelector(".account-trigger").getBoundingClientRect().right <= innerWidth]; });
    check("a tight bar: nothing pushed out of it, at least three tools, the places as icons", tight, [true, true, true, true]);
    // The session says something at any time, and the bar is built anew: the open menu stays, until something in it is chosen.
    const menu = page.locator("body > .desk-menu");
    await page.click(".desk-tools .tab-action-more-trigger");
    await page.setViewportSize({ width: 944, height: 700 });
    await sleep(700);
    check("the menu stays open when the bar is built anew", await menu.isVisible(), true);
    await page.click(".desk-tools .tab-action-more-trigger");
    check("its button closes it", await menu.isVisible(), false);
    await page.setViewportSize({ width: 1440, height: 900 });
    await sleep(500);

    // --- A finger on the capsule: there is no pointer to rest on it, so the first tap opens it and presses nothing.
    const tablet = await b.newContext({ viewport: { width: 1180, height: 820 }, hasTouch: true, isMobile: true, storageState: await page.context().storageState() });
    const touch = await tablet.newPage();
    await touch.goto(BASE + "/?open=" + ssh.id, { waitUntil: "networkidle" });
    await touch.waitForSelector(".desk-row [data-action='fold']", { timeout: 20000 });
    await sleep(1500);
    await touch.tap(".desk-row [data-action='fold']");
    await sleep(500);
    const seenOf = () => touch.evaluate(() => [document.querySelector(".desk-tools").getClientRects().length > 0, document.documentElement.dataset.deskPanel || "", document.querySelectorAll(".toolbar-menu-panel[data-menu-dynamic]:not([hidden])").length]);
    const name = await touch.locator("#desk-switch").boundingBox();
    await touch.touchscreen.tap(name.x + name.width / 2, name.y + name.height / 2);
    await sleep(500);
    check("a tap on the capsule opens it and presses nothing in it", await seenOf(), [true, "", 0]);
    await touch.touchscreen.tap(600, 600);
    await sleep(400);
    check("a tap into the picture closes it", await seenOf(), [false, "", 0]);
    await tablet.close();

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
