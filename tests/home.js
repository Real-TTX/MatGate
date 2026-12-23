// Home: one field for what is saved and for an address, the kinds of a quick connection, the sessions that are open
// with a picture of each, the connections in tiles or as a list - and the way to the page of all connections and back.
const { chromium } = require("playwright-core");
const BASE = "http://127.0.0.1:18091";
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};
const until = async (page, what, arg = null, ms = 15000) => {
  for (const end = Date.now() + ms; Date.now() < end; await sleep(150)) {
    const got = await page.evaluate(what, arg).catch(() => null);
    if (got) { return got; }
  }
  return null;
};
const viewOf = page => page.evaluate(() => {
  const seen = selector => !!(document.querySelector(selector) || {}).offsetParent;
  return [document.querySelector("[data-home2-view]").dataset.home2View, seen("[data-home]"), seen("[data-home2-all]")];
});
const hits = page => page.evaluate(() => {
  const box = document.getElementById("home-hits");
  return box.hidden ? null : [...box.querySelectorAll("[role='option']")].map(row => row.querySelector("strong").textContent);
});
const dialog = page => page.evaluate(() => {
  const box = document.querySelector("[data-home2-proto-dialog]");
  const value = name => box.querySelector("[data-home2-qc-form] [name='" + name + "']").value;
  return box.open ? [document.querySelector("[data-home2-qc-proto-input]").value, value("host"), value("port"), value("username"), (document.activeElement || {}).name || ""] : null;
});
const closeDialog = async page => { await page.click("[data-home2-proto-close]"); await sleep(200); };

(async () => {
  const b = await chromium.launch({ headless: true });
  try {
    const context = await b.newContext({ viewport: { width: 1400, height: 950 } });
    context.setDefaultTimeout(10000);
    const page = await context.newPage();
    page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
    await page.goto(BASE + "/login", { waitUntil: "networkidle" });
    await page.fill("input[name='username']", "admin");
    await page.fill("input[name='password']", "test-only-pw");
    await Promise.all([page.waitForURL(u => !/login/.test(u.toString()), { timeout: 20000 }), page.click(".login-submit")]);
    await page.goto(BASE + "/", { waitUntil: "networkidle" });
    await sleep(600);

    // ---- the page as it comes
    check("the start page opens on Home", await viewOf(page), ["home", true, false]);
    check("it greets by the time of day", await page.evaluate(() => /^(Good (morning|afternoon|evening)|Guten (Morgen|Tag|Abend)), \S/.test(document.querySelector(".home-hello").textContent)), true);
    check("nothing is open, and nothing says so", await page.evaluate(() => document.querySelector("[data-home-open]").hidden), true);
    check("its connections are tiles", await page.evaluate(() => getComputedStyle(document.querySelector(".home-favorites .conn-cards")).display), "grid");

    // ---- the field: what is saved
    await page.click("[data-home-ask-input]");
    await page.keyboard.type("linux-testhost");
    const found = await hits(page);
    check("typing finds the connection, the exact name first", found && found[0], "Linux-Testhost");
    await page.keyboard.press("Escape");
    check("Escape empties the field", [await page.inputValue("[data-home-ask-input]"), await hits(page)], ["", null]);
    await page.keyboard.press("Control+k");
    check("Ctrl+K leads into it", await page.evaluate(() => document.activeElement.matches("[data-home-ask-input]")), true);

    // ---- the field: an address
    await page.fill("[data-home-ask-input]", "demo@10.0.0.5:22");
    check("an address is offered to connect to", (await hits(page)), ["Connect with SSH"]);
    await page.keyboard.press("Enter");
    await sleep(300);
    check("Enter opens the quick connect with all of it filled in, the cursor in what is missing", await dialog(page), ["ssh", "10.0.0.5", "22", "demo", "password"]);
    await closeDialog(page);
    await page.fill("[data-home-ask-input]", "10.0.0.6");
    check("an address alone is offered with the kinds of the quick connect", ((await hits(page)) || []).slice(0, 3), ["Connect with RDP", "Connect with SSH", "Connect with VNC"]);
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("Enter");
    await sleep(300);
    check("and the one the arrows chose is taken", (await dialog(page) || []).slice(0, 3), ["vnc", "10.0.0.6", "5900"]);
    await closeDialog(page);
    await page.fill("[data-home-ask-input]", "10.0.0.7");
    await page.click(".home-hello");
    await page.click(".home2-quick-row [data-home2-qc='ssh']");
    await sleep(300);
    check("a kind below the field takes the address that stands in it", (await dialog(page) || []).slice(0, 3), ["ssh", "10.0.0.7", "22"]);
    await closeDialog(page);
    await page.fill("[data-home-ask-input]", "");
    await page.click("[data-home] [data-home2-more]");
    await sleep(300);
    check("with nothing typed the button opens the dialog, empty", ((await dialog(page)) || [])[1], "");
    await closeDialog(page);

    // ---- a session that is open
    await page.fill("[data-home-ask-input]", "linux-testhost");
    await page.keyboard.press("Enter");
    await until(page, () => document.querySelector(".session-tab:not([data-tab-kind='add'])"));
    let terminal = "";
    for (let i = 0; i < 60 && !/\S/.test(terminal); i++) {
      const frame = page.frames().find(entry => /\/ssh\/.+\/terminal/.test(entry.url()));
      terminal = frame ? await frame.evaluate(() => (document.querySelector(".xterm-rows") || {}).textContent || "").catch(() => "") : "";
      await sleep(250);
    }
    check("Enter on a connection opens it", /\S/.test(terminal), true);
    await sleep(500);
    // (The menu column is folded away while a session is in front.)
    await page.click("#desk-back");
    await sleep(400);
    check("Home shows it, with its picture and since when", await page.evaluate(() => {
      const card = document.querySelector("[data-home-live]");
      return card ? [document.querySelectorAll("[data-home-live]").length, card.querySelector("strong").textContent, /^(since|seit) \d/.test(card.querySelector("small").textContent), !!card.querySelector(".home-live-shot > canvas")] : null;
    }), [1, "Linux-Testhost", true, true]);
    check("and its connection has the dot of an open one", await page.evaluate(() => [...document.querySelectorAll("[data-home] [data-home2-card], [data-home2-all] [data-home2-card]")].some(card => card.dataset.cardOpen !== undefined)), true);
    await page.click("[data-home-live]");
    await sleep(400);
    check("a click on the picture leads back into it", await page.evaluate(() => [document.querySelector(".session-tab.active, .session-tab[aria-selected='true']")?.textContent.includes("Linux-Testhost"), !!document.querySelector("[data-home]").offsetParent]), [true, false]);

    // ---- all connections, and back
    await page.click("#desk-back");
    await page.click(".mat-nav__item[data-nav-list]");
    await sleep(300);
    check("\"Connections\" in the menu shows all of them", await viewOf(page), ["list", false, true]);
    check("and is the entry that is marked", await page.evaluate(() => ["home", "list"].map(name => document.querySelector(".mat-nav__item[data-nav-" + name + "]").matches(".is-active, .active, [aria-current]"))), [false, true]);
    await page.reload({ waitUntil: "networkidle" });
    await sleep(800);
    check("a reload stays there", (await viewOf(page))[0], "list");
    await page.click("body > header .brand");
    await sleep(300);
    check("the logo leads to Home", await viewOf(page), ["home", true, false]);

    // ---- a list or tiles: each page has its own, and keeps it
    const looks = () => page.evaluate(() => ["home", "list"].map(of => document.querySelector("[data-as-of='" + of + "']").dataset.as));
    check("Home comes in tiles, all connections as a list", await looks(), ["tiles", "list"]);
    await page.click(".home-favorites [data-conn-as='list']");
    await page.click(".mat-nav__item[data-nav-list]");
    await page.click(".home2-tools [data-conn-as='tiles']");
    check("the other way round", await looks(), ["list", "tiles"]);
    check("the list of all in tiles has no head of a table", await page.evaluate(() => getComputedStyle(document.querySelector("[data-home2-all] .home2-columns")).display), "none");
    await page.goto(BASE + "/", { waitUntil: "networkidle" });
    await sleep(600);
    check("and so it stays", await looks(), ["list", "tiles"]);

    // ---- the session is closed: nothing is open any more
    await page.evaluate(() => document.querySelector(".session-tab:not(#new-connection-tab) .session-tab-close").click());
    await until(page, () => !document.querySelector(".session-tab:not(#new-connection-tab) .session-tab-close"));
    await page.click(".mat-nav__item[data-nav-home]");
    await sleep(300);
    check("closed, it is gone from Home", await page.evaluate(() => [document.querySelectorAll("[data-home-live]").length, document.querySelector("[data-home-open]").hidden]), [0, true]);

    // ---- a phone
    const phone = await (await b.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, storageState: await context.storageState() })).newPage();
    phone.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
    await phone.addInitScript(() => { localStorage.removeItem("matgate.connections.as.home"); });
    await phone.goto(BASE + "/", { waitUntil: "networkidle" });
    await sleep(800);
    check("on a phone: Home, no wider than the phone", [await viewOf(phone), await phone.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)], [["home", true, false], true]);
    check("its connections stand two in a row", await phone.evaluate(() => getComputedStyle(document.querySelector(".home-favorites .conn-cards")).gridTemplateColumns.split(" ").length), 2);
    check("the field is large enough not to zoom", await phone.evaluate(() => getComputedStyle(document.querySelector("[data-home-ask-input]")).fontSize), "16px");
    check("the name stands beside the logo", await phone.evaluate(() => !!document.querySelector("body > header .brand-word").offsetParent), true);
  }
  finally {
    await b.close();
  }
  console.log(failures.length ? "\n" + failures.length + " FAILED: " + failures.join(", ") : "\nall passed");
  process.exit(failures.length ? 1 : 0);
})().catch(e => { console.error("ABORTED " + e.stack); process.exit(1); });
