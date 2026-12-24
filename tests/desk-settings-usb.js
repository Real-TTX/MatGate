// Step 14, the browser viewer's side (docs/thixdesk-plan.md, "Kern Browser-Seite – so umgesetzt"):
//   - the settings of a saved computer (DeskConnectionSettings) count instead of what this browser kept: handed over as a JSON block in the page
//     (<script type="application/json" id="desk-settings">), as window.__screen = { settings } before the page's script, or with window.__screen.applySettings(...)
//     before or after the socket opened; monitor and resolution as the person's choice (fitUser), quality, sound; full screen where the browser lets it (else a button);
//   - "Für diesen Computer merken" only where the page around sets window.__screen.onRememberSettings, which gets the monitor/resolution/quality/sound in use;
//   - USB: screen.usb.state from the host - attached devices in a chip of the bar, denied/blocked/detached for a moment; the browser never offers a device.
//
// Needs no Matgate and no agent: the page is taken from Matgate/Agent/AgentScreenPage.cs, served by Playwright under a made-up loopback address, its socket played by the test.
//   node tests/desk-settings-usb.js
const { chromium } = require("playwright-core");
const { choose, more, offersMore } = require("./screen-cards");
const fs = require("fs");
const os = require("os");
const path = require("path");
const { execFileSync } = require("child_process");
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};

const ROOT = path.join(__dirname, "..", "Matgate");
const source = fs.readFileSync(path.join(ROOT, "Agent", "AgentScreenPage.cs"), "utf8").replace(/\r\n/g, "\n");
const START = 'Html = """\n';
const html = source.slice(source.indexOf(START) + START.length, source.indexOf('\n        """;'))
  .split("\n").map(line => line.startsWith("        ") ? line.slice(8) : line).join("\n");
const endpoint = fs.readFileSync(path.join(ROOT, "Web", "EndpointMapping.AgentScreen.cs"), "utf8");
const word = key => {
  const found = endpoint.match(new RegExp(key + ' = de \\? "([^"]+)" : "([^"]+)"'));
  return found ? { de: found[1], en: found[2] } : null;
};

// The page's script as JavaScript of its own: node --check finds what a browser would only find when it runs.
{
  const script = html.slice(html.indexOf("<script>") + 8, html.lastIndexOf("</script>"));
  const file = path.join(os.tmpdir(), "agent-screen-page-" + process.pid + ".js");
  fs.writeFileSync(file, script);
  let ok = true;
  try { execFileSync(process.execPath, ["--check", file], { stdio: "pipe" }); }
  catch (e) { ok = false; console.log(String(e.stderr)); }
  fs.unlinkSync(file);
  check("node --check of the page's script", ok, true);
}

// Matgate says every new word in both languages (MatDesk brings its own; the page has the same as fallbacks).
const KEYS = ["rememberSettings", "rememberDone", "rememberFailed", "fullscreenHint", "fullscreenStart", "usbBrowserHint", "usbAttachedList", "usbUnnamed", "usbAsked",
  "usbInstalling", "usbAttached", "usbDenied", "usbDeniedTimeout", "usbBlocked", "usbBlockedClass", "usbBlockedIso", "usbBlockedOff", "usbBlockedLimit", "usbBlockedBusy",
  "usbBlockedDriver", "usbBlockedViewOnly", "usbBlockedAnonymous", "usbBlockedPlatform", "usbBlockedBadOffer", "usbDetached", "usbDetachedCustomer", "usbDetachedUnplugged",
  "usbDetachedError", "usbDetachedTimeout"];
check("Matgate's words: all there, German and English", KEYS.filter(key => !word(key) || word(key).de === word(key).en), []);
check("the page's fallbacks: one for every word", KEYS.filter(key => !html.includes("'" + key + "'")), []);
check("the browser hint", word("usbBrowserHint") && word("usbBrowserHint").de, "USB-Geräte lassen sich nur aus der Desktop-App weiterleiten.");

const encodeAttr = value => value.replace(/&/g, "&amp;").replace(/"/g, "&quot;").replace(/</g, "&lt;");
const SERVER = "aaaaaaaa-0000-4000-8000-000000000003";
// head: what a server renders into <head> (the settings block); text: the page's words ({} = the page's fallbacks, as in MatDesk without them).
const pageHtml = (lang, text, head) => html
  .replace("__TOUCHGUARD__", "").replace("__LANG__", lang).replace(/__TITLE__/g, "Testrechner")
  .replace("__SERVER__", SERVER).replace("__KIND__", "agent").replace("__BASE__", "/api/agent/" + SERVER)
  .replace("__QUALITY__", "").replace("__RIGHTCLICK__", "long").replace("__HOLDMS__", "550").replace("__HOLDRING__", "on")
  .replace("__CSRF__", "x").replace("__KEYS__", "[]").replace("__TEXT__", encodeAttr(JSON.stringify(text || {})))
  .replace("<head>", "<head>" + (head || ""));

const frame = (op, data) => {
  const header = Buffer.from(JSON.stringify({ kind: "evt", op, data }));
  const length = Buffer.alloc(4);
  length.writeInt32BE(header.length);
  return Buffer.concat([length, header]);
};
const readFrame = buffer => {
  const length = buffer.readInt32BE(0);
  return JSON.parse(buffer.subarray(4, 4 + length).toString("utf8"));
};

const TWO = [
  { index: 0, name: "DISPLAY1", width: 1600, height: 900, primary: true, left: 0, top: 0 },
  { index: 1, name: "DISPLAY2", width: 1920, height: 1080, primary: false, left: 1600, top: 0 },
];

(async () => {
  let b;
  try { b = await chromium.launch({ headless: true }); }
  catch (e) { console.log("no browser: " + e.message); process.exit(2); }

  // `holdReady`: the socket says screen.ready only when the test calls state.ready().
  const open = async ({ lang = "de", text = {}, head = "", stored = {}, init = null, holdReady = false } = {}) => {
    const context = await b.newContext({ viewport: { width: 1200, height: 800 } });
    await context.addInitScript(values => { for (const [key, value] of Object.entries(values)) { localStorage.setItem(key, value); } }, stored);
    if (init) {
      await context.addInitScript(init);
    }
    const page = await context.newPage();
    page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
    const state = { got: [], sockets: [], urls: [] };
    await page.route("http://127.0.0.1:18198/**", route => {
      const url = route.request().url();
      if (/\/open-sessions/.test(url)) { return route.fulfill({ json: { sessions: [] } }); }
      if (/\/screen(\?|$)/.test(url)) { return route.fulfill({ contentType: "text/html; charset=utf-8", body: pageHtml(lang, text, head) }); }
      return route.fulfill({ status: 404, body: "" });
    });
    const sayReady = ws => ws.send(frame("screen.ready", { session: "s", width: 1600, height: 900, monitor: 0, monitors: TWO, audio: true }));
    await page.routeWebSocket(/screen-socket/, ws => {
      state.sockets.push(ws);
      state.urls.push(ws.url());
      ws.onMessage(message => { state.got.push(readFrame(Buffer.isBuffer(message) ? message : Buffer.from(message))); });
      if (!holdReady) { sayReady(ws); }
    });
    await page.goto("http://127.0.0.1:18198/agent/" + SERVER + "/screen", { waitUntil: "load" });
    for (let i = 0; i < 40 && !state.sockets.length; i++) { await sleep(100); }
    await sleep(300);
    await page.evaluate(() => document.getElementById("notice").classList.add("hidden"));
    state.page = page;
    state.context = context;
    state.ready = async () => { sayReady(state.sockets[state.sockets.length - 1]); await sleep(200); };
    state.send = async (op, data) => { state.sockets[state.sockets.length - 1].send(frame(op, { session: "s", ...data })); await sleep(150); };
    state.query = () => new URL(state.urls[state.urls.length - 1]).searchParams;
    state.sent = op => state.got.filter(f => f.op === op);
    state.config = () => Object.assign({}, ...state.sent("screen.config").map(f => f.data));
    return state;
  };

  // ---- without settings: nothing changes (Matgate's own page) ----------------------------------------------------------------
  {
    const s = await open();
    check("plain: no remember button", await offersMore(s.page, "remember"), false);
    check("plain: no USB chip", await s.page.locator("#usb").isVisible(), false);
    check("plain: no full screen hint", await s.page.locator("#fs-hint").isVisible(), false);
    check("plain: native, no monitor, quality auto", [s.query().get("resolution"), s.query().has("monitor"), s.query().get("quality")], ["native", false, "auto"]);
    await s.context.close();
  }

  // ---- settings rendered into the page: they go with the socket, over what this browser kept ---------------------------------
  {
    const settings = { mode: "control", monitor: 1, resolution: "1920x1080", quality: "balanced", sound: false, fullScreen: true, clipboard: true, usb: [{ vid: 0x1234, pid: 0x5678, name: "Dongle", auto: true }] };
    const s = await open({
      head: '<script type="application/json" id="desk-settings">' + JSON.stringify(settings) + "</script>",
      stored: { ["matgate.screen.resolution.v2." + SERVER]: "auto", ["matgate.screen.monitor.v2." + SERVER]: "0", ["matgate.screen.quality." + SERVER]: "low" },
    });
    const q = s.query();
    check("block: monitor, resolution, quality in screen.open", [q.get("monitor"), q.get("resolution"), q.get("quality")], ["1", "1920x1080", "medium"]);
    check("block: the primary is not asked for instead", s.sent("screen.config").some(f => f.data.monitor === 0), false);
    check("block: the resolution picker shows it", await s.page.evaluate(() => document.getElementById("resolution").value), "1920x1080");
    check("block: the quality picker shows it", await s.page.evaluate(() => document.getElementById("quality").value), "medium");
    check("block: nothing written to this browser", await s.page.evaluate(server => [localStorage.getItem("matgate.screen.resolution.v2." + server), localStorage.getItem("matgate.screen.monitor.v2." + server), localStorage.getItem("matgate.screen.quality." + server)], SERVER), ["auto", "0", "low"]);
    check("block: the rest is kept (mode, usb)", await s.page.evaluate(() => [window.__screen.settings.mode, window.__screen.settings.usb.length]), ["control", 1]);
    // A headless page is not allowed into full screen without a click: the button instead.
    check("block: full screen without a click: the hint", await s.page.locator("#fs-hint").isVisible(), true);
    check("block: the hint's words", (await s.page.locator("#fs-hint-go").textContent()).trim(), "Vollbild");
    await s.page.click("#fs-hint-close");
    check("block: the hint goes away", await s.page.locator("#fs-hint").isVisible(), false);
    // Sound off by the settings: no screen.audio on after a click.
    await s.page.locator("#screen").click();
    await sleep(200);
    check("block: sound off is kept", s.sent("screen.audio").some(f => f.data.on), false);
    await s.context.close();
  }

  // ---- window.__screen = { settings, onRememberSettings } before the page's script (as handshake.js could) ---------------------------
  {
    const s = await open({
      lang: "en",
      init: () => {
        window.__remembered = [];
        window.__screen = { settings: { monitor: 1, resolution: "auto", quality: "low" }, onRememberSettings: settings => { window.__remembered.push(settings); } };
      },
    });
    check("early: monitor/resolution/quality in screen.open", [s.query().get("monitor"), s.query().get("resolution"), s.query().get("quality")], ["1", "auto", "low"]);
    check("early: the remember button shows", await offersMore(s.page, "remember"), true);
    check("early: its title (English fallback)", await s.page.locator("#remember").getAttribute("title"), "Remember for this computer");
    await more(s.page, "remember");
    await sleep(200);
    check("early: the callback gets the values in use", await s.page.evaluate(() => window.__remembered), [{ monitor: 1, resolution: "auto", quality: "low", sound: true }]);
    check("early: said in the status line", (await s.page.locator("#status").textContent()).trim(), "Settings remembered for this computer.");
    // The person changes things in the session; remembered again: what is in use now.
    await choose(s.page, "monitor", "0");
    await choose(s.page, "quality", "medium");
    await choose(s.page, "resolution", "native");
    await s.page.click("#sound");
    await sleep(150);
    // (Whether the click switched sound on or off depends on whether an earlier click unlocked it: what the page plays now is what it wants.)
    const playing = await s.page.evaluate(() => window.MatgateScreen.state().sound);
    await more(s.page, "remember");
    await sleep(200);
    check("early: remembered after changes", await s.page.evaluate(() => window.__remembered[1]), { monitor: 0, resolution: "native", quality: "balanced", sound: playing });
    // A callback that says no.
    await s.page.evaluate(() => { window.__screen.onRememberSettings = () => Promise.reject(new Error("no")); });
    await more(s.page, "remember");
    await sleep(200);
    check("early: a failed remember is said", (await s.page.locator("#status").textContent()).trim(), "The settings could not be remembered.");
    await s.page.evaluate(() => { window.__screen.onRememberSettings = null; });
    check("early: callback taken away: the button goes", await offersMore(s.page, "remember"), false);
    await s.context.close();
  }

  // ---- applySettings after the socket opened, before screen.ready: said with screen.config once the machine is ready --------------------
  {
    const s = await open({ holdReady: true });
    check("late: the socket was opened with what the browser had", [s.query().get("resolution"), s.query().has("monitor")], ["native", false]);
    check("late: applySettings takes it", await s.page.evaluate(() => window.__screen.applySettings({ monitor: 1, resolution: "1600x900", quality: "high", sound: true, mode: "view" })), true);
    check("late: nothing goes out before screen.ready", s.sent("screen.config").filter(f => f.data.monitor !== undefined || f.data.resolution !== undefined || f.data.quality !== undefined).length, 0);
    await s.ready();
    const config = s.config();
    check("late: after ready: monitor, quality, resolution as the person's", [config.monitor, config.quality, config.resolution, config.fitUser], [1, "auto", "1600x900", true]);
    check("late: the primary is not asked for", s.sent("screen.config").some(f => f.data.monitor === 0), false);
    // The machine follows (screen.monitor), as a real one does.
    await s.send("screen.monitor", { monitor: 1, width: 1600, height: 900, monitorWidth: 1920, monitorHeight: 1080, monitors: TWO });
    // Again while the session runs: at once.
    s.got.length = 0;
    await s.page.evaluate(() => window.__screen.applySettings({ monitor: 0, resolution: "auto", quality: "low" }));
    await sleep(150);
    const now = s.config();
    check("running: at once", [now.monitor, now.quality, now.resolution, now.fitUser], [0, "low", "auto", true]);
    check("running: rejected garbage", await s.page.evaluate(() => [window.__screen.applySettings(null), window.__screen.applySettings([1])]), [false, false]);
    // A bad resolution or quality is left out, the rest counts.
    s.got.length = 0;
    await s.page.evaluate(() => window.__screen.applySettings({ resolution: "huge", quality: "ultra", monitor: 1 }));
    await sleep(150);
    check("running: only the good field goes out", s.sent("screen.config").map(f => f.data), [{ monitor: 1 }]);
    // A new socket (the line dropped): the settings go with its address.
    const sockets = s.sockets.length;
    s.sockets[s.sockets.length - 1].close();
    for (let i = 0; i < 40 && s.sockets.length === sockets; i++) { await sleep(100); }
    await sleep(300);
    check("new socket: settings in its address", [s.query().get("monitor"), s.query().get("resolution"), s.query().get("quality")], ["1", "auto", "low"]);
    await s.context.close();
  }

  // ---- USB: what the host says ---------------------------------------------------------------------------------------------------------
  {
    const s = await open();
    await s.send("screen.desk.features", { clipboard: true, files: true, audio: true, maxFileBytes: 1, maxFiles: 1, usb: true, usbReason: "installable" });
    check("usb: features are only noted", await s.page.evaluate(() => window.__screen.usb.feature), { usb: true, reason: "installable" });
    check("usb: no chip without a device", await s.page.locator("#usb").isVisible(), false);
    await s.send("screen.usb.state", { id: "dev-00000001", state: "asked", name: "Lizenz-Dongle" });
    check("usb asked: said", await s.page.locator("#usb-toast").textContent(), "Die Person am PC wird gefragt, ob „Lizenz-Dongle“ angeschlossen werden darf ...");
    check("usb asked: no chip yet", await s.page.locator("#usb").isVisible(), false);
    await s.send("screen.usb.state", { id: "dev-00000001", state: "attached" });
    check("usb attached: chip with the name (kept from asked)", (await s.page.locator("#usb").textContent()).trim(), "USB: Lizenz-Dongle");
    check("usb attached: toast", await s.page.locator("#usb-toast").textContent(), "„Lizenz-Dongle“ ist am PC angeschlossen.");
    check("usb attached: the chip says the browser cannot pass devices on", (await s.page.locator("#usb").getAttribute("title")).includes("nur aus der Desktop-App"), true);
    await s.send("screen.usb.state", { id: "dev-00000002", state: "attached", name: "Stick" });
    check("usb: two devices in the chip", (await s.page.locator("#usb").textContent()).trim(), "USB: Lizenz-Dongle, Stick");
    await s.send("screen.usb.state", { id: "dev-00000003", state: "blocked", reason: "class", name: "Tastatur" });
    check("usb blocked: toast with the reason", await s.page.locator("#usb-toast").textContent(), "„Tastatur“ lässt sich nicht an den PC weiterleiten. Tastaturen, Mäuse und USB-Hubs werden nicht weitergeleitet.");
    check("usb blocked: marked as bad", await s.page.evaluate(() => document.getElementById("usb-toast").classList.contains("bad")), true);
    await s.send("screen.usb.state", { id: "dev-00000004", state: "denied", name: "Drucker" });
    check("usb denied: toast", await s.page.locator("#usb-toast").textContent(), "Die Person am PC hat „Drucker“ abgelehnt.");
    await s.send("screen.usb.state", { id: "dev-00000002", state: "detached", reason: "customer" });
    check("usb detached by the customer: toast", await s.page.locator("#usb-toast").textContent(), "Die Person am PC hat „Stick“ getrennt.");
    check("usb detached: gone from the chip", (await s.page.locator("#usb").textContent()).trim(), "USB: Lizenz-Dongle");
    // Data and acks are the desktop app's: ignored, nothing sent back.
    s.got.length = 0;
    await s.send("screen.usb.data", { id: "dev-00000001", seq: 1 });
    await s.send("screen.usb.ack", { id: "dev-00000001", bytes: 10 });
    check("usb data/ack: nothing goes back", s.got.filter(f => f.op.startsWith("screen.usb")).length, 0);
    // A click on the chip: why the browser cannot do it itself.
    await s.page.click("#usb");
    check("usb chip click: the browser hint", await s.page.locator("#usb-toast").textContent(), "USB-Geräte lassen sich nur aus der Desktop-App weiterleiten.");
    // The session's socket goes: every device with it.
    const sockets = s.sockets.length;
    s.sockets[s.sockets.length - 1].close();
    for (let i = 0; i < 40 && s.sockets.length === sockets; i++) { await sleep(100); }
    await sleep(300);
    check("usb: socket gone, chip gone", await s.page.locator("#usb").isVisible(), false);
    // The toast goes after a while.
    await s.send("screen.usb.state", { id: "dev-00000005", state: "detached", reason: "unplugged", name: "Unbekannt" });
    check("usb: detached of an unknown device says nothing new", await s.page.evaluate(() => document.getElementById("usb-toast").textContent), "USB-Geräte lassen sich nur aus der Desktop-App weiterleiten.");
    await s.context.close();
  }
  {
    // English, with Matgate's words.
    const text = Object.fromEntries(KEYS.map(key => [key, word(key).en]));
    const s = await open({ lang: "en", text });
    await s.send("screen.usb.state", { id: "dev-00000009", state: "blocked", reason: "iso", name: "Webcam" });
    check("usb English: blocked", await s.page.locator("#usb-toast").textContent(), "“Webcam” cannot be passed on to the PC. Webcams, microphones and USB audio do not work over the internet.");
    await s.send("screen.usb.state", { id: "dev-0000000a", state: "attached", name: "Key" });
    await s.send("screen.usb.detach", { id: "dev-0000000a", reason: "unplugged" });
    check("usb English: detach frame", await s.page.locator("#usb-toast").textContent(), "“Key” was unplugged.");
    await s.context.close();
  }

  await b.close();
  console.log(failures.length ? "FAILED: " + failures.join(", ") : "all ok");
  process.exit(failures.length ? 1 : 0);
})().catch(e => { console.log("ERROR: " + e.stack); process.exit(1); });
