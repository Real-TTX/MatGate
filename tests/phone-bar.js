// The phone's one bar (HtmlViews.PhoneBar.cs): nothing stands at the bottom any more. Without a session the header has
// the logo, the files, the open tabs and the menu; with one it is the session's bar - folded only unfold, keyboard and
// paste, half transparent over the picture; unfolded a card as the MatGate app's: back, the session, the open tabs (when
// there are more than one), below them the actions, the end last. Sound and the bar's place are in the display dialog,
// files in the clipboard panel. Beside the picture it takes a line from it, and unfolding never changes the picture's
// size. A terminal's bar always stands beside it, its keys come when asked for.
const { chromium } = require("playwright-core");
const BASE = "http://127.0.0.1:18091";
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};

const CONNECTIONS = [
  ["Test-RDP", "Rdp", { host: "desktop", port: "3389", targetUserName: "demo", targetPassword: "demo-only-pw", keyboardLayout: "en-us-qwerty", engine: "" }],
  ["Test-SSH-eigen", "Ssh", { host: "ssh", port: "2222", targetUserName: "demo", targetPassword: "demo-only-pw", engine: "" }],
];

(async () => {
  const b = await chromium.launch({ headless: true });
  const ctx = await b.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2, permissions: ["clipboard-read", "clipboard-write"] });
  // Whoever chose the normal view on the phone before has the one bar as well.
  await ctx.addInitScript(() => { try { if (!localStorage.getItem("matgate.view.mode.v1")) { localStorage.setItem("matgate.view.mode.v1", "normal"); } } catch (e) {} });
  const page = await ctx.newPage();
  page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
  await page.goto(BASE + "/login", { waitUntil: "networkidle" });
  await page.fill("input[name='username']", "admin");
  await page.fill("input[name='password']", "test-only-pw");
  await Promise.all([page.waitForURL(u => !/login/.test(u.toString()), { timeout: 20000 }), page.click(".login-submit")]);
  await sleep(600);

  const servers = () => page.evaluate(async () => JSON.parse((await (await fetch("/", { credentials: "same-origin" })).text()).match(/const availableServers = (\[.*?\]);/s)[1]));
  let have = await servers();
  for (const [name, protocol, fields] of CONNECTIONS) {
    if (have.find(s => s.name === name)) { continue; }
    await page.goto(BASE + "/admin/servers/new", { waitUntil: "networkidle" });
    await sleep(300);
    await page.evaluate(([n, p, f]) => {
      document.querySelector("[data-protocol-option='" + p + "']").click();
      const set = (field, value) => {
        const all = [...document.querySelectorAll("[name='" + field + "']")];
        const el = all.find(e => !e.disabled) || all[0];
        el.value = value;
        el.dispatchEvent(new Event("change", { bubbles: true }));
      };
      Object.entries(Object.assign({ name: n }, f)).forEach(([field, value]) => set(field, value));
      document.querySelector("[name='name']").form.requestSubmit();
    }, [name, protocol, fields]).catch(() => {});
    await sleep(1500);
  }
  have = await servers();
  const id = name => have.find(s => s.name === name).id;

  // What of the bar one can see, left to right and line by line.
  const bar = () => page.evaluate(() => {
    const seen = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility !== "hidden"; };
    const names = [["#phone-bar-fold", "fold"], [".phone-bar-back", "back"], [".brand", "logo"], [".phone-bar-place", "place"], [".mobile-tab-menu-trigger", "tabs"], [".shell-burger-trigger", "menu"]];
    const header = document.querySelector("body > header");
    const parts = names.map(([css, name]) => [header.querySelector(css), name]).concat([...header.querySelectorAll("#connection-tab-actions > [data-action]")].map(el => [el, el.dataset.action]));
    return parts.filter(([el]) => el && seen(el)).sort(([p], [q]) => { const m = p.getBoundingClientRect(), n = q.getBoundingClientRect(); return Math.abs(m.top - n.top) > 12 ? m.top - n.top : m.left - n.left; }).map(([, name]) => name);
  });
  const picture = () => page.evaluate(() => { const f = [...document.querySelectorAll("iframe")].find(e => e.getBoundingClientRect().height > 0); const r = f.getBoundingClientRect(); return { top: Math.round(r.top), height: Math.round(r.height) }; });
  const frame = pattern => page.frames().filter(f => pattern.test(f.url())).pop();
  const until = async (what, seconds = 30) => { for (let i = 0; i < seconds * 5; i++) { if (await what().catch(() => false)) { return true; } await sleep(200); } return false; };
  const fold = () => page.locator("#phone-bar-fold").tap();
  const action = name => page.locator("#connection-tab-actions > [data-action='" + name + "']").tap();

  // --- The start page: one bar, at the top.
  await page.goto(BASE + "/", { waitUntil: "networkidle" });
  await sleep(500);
  check("the start page's bar", await bar(), ["logo", "place", "tabs", "menu"]);
  check("nothing at the bottom, no second bar", await page.evaluate(() => ({
    view: document.documentElement.dataset.viewMode,
    status: document.getElementById("session-statusbar").getBoundingClientRect().height,
    tabs: document.getElementById("session-tabs").getBoundingClientRect().height,
    fixedBelow: [...document.querySelectorAll("body *")].filter(el => getComputedStyle(el).position === "fixed" && el.getBoundingClientRect().height > 0 && el.getBoundingClientRect().top > innerHeight - 80).length,
  })), { view: "minimal", status: 0, tabs: 0, fixedBelow: 0 });

  // --- A remote desktop: three buttons over the picture.
  await page.evaluate(server => window.MatgateOpenServerTab(server), id("Test-RDP"));
  const screenPage = /\/display\/.+\/screen/;
  check("the remote desktop opens", await until(async () => frame(screenPage) && await frame(screenPage).evaluate(() => !!(window.MatgateScreen && window.__screen && window.__screen.width !== 0 && document.querySelector("canvas").width > 0))), true);
  await sleep(1500);
  check("folded: unfold, the open sessions, keyboard, paste", await bar(), ["fold", "tabs", "keyboard", "paste"]);
  check("over the picture, which has the whole screen", await picture(), { top: 0, height: 844 });
  check("half transparent", await page.evaluate(() => { const m = getComputedStyle(document.querySelector("body > header"), "::before").backgroundColor.match(/[\d.]+/g).map(Number); return m.length === 4 && m[3] > 0.2 && m[3] < 0.8; }), true);

  await fold();
  await sleep(300);
  const open = await bar();
  check("unfolded: back, the same four, then the actions as in the app, disconnect last", [open.slice(0, 5), ["osk", "clipboard", "pointer", "whole", "cad", "resolution", "disconnect"].filter(name => open.includes(name)), open.slice(5, 7), open[open.length - 1]],
    [["back", "tabs", "keyboard", "paste", "fold"], ["osk", "clipboard", "pointer", "whole", "cad", "resolution", "disconnect"], ["osk", "clipboard"], "disconnect"]);
  check("not in the bar: the menu and what has its place elsewhere", ["menu", "logo", "sound", "rightClick", "popOut", "upload", "fullscreen", "barPlace"].filter(name => open.includes(name)), []);
  // Nothing of the first line under another: the name, the number of the open tabs, the keyboard, paste, the arrow.
  const overlaps = () => page.evaluate(() => {
    const parts = [...document.querySelectorAll("body > header button, body > header > .session-statusbar")].filter(e => e.offsetWidth && !e.closest(".session-statusbar button, .toolbar-menu-panel, .status-metrics-panel") && !(e.tagName === "BUTTON" && e.closest(".session-statusbar")));
    const name = e => e.dataset.action || e.id || e.className.split(" ").pop();
    const found = [];
    parts.forEach((a, i) => parts.slice(i + 1).forEach(b => {
      const r = a.getBoundingClientRect(), q = b.getBoundingClientRect();
      if (r.right > q.left + 1 && q.right > r.left + 1 && r.bottom > q.top + 1 && q.bottom > r.top + 1) { found.push(name(a) + " / " + name(b)); }
    }));
    return found;
  });
  check("no part of the unfolded bar lies over another", await overlaps(), []);
  check("the end is red, in light and dark", await page.evaluate(() => /217, 45, 74/.test(getComputedStyle(document.querySelector("#connection-tab-actions > [data-action='disconnect']")).backgroundImage)), true);
  check("every action is in reach, nothing in a second menu", await page.evaluate(() => { const head = document.querySelector("body > header").getBoundingClientRect(); return { more: document.querySelectorAll(".tab-action-more-trigger").length, outside: [...document.querySelectorAll("#connection-tab-actions > *")].filter(el => { const r = el.getBoundingClientRect(); return r.left < head.left || r.right > head.right || r.bottom > head.bottom; }).length }; }), { more: 0, outside: 0 });
  check("with the session's name", await page.evaluate(() => document.getElementById("status-title").textContent), "Test-RDP");
  await page.touchscreen.tap(200, 700);
  await sleep(300);
  check("a touch on the picture folds it", await bar(), ["fold", "tabs", "keyboard", "paste"]);
  // The open sessions from the folded bar, with one alone as well.
  await page.locator(".mobile-tab-menu-trigger").tap();
  await sleep(500);
  check("one touch: the open sessions with their pictures", await page.evaluate(() => ({ cards: document.querySelectorAll(".mobile-tab-menu-panel .mobile-tab-card").length, sign: /gradient/.test(getComputedStyle(document.querySelector(".mobile-tab-card .mobile-tab-item-icon")).backgroundImage), number: document.querySelector("[data-mobile-tab-count]").textContent })), { cards: 1, sign: true, number: "1" });
  await page.keyboard.press("Escape");
  await sleep(300);

  // --- Paste: one tap, what is on the clipboard goes to the machine.
  await page.evaluate(() => navigator.clipboard.writeText("one tap"));
  await frame(screenPage).evaluate(() => { window.pasted = []; const api = window.MatgateScreen, own = api.pasteText; api.pasteText = text => { window.pasted.push(text); return own(text); }; });
  await action("paste");
  await sleep(600);
  check("paste sends the clipboard's text", await frame(screenPage).evaluate(() => window.pasted), ["one tap"]);

  // --- Zoomed in with two fingers: the whole picture again with one tap.
  const cdp = await ctx.newCDPSession(page);
  const touch = (type, points) => cdp.send("Input.dispatchTouchEvent", { type, touchPoints: points.map(([x, y], i) => ({ x, y, id: i })) });
  const whole = () => page.evaluate(() => !document.querySelector("#connection-tab-actions > [data-action='whole']").disabled);
  const zoomed = () => frame(screenPage).evaluate(() => window.MatgateScreen.state().zoomed);
  check("the picture is whole: its button is dimmed", [await zoomed(), await whole()], [false, false]);
  await touch("touchStart", [[150, 420], [240, 420]]);
  for (let i = 1; i <= 10; i++) { await touch("touchMove", [[150 - i * 9, 420], [240 + i * 9, 420]]); await sleep(30); }
  await touch("touchEnd", []);
  await sleep(500);
  check("zoomed in, it is there", [await zoomed(), await whole()], [true, true]);
  await fold();
  await action("whole");
  await sleep(400);
  check("one tap and the picture is whole", [await zoomed(), await whole()], [false, false]);

  // --- The display dialog has the sound and the bar's place. Beside the picture: a line of its own, kept for the next time.
  const display = async () => {
    if (await page.evaluate(() => document.documentElement.dataset.bar !== "open")) { await fold(); await sleep(300); }
    await action("resolution");
    await sleep(400);
  };
  const sound = () => frame(screenPage).evaluate(() => window.MatgateScreen.state().sound);
  const heard = await sound();
  await display();
  // Line by line as the MatGate app's panel (HtmlViews.PhoneCards.cs): a name and its value, the choice in the device's own menu.
  const lines = () => page.evaluate(() => [...document.querySelectorAll("#resolution-dialog .card-rows > *")].map(row => row.dataset.card || "scale"));
  const choose = async (line, value) => { await page.locator("#resolution-dialog [data-card='" + line + "'] select").selectOption(value); await sleep(400); };
  const shown = line => page.evaluate(name => document.querySelector("#resolution-dialog [data-card='" + name + "'] .card-row-value").textContent, line);
  const screenState = () => frame(screenPage).evaluate(() => { const s = window.MatgateScreen.state(); return { perf: s.perf, size: s.perfSize, at: s.perfAt, quality: s.qualities.find(q => q.active).value }; });
  check("the display's card, line by line", (await lines()).filter(line => line !== "fullscreen"), ["resolution", "scale", "quality", "numbers", "bar", "sound", "keyboard", "whole"]);
  check("a line is one line, and the card is in sight", await page.evaluate(() => { const card = document.getElementById("resolution-dialog").getBoundingClientRect(); return [[...document.querySelectorAll("#resolution-dialog .card-row")].every(row => { const box = row.getBoundingClientRect(); return box.height >= 40 && box.height <= 48; }), card.top >= 44 && card.bottom <= innerHeight, card.width <= 356]; }), [true, true, true]);
  check("the bar it hangs from stays open", await page.evaluate(() => document.documentElement.dataset.bar), "open");
  await choose("numbers", "large");
  await choose("corner", "bottom-right");
  await choose("quality", "low");
  check("a choice applies at once, the card stays and shows it", [await screenState(), await lines().then(all => all.includes("corner")), await page.evaluate(() => document.querySelector("#resolution-dialog [data-perf]").dataset.perf)], [{ perf: true, size: "large", at: "bottom-right", quality: "low" }, true, "1"]);
  await choose("quality", "auto");
  await choose("numbers", "off");
  check("the numbers off again, and their corner with them", [(await screenState()).perf, (await lines()).includes("corner")], [false, false]);
  await page.locator("#resolution-dialog [data-card='sound']").tap();
  await sleep(400);
  check("the sound is switched in the display dialog", [await sound(), await page.evaluate(() => document.querySelector("#resolution-dialog [data-card='sound']").getAttribute("aria-checked"))], [!heard, String(!heard)]);
  const name = await shown("bar");
  await choose("bar", "beside");
  check("the bar's place: chosen, the card stays", [await page.evaluate(() => document.documentElement.dataset.barAt), (await shown("bar")) !== name, await page.evaluate(() => document.getElementById("resolution-dialog").classList.contains("hidden"))], ["beside", true, false]);
  await page.locator("#resolution-dialog [data-card='whole']").tap();
  await sleep(300);
  check("the whole picture closes it", await page.evaluate(() => document.getElementById("resolution-dialog").classList.contains("hidden")), true);
  if (await page.evaluate(() => document.documentElement.dataset.bar === "open")) { await fold(); }
  await sleep(500);
  check("beside the picture: the same four", await bar(), ["fold", "tabs", "keyboard", "paste"]);
  const beside = await picture();
  check("the picture starts below the line", beside, { top: 44, height: 800 });
  await fold();
  await sleep(500);
  check("unfolding does not touch the picture", await picture(), beside);
  check("it is remembered", await page.evaluate(() => localStorage.getItem("matgate.phone.bar")), "beside");
  check("unfolded beside it: the same card", (await bar()).slice(0, 5), ["fold", "back", "tabs", "keyboard", "paste"]);
  await display();
  await choose("bar", "over");
  await page.touchscreen.tap(20, 800);
  await sleep(300);
  check("a touch beside the card closes it", await page.evaluate(() => document.getElementById("resolution-dialog").classList.contains("hidden")), true);

  // --- The clipboard's card: the same as in the app.
  const clip = async () => {
    if (await page.evaluate(() => document.documentElement.dataset.bar !== "open")) { await fold(); await sleep(300); }
    await action("clipboard");
    await sleep(500);
  };
  const press = async name => { await page.locator("#clip-panel [data-clip-action='" + name + "']").tap(); await sleep(400); };
  const closed = () => page.evaluate(() => document.getElementById("clip-panel").classList.contains("hidden"));
  const field = page.locator("#clip-panel [data-clip-text]");
  await frame(screenPage).evaluate(() => { window.set = []; const api = window.MatgateScreen, own = api.setText; api.setText = (text, paste) => { window.set.push([text, paste]); return own(text, paste); }; });
  await clip();
  check("the clipboard's card: what it offers", await page.evaluate(() => [...document.querySelectorAll("#clip-panel [data-clip-action]")].filter(b => b.offsetWidth).map(b => b.dataset.clipAction)), ["text", "fetch", "keys", "file", "pick"]);
  check("the clipboard's text is in the field where the browser lets it be read", await field.inputValue(), "one tap");
  await field.fill("");
  check("nothing to send: dimmed", await page.evaluate(() => ["text", "keys", "file", "pick"].map(name => document.querySelector("#clip-panel [data-clip-action='" + name + "']").disabled)), [true, true, true, false]);
  await field.fill("only onto it");
  await page.locator("#clip-panel [data-card='paste-after']").tap();
  await press("text");
  check("onto the computer's clipboard without pasting; sent, the card is gone", [await frame(screenPage).evaluate(() => window.set), await closed()], [[["only onto it", false]], true]);
  await clip();
  check("it is remembered, and the text is in the list", await page.evaluate(() => [document.querySelector("#clip-panel [data-card='paste-after']").getAttribute("aria-checked"), document.querySelector("#clip-panel [data-clip-from='here'] .card-row-name").textContent]), ["false", "only onto it"]);
  await page.locator("#clip-panel [data-card='paste-after']").tap();
  await field.fill("");
  await page.locator("#clip-panel [data-clip-from='here']").first().tap();
  check("a touch on it: into the field again", await field.inputValue(), "only onto it");
  await press("text");
  check("and pasted there", (await frame(screenPage).evaluate(() => window.set)).pop(), ["only onto it", true]);
  await clip();
  await page.touchscreen.tap(20, 120);
  await sleep(300);
  check("a touch on the picture closes it", await closed(), true);

  // --- What was copied on the computer and is no text: a picture onto this device's clipboard, files one by one.
  const lies = () => page.evaluate(async () => (await navigator.clipboard.read())[0].types.join());
  await frame(screenPage).evaluate(async () => {
    const sheet = document.createElement("canvas");
    sheet.width = 64;
    sheet.height = 32;
    sheet.getContext("2d").fillRect(0, 0, 64, 32);
    const blob = await new Promise(done => sheet.toBlob(done));
    const at = Date.now() + 1000;
    window.MatgateScreen.remotePicture = () => ({ blob, at });
  });
  await clip();
  check("a picture copied there has its line", await page.locator("#clip-panel [data-clip-remote-picture] img").count(), 1);
  await press("fetch");
  check("onto the phone: the picture", [await lies(), await closed()], ["image/png", true]);
  await frame(screenPage).evaluate(() => { window.MatgateScreen.remoteFiles = () => [{ name: "Report.pdf", size: 2048, url: "/health" }, { name: "Photos", folder: true, url: "" }]; });
  await clip();
  check("files copied there: each its line, none by the button", await page.evaluate(() => [[...document.querySelectorAll("#clip-panel [data-clip-remote-file]")].map(row => [row.tagName, row.dataset.clipRemoteFile, row.download || ""]), document.querySelector("#clip-panel [data-clip-action='fetch']").disabled]),
    [[["A", "Report.pdf", "Report.pdf"], ["SPAN", "Photos", ""]], true]);
  await page.touchscreen.tap(20, 60);
  await sleep(300);
  await frame(screenPage).evaluate(() => { window.MatgateScreen.remotePicture = () => null; window.MatgateScreen.remoteFiles = () => []; });
  if (await page.evaluate(() => document.documentElement.dataset.bar === "open")) { await fold(); }
  await sleep(300);

  // --- Held across it is the same bar, not the desktop's layout.
  await page.setViewportSize({ width: 844, height: 390 });
  await sleep(700);
  check("held across: the same bar over the whole picture", [await bar(), await picture()], [["fold", "tabs", "keyboard", "paste"], { top: 0, height: 390 }]);
  await page.setViewportSize({ width: 390, height: 844 });
  await sleep(500);

  // --- Back leads to the start page, the session goes on.
  await fold();
  await sleep(300);
  await page.locator(".phone-bar-back").tap();
  await sleep(700);
  check("back: the start page, the session is still open", [await bar(), await page.evaluate(() => document.querySelectorAll("#session-tabs .session-tab[data-tab-id]:not([data-tab-kind='add'])").length)], [["logo", "place", "tabs", "menu"], 1]);

  // --- A terminal: always beside, its keys only when asked for.
  await page.evaluate(server => window.MatgateOpenServerTab(server), id("Test-SSH-eigen"));
  const terminalPage = /\/ssh\/.+\/terminal/;
  check("the terminal opens", await until(async () => frame(terminalPage) && await frame(terminalPage).evaluate(() => !!window.MatgateTerminal && window.MatgateTerminal.state().rows > 5)), true);
  await sleep(1500);
  check("a terminal's bar stands beside it", [await bar(), (await picture()).top], [["fold", "tabs", "keyboard", "paste"], 44]);
  const keys = () => frame(terminalPage).evaluate(() => document.getElementById("keys").getBoundingClientRect().height > 0);
  check("no keys at the bottom unasked", await keys(), false);
  await fold();
  await action("osk");
  await sleep(400);
  check("the keys come with their button", await keys(), true);
  await fold();
  await sleep(300);
  const letters = () => frame(terminalPage).evaluate(() => window.MatgateTerminal.fontSize());
  const size = await letters();
  await action("textLarger");
  await sleep(300);
  const larger = await letters();
  await action("textSmaller");
  await sleep(300);
  check("larger and smaller letters, the bar stays", [larger, await letters(), await page.evaluate(() => document.documentElement.dataset.bar)], [size + 1, size, "open"]);
  check("two sessions, beside the picture: nothing over another", await overlaps(), []);
  check("two sessions: the number of the open tabs is in the bar", [(await bar()).includes("tabs"), await page.evaluate(() => document.querySelector("[data-mobile-tab-count]").textContent)], [true, "2"]);
  await page.locator(".mobile-tab-menu-trigger").tap();
  await sleep(500);
  check("the open tabs from the unfolded bar", await page.evaluate(() => document.querySelectorAll(".mobile-tab-menu-panel .mobile-tab-card").length), 2);
  // The picture in front again, the bar over it: the number is there as well, and can be touched.
  await page.locator(".mobile-tab-menu-panel .mobile-tab-item-main").first().tap();
  await sleep(700);
  if (await page.evaluate(() => document.documentElement.dataset.bar !== "open")) { await fold(); await sleep(400); }
  check("two sessions, over the picture: nothing over another", [await page.evaluate(() => [document.documentElement.dataset.session, document.documentElement.dataset.barAt, document.documentElement.dataset.bar]), await overlaps()], [["screen", "over", "open"], []]);
  await page.locator(".mobile-tab-menu-trigger").tap();
  await sleep(500);
  check("the open tabs from there", await page.evaluate(() => document.querySelectorAll(".mobile-tab-menu-panel .mobile-tab-card").length), 2);
  await page.keyboard.press("Escape");

  // --- Disconnecting leads back to the start page and its bar.
  for (let i = 0; i < 2; i++) {
    await page.evaluate(() => document.querySelector("#connection-tab-actions [data-action='disconnect']").click());
    await sleep(700);
    if (await page.evaluate(() => !document.documentElement.dataset.session && document.querySelectorAll("#session-tabs .session-tab[data-tab-id]").length > 0)) {
      await page.locator(".mobile-tab-menu-trigger").tap();
      await sleep(400);
      await page.locator(".mobile-tab-item-main").first().tap();
      await sleep(700);
    }
  }
  check("back on the start page", await bar(), ["logo", "place", "tabs", "menu"]);

  // --- On a desktop nothing of it.
  const wide = await (await b.newContext({ viewport: { width: 1400, height: 900 }, storageState: await ctx.storageState() })).newPage();
  await wide.goto(BASE + "/", { waitUntil: "networkidle" });
  check("not on a desktop", await wide.evaluate(() => ({ phone: document.documentElement.dataset.phone || "", fold: document.getElementById("phone-bar-fold").getBoundingClientRect().height, column: document.querySelector(".shell-nav-links").offsetWidth > 150 })), { phone: "", fold: 0, column: true });

  await b.close();
  console.log(failures.length ? "\n" + failures.length + " FAILED: " + failures.join(", ") : "\nall passed");
  process.exit(failures.length ? 1 : 0);
})().catch(e => { console.error("ABORTED " + e.stack); process.exit(1); });
