// The field of the bar on a wide screen (HtmlViews.Home.cs, openBarAsk): what the "+" behind the tabs, the search at the
// end of the bar and Ctrl+K open - over whatever is in front, and nothing around it moves. It has what Home has: the search
// and an address to connect to, the kinds of a quick connection, the favourites and what was used last.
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
  const b = await chromium.launch({ headless: true });
  try {
    const page = await (await b.newContext({ viewport: { width: 1400, height: 900 } })).newPage();
    page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
    await page.goto(BASE + "/login", { waitUntil: "networkidle" });
    await page.fill("input[name='username']", "admin");
    await page.fill("input[name='password']", "test-only-pw");
    await Promise.all([page.waitForURL(u => !/login/.test(u.toString()), { timeout: 20000 }), page.click(".login-submit")]);
    await sleep(900);

    const open = () => page.evaluate(() => !document.getElementById("bar-ask").hidden);
    const rows = () => page.evaluate(() => [...document.querySelectorAll("#bar-ask .home-hit strong")].map(row => row.textContent));
    const front = () => page.evaluate(() => { const tab = document.querySelector("#session-tabs .session-tab.active"); return tab ? tab.dataset.tabKind : ""; });
    const dialog = () => page.evaluate(() => {
      const box = document.querySelector("[data-home2-proto-dialog]");
      const value = name => (box.querySelector("[name='" + name + "']") || {}).value || "";
      return box.open && box.getClientRects().length ? [value("protocol"), value("host"), value("port")] : null;
    });
    // Where the bar has its parts, and where the page below begins.
    const frame = () => page.evaluate(() => ["[data-nav-home]", "#tab-plus", ".account-trigger", "#shell-page-panels"].map(selector => { const box = document.querySelector(selector).getBoundingClientRect(); return [Math.round(box.left), Math.round(box.top)]; }));

    // ---- on the start page: the plus
    await page.click("#tab-plus");
    await sleep(200);
    check("the plus opens it, the cursor in the field", [await open(), await page.evaluate(() => document.activeElement.matches("[data-bar-ask-input]")), await page.getAttribute("#tab-plus", "aria-expanded")], [true, true, "true"]);
    check("connections are offered before a word is typed", (await rows()).includes("Linux-Testhost"), true);
    check("it stands below the bar, inside the window", await page.evaluate(() => { const box = document.getElementById("bar-ask").getBoundingClientRect(); return [box.top >= document.querySelector(".shell-page-row").getBoundingClientRect().bottom, box.left >= 0 && box.right <= innerWidth && box.bottom <= innerHeight]; }), [true, true]);
    await page.click("#tab-plus");
    await sleep(200);
    check("the plus closes it again", [await open(), await page.getAttribute("#tab-plus", "aria-expanded")], [false, "false"]);
    await page.click("#tab-plus");
    await page.keyboard.press("Escape");
    check("so does Escape, the focus back on the plus", [await open(), await page.evaluate(() => document.activeElement.id)], [false, "tab-plus"]);

    // ---- over a page in a tab: nothing moves, the tab stays in front
    await page.evaluate(() => window.MatgateOpenShellTab("/about", "About"));
    await sleep(1500);
    const before = await frame();
    await page.keyboard.press("Control+k");
    await sleep(200);
    check("Ctrl+K opens it over a page in a tab; the tab stays in front, nothing moves", [await open(), await front(), JSON.stringify(await frame()) === JSON.stringify(before)], [true, "page", true]);
    await page.frameLocator(".shell-page-panel:not(.hidden) iframe").locator("body").click({ position: { x: 40, y: 500 } });
    await sleep(300);
    check("a press into the page closes it", await open(), false);
    await page.click(".shell-nav-search");
    await sleep(200);
    check("the search at the end of the bar opens it as well", await open(), true);

    // ---- searching, an address, a kind
    await page.keyboard.type("linux-testhost 2");
    await sleep(200);
    check("typing narrows the list, the best match first", [(await rows())[0], (await rows()).every(name => /testhost/i.test(name))], ["Linux-Testhost 2", true]);
    await page.fill("[data-bar-ask-input]", "10.0.0.5:22");
    await sleep(200);
    check("an address is offered to connect to", await rows(), ["Connect with SSH"]);
    await page.keyboard.press("Enter");
    await sleep(400);
    check("Enter opens the quick connect with it - over the page in front", [await open(), await dialog(), await front()], [false, ["ssh", "10.0.0.5", "22"], "page"]);
    await page.click("[data-home2-proto-close]");
    await sleep(200);
    check("closed, the dialog is back in the start page", await page.evaluate(() => !!document.querySelector("#new-connection-panel [data-home2-proto-dialog]")), true);
    await page.click("#tab-plus");
    await page.fill("[data-bar-ask-input]", "10.0.0.7");
    await page.click("[data-bar-ask-kind='vnc']");
    await sleep(400);
    check("a kind takes the address that stands in the field", await dialog(), ["vnc", "10.0.0.7", "5900"]);
    await page.click("[data-home2-proto-close]");

    // ---- a connection
    await page.click("#tab-plus");
    await page.fill("[data-bar-ask-input]", "linux-testhost");
    await sleep(200);
    await page.keyboard.press("ArrowDown");
    const picked = await page.evaluate(() => document.querySelector("#bar-ask .home-hit[aria-selected='true'] strong").textContent);
    await page.keyboard.press("ArrowUp");
    check("the arrows go through the rows", [picked, await page.evaluate(() => document.querySelector("#bar-ask .home-hit[aria-selected='true'] strong").textContent)], ["Linux-Testhost 2", "Linux-Testhost"]);
    await page.keyboard.press("Enter");
    await sleep(2500);
    check("Enter opens the connection in a tab of its own", [await open(), await page.evaluate(() => (document.querySelector("#session-tabs .session-tab.active") || { textContent: "" }).textContent.includes("Linux-Testhost"))], [false, true]);

    // ---- its foot
    await page.click("#tab-plus");
    await page.click("#bar-ask .bar-ask-foot a");
    await sleep(1500);
    check("its foot leads to a new connection, in a tab", [await open(), await page.evaluate(() => [...document.querySelectorAll(".shell-page-panel:not(.hidden) iframe")].some(frame => /\/admin\/servers\/new/.test(frame.contentWindow.location.pathname)))], [false, true]);
    await page.click("#tab-plus");
    await page.click("#bar-ask [data-nav-list]");
    await sleep(500);
    check("and to all connections", [await open(), await front(), await page.evaluate(() => document.querySelector("[data-home2-view]").dataset.home2View)], [false, "add", "list"]);
    await page.evaluate(() => document.querySelectorAll("#session-tabs .session-tab:not(.session-tab--add) .session-tab-close").forEach(x => x.click()));
    await sleep(800);
  } catch (e) {
    console.log("ABORTED: " + e.message);
    failures.push("aborted");
  }
  await b.close();
  console.log(failures.length ? "\n" + failures.length + " failed: " + failures.join(", ") : "\nall ok");
  process.exit(failures.length ? 1 : 0);
})();
