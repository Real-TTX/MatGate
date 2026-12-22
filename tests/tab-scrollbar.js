// More tabs than the strip has room for: no scroll bar in it on any width (MatUi's mat-worktabs), the mouse wheel goes
// through the tabs, and the plus stays in sight.
const { chromium } = require("playwright-core");
const BASE = "http://127.0.0.1:18091";
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};

(async () => {
  let b = await chromium.launch({ headless: true });
  // Narrow, so that the tabs overflow at all.
  const page = await (await b.newContext({ viewport: { width: 760, height: 900 } })).newPage();
  page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
  await page.goto(BASE + "/login", { waitUntil: "networkidle" });
  await page.fill("input[name=\"username\"]", "admin");
  await page.fill("input[name=\"password\"]", "test-only-pw");
  await page.click(".login-submit");
  await sleep(1800);

  // Open several places until the strip overflows
  const places = await page.evaluate(async () => {
    const text = await (await fetch("/", { credentials: "same-origin" })).text();
    const list = JSON.parse(text.match(/const availableServers = (\[.*?\]);/s)[1]);
    return list.filter(s => (s.protocol || "") === "LOCAL").map(s => s.id).slice(0, 6);
  });
  for (const id of places) {
    await page.evaluate(i => {
      const el = document.querySelector('[data-server-id="' + i + '"]');
      if (el) { el.click(); }
    }, id);
    await sleep(900);
  }

  const position = await page.evaluate(() => {
    const l = document.getElementById("session-tabs");
    if (!l) return null;
    const s = getComputedStyle(l);
    return {
      overflows: l.scrollWidth > l.clientWidth + 2,
      width: l.scrollWidth + "/" + l.clientWidth,
      bar: s.scrollbarWidth,
      innerHeight: l.clientHeight,
    };
  });
  console.log("     strip: " + JSON.stringify(position));
  check("the strip overflows", position.overflows, true);
  check("there is no scroll bar in it", position.bar, "none");
  check("the tab in front, opened last, is in view", await page.evaluate(() => {
    const strip = document.getElementById("session-tabs").getBoundingClientRect(), tab = document.querySelector("#session-tabs .session-tab.active").getBoundingClientRect();
    return tab.left >= strip.left - 1 && tab.right <= strip.right + 1;
  }), true);

  // Mouse over it
  await page.evaluate(() => { document.getElementById("session-tabs").scrollLeft = 0; });
  await page.hover("#session-tabs");
  await page.mouse.wheel(0, 200);
  await sleep(500);
  const onHover = await page.evaluate(() => {
    const l = document.getElementById("session-tabs");
    return { left: l.scrollLeft, end: l.scrollWidth - l.clientWidth, innerHeight: l.clientHeight };
  });
  console.log("     with the mouse: " + JSON.stringify(onHover));
  check("the wheel goes through the tabs, to the end", onHover.left > 0 && onHover.end - onHover.left <= 1, true);
  check("the tabs do not jump", onHover.innerHeight, position.innerHeight);

  await page.screenshot({ path: "tab-scrollbar.png", clip: { x: 0, y: 0, width: 760, height: 120 } });

  // On a wide screen the tabs stand in the header bar: no scroll bar there, the mouse wheel goes through them.
  await page.setViewportSize({ width: 1000, height: 700 });
  await sleep(500);
  await page.evaluate(() => { document.getElementById("session-tabs").scrollLeft = 0; });
  await page.hover("#session-tabs");
  await page.mouse.wheel(0, 200);
  await sleep(400);
  const wide = await page.evaluate(() => {
    const l = document.getElementById("session-tabs");
    return [getComputedStyle(l).scrollbarWidth, l.scrollWidth > l.clientWidth + 2, l.scrollLeft > 50, document.getElementById("tab-plus").getBoundingClientRect().right <= innerWidth];
  });
  check("in the header bar: no scroll bar, the wheel moves the tabs, the plus stays in sight", wide, ["none", true, true, true]);
  console.log("failed: " + JSON.stringify(failures));
  await b.close();
  process.exit(failures.length ? 1 : 0);
})().catch(e => { console.error("ABORTED " + e.message); process.exit(1); });
