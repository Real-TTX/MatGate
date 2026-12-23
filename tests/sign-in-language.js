// The language before the sign-in (0.94.1): the pages follow the browser until somebody has chosen one; signed in,
// the user's own language counts, whatever the browser says.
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
  try {
    const open = async locale => {
      const page = await (await b.newContext({ viewport: { width: 1280, height: 860 }, locale })).newPage();
      page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
      return page;
    };
    const seen = page => page.evaluate(() => [document.documentElement.lang, document.querySelector(".login-submit").textContent.trim()]);

    const german = await open("de-DE");
    await german.goto(BASE + "/login", { waitUntil: "networkidle" });
    check("a German browser gets the page in German", await seen(german), ["de", "Anmelden"]);
    await german.goto(BASE + "/language/en?returnUrl=/login", { waitUntil: "networkidle" });
    check("a language chosen before counts more", (await seen(german))[0], "en");

    for (const locale of ["en-US", "fr-FR"]) {
      const page = await open(locale);
      await page.goto(BASE + "/login", { waitUntil: "networkidle" });
      check("a browser in " + locale + " gets it in English", (await seen(page))[0], "en");
    }

    // The test user's own language is English.
    const signedIn = await open("de-DE");
    await signedIn.goto(BASE + "/login", { waitUntil: "networkidle" });
    await signedIn.fill("input[name='username']", "admin");
    await signedIn.fill("input[name='password']", "test-only-pw");
    await Promise.all([signedIn.waitForURL(u => !/login/.test(u.toString()), { timeout: 20000 }), signedIn.click(".login-submit")]);
    check("signed in it is the user's own language", await signedIn.evaluate(() => document.documentElement.lang), "en");
  }
  finally {
    await b.close();
  }
  console.log(failures.length ? "\n" + failures.length + " FAILED: " + failures.join(", ") : "\nall passed");
  process.exit(failures.length ? 1 : 0);
})().catch(e => { console.error("ABORTED " + e.stack); process.exit(1); });
