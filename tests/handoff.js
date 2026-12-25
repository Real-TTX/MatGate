// What MatHub hands over (HandoffService): the administrator makes a key, MatHub says what to open and gets an address that is good once, and whoever opens it lands in
// the session itself - not on the start page beside it. The connection is none of the saved ones.
const { chromium } = require("playwright-core");
const BASE = "http://127.0.0.1:18091";
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};

(async () => {
  const b = await chromium.launch({ headless: true });
  const page = await (await b.newContext({ viewport: { width: 1300, height: 900 } })).newPage();
  page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
  await page.goto(BASE + "/login", { waitUntil: "networkidle" });
  await page.fill("input[name=\"username\"]", "admin");
  await page.fill("input[name=\"password\"]", "test-only-pw");
  await Promise.all([page.waitForURL(u => !/login/.test(u.toString()), { timeout: 20000 }), page.click(".login-submit")]);

  await page.goto(BASE + "/admin/sso", { waitUntil: "networkidle" });
  await Promise.all([page.waitForNavigation(), page.click("[data-handoff-new]")]);
  const key = (await page.textContent("[data-handoff-key]")).trim();
  const hand = (body, bearer = key) => fetch(BASE + "/api/handoff", { method: "POST", headers: { "Content-Type": "application/json", Authorization: "Bearer " + bearer }, body: JSON.stringify(body) });
  const ticket = { kind: "rdp", name: "Handed over", host: "desktop", port: 3389 };
  check("a wrong key is refused", (await hand(ticket, "mgh_wrong")).status, 401);
  const { url } = await (await hand(ticket)).json();
  check("an address of MatGate", /^\/handoff\/[0-9a-f]+$/.test(url), true);

  await page.goto(BASE + url, { waitUntil: "networkidle" });
  await page.waitForFunction(() => document.body.innerText.includes("Handed over"), null, { timeout: 20000 }).catch(() => {});
  check("the session is open", await page.evaluate(() => document.body.innerText.includes("Handed over")), true);
  check("it is none of the saved connections", await page.evaluate(async () => (await (await fetch("/?")).text()).includes("Handed over")), false);
  check("the address is good once", (await page.request.get(BASE + url, { maxRedirects: 0 })).headers().location?.includes("open=") ?? false, false);

  await page.goto(BASE + "/admin/sso", { waitUntil: "networkidle" });
  await Promise.all([page.waitForNavigation(), page.click("[data-handoff-remove]")]);
  check("without the key nothing is handed over", (await hand(ticket)).status, 401);
  await b.close();
  console.log(failures.length ? "FAILED: " + failures.join(", ") : "all ok");
  process.exit(failures.length ? 1 : 0);
})().catch(error => { console.error(error); process.exit(1); });
