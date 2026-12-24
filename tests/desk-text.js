// Step 17 C (docs/thixdesk-plan.md), the viewer's side in the browser: text to and from the person at a phone, in a
// session that is "view". The button shows only when the host says it takes texts (screen.desk.features { text: true });
// what is typed into the panel is no key of the machine; a text that arrives is shown and copied with a click.
//
// Needs no Matgate and no agent, like desk-input-paused.js: the page is taken from Matgate/Agent/AgentScreenPage.cs, served
// by Playwright under a made-up loopback address, and its socket is played by the test. So it runs anywhere:
//   node tests/desk-text.js            (SHOTS=<folder> writes pictures of the panel)
const { chromium } = require("playwright-core");
const { more } = require("./screen-cards");
const fs = require("fs");
const path = require("path");
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got).slice(0, 200) + (ok ? "" : " want=" + JSON.stringify(want).slice(0, 200)));
  if (!ok) failures.push(name);
};

const source = fs.readFileSync(path.join(__dirname, "..", "Matgate", "Agent", "AgentScreenPage.cs"), "utf8").replace(/\r\n/g, "\n");
const START = 'Html = """\n';
const html = source.slice(source.indexOf(START) + START.length, source.indexOf('\n        """;'))
  .split("\n").map(line => line.startsWith("        ") ? line.slice(8) : line).join("\n");
const SERVER = "aaaaaaaa-0000-4000-8000-000000000001";
const pageHtml = lang => html
  .replace("__TOUCHGUARD__", "").replace("__LANG__", lang).replace("__TITLE__", "Annas iPhone")
  .replace("__SERVER__", SERVER).replace("__KIND__", "agent").replace("__BASE__", "/api/agent/" + SERVER)
  .replace("__QUALITY__", "").replace("__RIGHTCLICK__", "long").replace("__HOLDMS__", "550").replace("__HOLDRING__", "on")
  .replace("__CSRF__", "x").replace("__KEYS__", "[]").replace("__TEXT__", "{}");

const frame = (op, data) => {
  const header = Buffer.from(JSON.stringify({ kind: "evt", op, data }));
  const length = Buffer.alloc(4);
  length.writeInt32BE(header.length);
  return Buffer.concat([length, header]);
};
const readFrame = buffer => JSON.parse(buffer.subarray(4, 4 + buffer.readInt32BE(0)).toString("utf8"));

(async () => {
  let b;
  try { b = await chromium.launch({ headless: true }); }
  catch (e) { console.log("no browser: " + e.message); process.exit(2); }

  const open = async (features, options = {}) => {
    const context = await b.newContext({ viewport: options.viewport || { width: 1200, height: 800 }, permissions: ["clipboard-read", "clipboard-write"] });
    context.setDefaultTimeout(3000);
    const page = await context.newPage();
    page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
    const s = { got: [], sockets: [], page, context };
    await page.route("http://127.0.0.1:18199/**", route => /\/screen(\?|$)/.test(route.request().url())
      ? route.fulfill({ contentType: "text/html; charset=utf-8", body: pageHtml(options.lang || "de") })
      : route.fulfill({ status: 404, body: "" }));
    await page.routeWebSocket(/screen-socket/, ws => {
      s.sockets.push(ws);
      ws.onMessage(message => { s.got.push(readFrame(Buffer.isBuffer(message) ? message : Buffer.from(message))); });
      ws.send(frame("desk.mode", { mode: "view", reason: "start" }));
      ws.send(frame("screen.ready", { width: 1179, height: 2556, monitor: 0, monitors: [{ index: 0, width: 1179, height: 2556 }], audio: false }));
      ws.send(frame("screen.desk.features", { clipboard: false, files: false, audio: false, maxFileBytes: 0, maxFiles: 0, ...features }));
    });
    await page.goto("http://127.0.0.1:18199/agent/" + SERVER + "/screen?mode=view", { waitUntil: "load" });
    for (let i = 0; i < 40 && !s.sockets.length; i++) { await sleep(50); }
    await sleep(200);
    s.say = async (op, data) => { s.sockets[s.sockets.length - 1].send(frame(op, data)); await sleep(120); };
    s.sent = op => s.got.filter(f => f.op === op);
    s.texts = () => page.evaluate(() => window.__screen.texts);
    return s;
  };
  const shot = async (s, name) => { if (process.env.SHOTS) { await s.page.screenshot({ path: path.join(process.env.SHOTS, name + ".png") }); } };

  // Each part has a browser context of its own, so they run side by side.
  await Promise.all([
    (async () => {
      // A PC (no word about texts): no button, nothing changes.
      const s = await open({ clipboard: true });
      check("pc: no button", await s.page.locator("#desk-text").isVisible(), false);
      check("pc: no panel", await s.page.locator("#text-panel").isVisible(), false);
      await s.context.close();
    })(),
    (async () => {
      const s = await open({ text: true });
      const button = s.page.locator("#desk-text");
      check("phone: the button in words", [await button.isVisible(), await button.getAttribute("aria-label")], [true, "Text senden"]);
      await button.click();
      check("open: the field has the focus", await s.page.evaluate(() => document.activeElement.id), "text-input");
      check("open: nothing to send yet", await s.page.locator("#text-send").isDisabled(), true);
      s.got.length = 0;
      await s.page.keyboard.type("Lizenz: AB-12");
      check("typing: the field has it", await s.page.locator("#text-input").inputValue(), "Lizenz: AB-12");
      await s.page.keyboard.press("Control+Enter");
      await sleep(150);
      const text = s.sent("desk.text")[0];
      check("sent: the text", [text && text.data.text, /^[A-Za-z0-9-]{1,64}$/.test(text && text.data.id), !!(text && text.data.session)], ["Lizenz: AB-12", true, true]);
      check("typing: no key and no clipboard of the machine", s.got.filter(f => /^screen\.(input|clip)/.test(f.op)).length, 0);
      check("sent: on its way, the field is empty", [(await s.texts())[0].state, await s.page.locator("#text-input").inputValue()], ["sending", ""]);
      await s.say("desk.textState", { id: text.data.id, state: "received" });
      check("sent: arrived", [(await s.texts())[0].state, await s.page.locator(".text-item small").first().textContent()], ["received", "Angekommen"]);

      // A text of the person: shown as text (never as HTML), answered, copied with a click - and only once when it comes twice.
      const said = "Fehler <b>0x8007</b>\r\nZeile 2\u202E";
      await s.say("desk.text", { id: "p-1", text: said });
      await s.say("desk.text", { id: "p-1", text: said });
      check("arrived: once, cleaned", (await s.texts()).filter(t => !t.mine).map(t => t.text), ["Fehler <b>0x8007</b>\nZeile 2"]);
      check("arrived: no markup of it", await s.page.locator(".text-item b").count(), 0);
      check("arrived: answered each time", s.sent("desk.textState").map(f => [f.data.id, f.data.state]), [["p-1", "received"], ["p-1", "received"]]);
      await shot(s, "text-panel-de");
      await s.page.locator(".text-item:not(.mine) button").click();
      await sleep(100);
      check("copy: only the click copies, and all of it", (await s.page.evaluate(() => navigator.clipboard.readText())).replace(/\r\n/g, "\n"), "Fehler <b>0x8007</b>\nZeile 2");
      check("copy: said so", await s.page.locator(".text-item:not(.mine) button").textContent(), "Kopiert");

      // Too long: said, and not sent.
      s.got.length = 0;
      await s.page.locator("#text-input").fill("x".repeat(10003));
      check("too long: said", [await s.page.locator("#text-hint").textContent(), await s.page.locator("#text-send").isDisabled()], ["3 Zeichen zu viel", true]);
      await s.page.keyboard.press("Control+Enter");
      check("too long: not sent", s.sent("desk.text").length, 0);

      // Refused: the reason, and "send again" with the same id.
      await s.page.locator("#text-input").fill("Noch einmal");
      await s.page.locator("#text-send").click();
      await sleep(100);
      const first = s.sent("desk.text")[0].data.id;
      await s.say("desk.textState", { id: first, state: "refused", reason: "too_many" });
      check("refused: the reason", await s.page.locator(".text-item small.bad").textContent(), "Zu viele Texte auf einmal. Bitte einen Moment warten.");
      await s.page.locator(".text-item.mine button").click();
      await sleep(100);
      check("again: the same id", s.sent("desk.text").map(f => f.data.id), [first, first]);

      // Escape closes; the next text opens it by itself without taking the focus.
      await s.page.locator("#text-input").press("Escape");
      check("escape: closed", await s.page.locator("#text-panel").isVisible(), false);
      await s.page.evaluate(() => document.activeElement.blur());
      await s.say("desk.text", { id: "p-2", text: "Danke" });
      check("arrived: open again, the focus stays", [await s.page.locator("#text-panel").isVisible(), await s.page.evaluate(() => document.activeElement.id)], [true, ""]);

      // The session ends: what arrived stays to be copied, nothing more can be sent.
      await s.say("screen.ended", { reason: "closed" });
      await sleep(200);
      await s.page.locator("#text-input").fill("zu spät");
      check("ended: the texts stay, sending is off", [(await s.texts()).length, await s.page.locator("#text-send").isDisabled(), await button.isVisible()], [4, true, true]);
      check("ended: what waited did not arrive", (await s.texts()).find(t => t.id === first).state, "failed");
      await s.context.close();
    })(),
    (async () => {
      // English, on a phone's width: the panel fits, and a text nobody answers did not arrive.
      const s = await open({ text: true }, { lang: "en", viewport: { width: 390, height: 700 } });
      // A phone's bar has no room for it: it is behind "...".
      await more(s.page, "desk-text");
      await s.page.locator("#text-input").fill("https://example.com/" + "a".repeat(300));
      await s.page.locator("#text-send").click();
      const box = await s.page.locator("#text-panel").boundingBox();
      check("narrow: inside the page", [box.x >= 0, box.x + box.width <= 390, box.y >= 0, box.y + box.height <= 700], [true, true, true, true]);
      check("english", [(await s.page.locator("#text-title").textContent()), await s.page.locator(".text-item small").textContent()], ["Send and receive text", "Sending …"]);
      await shot(s, "text-panel-en-narrow");
      await sleep(10300);
      check("no answer: said after ten seconds", await s.page.locator(".text-item small").textContent(), "Did not arrive.");
      await s.context.close();
    })(),
  ]);

  await b.close();
  console.log(failures.length ? "FAILED: " + failures.join(", ") : "all good");
  process.exit(failures.length ? 1 : 0);
})();
