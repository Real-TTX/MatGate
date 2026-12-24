// Checks the neighbours of the phone's one bar: the sheet of the open tabs from it, a phone on which the normal view
// was chosen before (it has the one bar as well), and the desktop.
const { chromium } = require("playwright-core");
const BASE = "http://127.0.0.1:18091";
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};
// With a session in front the phone's bar is folded: unfolded first, where it is.
const unfold = async page => {
  const fold = page.locator("#phone-bar-fold");
  if (await fold.isVisible() && await page.evaluate(() => document.documentElement.dataset.bar !== "open")) { await fold.tap(); await sleep(300); }
};
const signIn = async (page) => {
  await page.goto(BASE + "/login", { waitUntil: "networkidle" });
  await page.fill("input[name=\"username\"]", "admin");
  await page.fill("input[name=\"password\"]", "test-only-pw");
  await Promise.all([page.waitForURL(u => !/\/login/.test(u.toString())).catch(() => {}), page.click(".login-submit")]);
  await sleep(1600);
};
const connecting = async (page) => {
  // Sessions from before may still be open - go to the home page first.
  const add = page.locator("[data-tab-kind=\"add\"]").first();
  if (await add.count()) { await add.evaluate(el => (el.querySelector(".session-tab-main") || el).click()); await sleep(1200); }
  await page.fill("[data-home-ask-input]", "Linux-Testhost"); await page.keyboard.press("Enter");
  await sleep(4000);
};

(async () => {
  let b = await chromium.launch({ headless: true });

  // ---------- a session: the open tabs from its bar
  const ctx1 = await b.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true });
  await ctx1.addInitScript(() => { try { localStorage.setItem("matgate.view.mode.v1", "minimal"); } catch (e) {} });
  const p1 = await ctx1.newPage();
  p1.on("pageerror", e => { console.log("JS ERROR compact: " + e.message); failures.push("JS error compact"); });
  await signIn(p1);
  // (Two sessions: the bar of a single one has no number of open tabs.)
  await connecting(p1); await connecting(p1);
  check("no second menu for the actions", await p1.locator(".tab-action-more-trigger").count(), 0);
  await unfold(p1);
  await p1.locator(".mobile-tab-menu-trigger").tap(); await sleep(600);
  const open2 = await p1.evaluate(() => Array.from(document.querySelectorAll("body > .tab-action-overflow-panel"))
    .filter(x => x.style.display === "flex").map(x => x.classList.contains("mobile-tab-menu-panel") ? "connections" : "actions"));
  check("only the connection sheet is open", open2, ["connections"]);
  await p1.keyboard.press("Escape"); await sleep(400);
  await ctx1.close();

  // ---------- the normal view chosen on a phone before: the one bar all the same
  const ctx2 = await b.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true });
  await ctx2.addInitScript(() => { try { localStorage.setItem("matgate.view.mode.v1", "normal"); } catch (e) {} });
  const p2 = await ctx2.newPage();
  p2.on("pageerror", e => { console.log("JS ERROR normal: " + e.message); failures.push("JS error normal"); });
  await signIn(p2); await connecting(p2);
  const view = await p2.evaluate(() => {
    const m = document.getElementById("mobile-tab-menu");
    const strip = document.getElementById("session-tabs");
    return { mode: document.documentElement.dataset.viewMode || "normal",
      button: m ? getComputedStyle(m).display : "missing",
      bar: strip ? (strip.getBoundingClientRect().height > 5) : false };
  });
  check("one bar, no tab strip", { mode: view.mode, bar: view.bar }, { mode: "minimal", bar: false });
  await ctx2.close();

  // ---------- Desktop: unchanged
  const ctx3 = await b.newContext({ viewport: { width: 1280, height: 800 } });
  const p3 = await ctx3.newPage();
  p3.on("pageerror", e => { console.log("JS ERROR desktop: " + e.message); failures.push("JS error desktop"); });
  await signIn(p3);
  const d = await p3.evaluate(() => {
    const m = document.getElementById("mobile-tab-menu");
    return m ? getComputedStyle(m).display : "missing";
  });
  check("desktop: button invisible", d, "none");
  await ctx3.close();

  console.log("failed: " + JSON.stringify(failures));
  await b.close();
  process.exit(failures.length ? 1 : 0);
})().catch(e => { console.error("ABORTED " + e.message); process.exit(1); });
