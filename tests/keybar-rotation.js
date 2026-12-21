// The key bar after a turn of the phone. On an iPhone (most of all as an installed app) the key bar sits right on
// the keyboard: the shell measures what the keyboard covers (the visual viewport) and tells the page tab - a
// session of Matgate's own engine, a terminal - how far to end above it (MatgateKeyboardInset). Turned once or
// twice with the keyboard up, the bar sat partly behind the keyboard: iOS had shrunk the layout viewport by part
// of the keyboard, the rest (the suggestions row, about 40 px) was under the shell's 120 px threshold, and the
// page was told "no keyboard". And the last numbers of a turn often come without an event of their own.
//
// No browser here has an iPhone keyboard, so this one is played: the shell's window gets a visual viewport and an
// innerHeight of the test's making, the phone's sizes come from setViewportSize, and a page tab (About) stands in
// for the session, with a field that holds the keyboard and a MatgateKeyboardInset that writes down what it is
// told. Checked: after every turn the page ends exactly where the keyboard begins.
//
//   node keybar-rotation.js
//   MATGATE_URL=http://127.0.0.1:9310 MATGATE_USER=admin MATGATE_PASSWORD=... node keybar-rotation.js
const { chromium } = require("playwright-core");

const BASE = process.env.MATGATE_URL || "http://127.0.0.1:18091";
const USER = process.env.MATGATE_USER || "admin";
const PASSWORD = process.env.MATGATE_PASSWORD || "test-only-pw";
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, actual, expected) => {
  const ok = JSON.stringify(actual) === JSON.stringify(expected);
  console.log((ok ? "ok   " : "FAIL ") + name + (ok ? "" : "  got " + JSON.stringify(actual) + ", expected " + JSON.stringify(expected)));
  if (!ok) { failures.push(name); }
};

(async () => {
  // MATGATE_TEST_BROWSER: another headless shell than the one this playwright-core expects (never Edge or Chrome).
  const browser = await chromium.launch({ headless: true, executablePath: process.env.MATGATE_TEST_BROWSER || undefined });
  const context = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2 });
  const page = await context.newPage();
  page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });

  await page.goto(BASE + "/login", { waitUntil: "networkidle" });
  await page.fill("input[name=\"username\"]", USER);
  await page.fill("input[name=\"password\"]", PASSWORD);
  await Promise.all([page.waitForURL(u => !/login/.test(u.toString()), { timeout: 20000 }), page.click(".login-submit")]);
  await page.goto(BASE + "/", { waitUntil: "networkidle" });

  // The phone's visual viewport and innerHeight, set by the test.
  await page.evaluate(() => {
    const view = new EventTarget();
    Object.assign(view, { height: window.innerHeight, width: window.innerWidth, offsetTop: 0, offsetLeft: 0, scale: 1 });
    window.__view = view;
    window.__innerHeight = window.innerHeight;
    Object.defineProperty(window, "visualViewport", { configurable: true, get: () => view });
    Object.defineProperty(window, "innerHeight", { configurable: true, get: () => window.__innerHeight });
  });

  // A page tab in front, with a field that holds the keyboard and an ear for what the shell tells it.
  await page.evaluate(() => window.MatgateOpenAboutTab());
  const frameHandle = await page.waitForSelector("iframe[src*='/about']", { state: "attached", timeout: 15000 });
  const frame = await frameHandle.contentFrame();
  await frame.waitForLoadState("load");
  await frame.evaluate(() => {
    window.__told = [];
    window.MatgateKeyboardInset = value => window.__told.push(value);
    const field = document.createElement("input");
    field.id = "holder";
    document.body.appendChild(field);
    field.focus();
  });

  // A state of the phone: its size, what is left of the layout viewport, the keyboard's top edge. `late`: the numbers
  // change after the resize event, without one of their own (as a turn on iOS does).
  const phone = async ({ width, height, innerHeight, visibleHeight, late }) => {
    await page.setViewportSize({ width, height });
    const set = () => page.evaluate(([w, ih, vh]) => {
      window.__innerHeight = ih;
      Object.assign(window.__view, { width: w, height: vh, offsetTop: 0 });
    }, [width, innerHeight, visibleHeight]);
    if (!late) { await set(); }
    await page.evaluate(() => { window.dispatchEvent(new Event("resize")); window.dispatchEvent(new Event("orientationchange")); });
    if (late) { await sleep(60); await set(); }
    await sleep(late ? 2800 : 400);
  };
  // What the page was told last, and what it should have been: from its bottom edge to the keyboard's top.
  const told = () => frame.evaluate(() => window.__told.length ? window.__told[window.__told.length - 1] : null);
  const wanted = () => page.evaluate(() => {
    const frame = document.querySelector("iframe[src*='/about']");
    return Math.max(0, Math.round(frame.getBoundingClientRect().bottom - (window.__view.offsetTop + window.__view.height)));
  });

  // Portrait, keyboard up: 336 of 844 covered.
  await phone({ width: 390, height: 844, innerHeight: 844, visibleHeight: 508 });
  let want = await wanted();
  check("portrait: the page ends on the keyboard", await told(), want);
  check("portrait: the keyboard covers something", want > 0, true);

  // Turned to landscape: the keyboard's last height arrives late, without an event.
  await phone({ width: 844, height: 390, innerHeight: 390, visibleHeight: 192, late: true });
  want = await wanted();
  check("landscape (settled late): the page ends on the keyboard", await told(), want);

  // Turned back: iOS has shrunk the layout viewport by part of the keyboard (552 instead of 844), the rest stays covered.
  // Since 0.88.0 the phone's bar at the bottom (60 px) stands under a page tab, so the rest reaches higher than that.
  await phone({ width: 390, height: 552, innerHeight: 552, visibleHeight: 440 });
  want = await wanted();
  check("back to portrait, layout viewport shrunk: the rest of the keyboard counts", await told(), want);
  check("back to portrait: the rest is covered (not 0)", want > 0, true);

  // Turned twice more, the same in landscape: 62 px of keyboard left below a shrunk layout viewport.
  await phone({ width: 844, height: 222, innerHeight: 222, visibleHeight: 110, late: true });
  want = await wanted();
  check("landscape again, layout viewport shrunk: the page ends on the keyboard", await told(), want);
  check("landscape again: the rest is covered (not 0)", want > 0, true);

  // Keyboard down: the field lets go, the viewport is whole again - nothing covered.
  await frame.evaluate(() => document.getElementById("holder").blur());
  await phone({ width: 390, height: 844, innerHeight: 844, visibleHeight: 844 });
  check("keyboard down: the page goes to the bottom again", await told(), 0);

  // A zoomed page is no keyboard.
  await frame.evaluate(() => document.getElementById("holder").focus());
  await page.evaluate(() => { window.__view.scale = 2; });
  await phone({ width: 390, height: 844, innerHeight: 844, visibleHeight: 422 });
  check("zoomed in, no keyboard: nothing covered", await told(), 0);

  await browser.close();
  if (failures.length) {
    console.log("\n" + failures.length + " failed");
    process.exit(1);
  }
  console.log("\nall ok");
})().catch(e => { console.error(e); process.exit(1); });
