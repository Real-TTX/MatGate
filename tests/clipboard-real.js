// The clipboard the way a person uses it, on Matgate's own engine: the real clipboard of this browser (no
// made-up paste events), real key presses, the page tab inside the shell as it opens from the start page.
//   RDP and VNC:
//     copied here, Ctrl+V in the session          -> pasted there (and on the remote clipboard)
//     copied in the session                        -> on this device's clipboard, without a click first
//     copied in the session, Ctrl+V in the session -> what was copied there, not something older from here
//     copied here again after that, Ctrl+V         -> the new text from here
//   RDP through Guacamole: the same, both ways
//   SSH:
//     copied here, Ctrl+V and Ctrl+Shift+V in the terminal -> typed into the shell
//     marked with the mouse, Ctrl+Shift+C            -> on this device's clipboard
const { chromium } = require("playwright-core");
const { execFileSync } = require("child_process");
const BASE = "http://127.0.0.1:18091";
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log((ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};
const onDesktop = (command, display) => {
  try {
    return execFileSync("docker", ["exec", "-u", "demo", "-e", "DISPLAY=" + (display || ":10"), "matgate-tests-desktop-1", "sh", "-c", command], { encoding: "utf8" }).trim();
  } catch (e) { return "ERROR " + String(e.stderr || e.message).trim().split("\n").pop(); }
};
const onSsh = command => {
  try { return execFileSync("docker", ["exec", "matgate-tests-ssh-1", "sh", "-c", command], { encoding: "utf8" }).trim(); }
  catch (e) { return "ERROR " + String(e.stderr || e.message).trim().split("\n").pop(); }
};
const only = process.argv[2] || "";

(async () => {
  const b = await chromium.launch({ headless: true });
  const context = await b.newContext({ viewport: { width: 1300, height: 860 }, permissions: ["clipboard-read", "clipboard-write"] });
  const page = await context.newPage();
  page.on("pageerror", e => { console.log("JS ERROR: " + e.message); failures.push("JS error"); });
  await page.goto(BASE + "/login", { waitUntil: "networkidle" });
  await page.fill("input[name=\"username\"]", "admin");
  await page.fill("input[name=\"password\"]", "test-only-pw");
  await Promise.all([page.waitForURL(u => !/login/.test(u.toString()), { timeout: 20000 }), page.click(".login-submit")]);
  await sleep(1000);

  const servers = () => page.evaluate(async () => JSON.parse((await (await fetch("/", { credentials: "same-origin" })).text()).match(/const availableServers = (\[.*?\]);/s)[1]));
  const connection = async (name, protocol, fields) => {
    const existing = (await servers()).find(s => s.name === name);
    await page.goto(BASE + (existing ? "/admin/servers/" + existing.id : "/admin/servers/new"), { waitUntil: "networkidle" });
    await sleep(400);
    await page.evaluate(([n, p, f]) => {
      document.querySelector("[data-protocol-option='" + p + "']").click();
      const set = (field, value) => {
        const all = [...document.querySelectorAll("[name='" + field + "']")];
        const el = all.find(e => !e.disabled) || all[0];
        if (el.type === "checkbox") { el.checked = !!value; } else { el.value = value; }
        el.dispatchEvent(new Event("change", { bubbles: true }));
      };
      set("name", n);
      Object.entries(f).forEach(([field, value]) => set(field, value));
      document.querySelector("[name='name']").form.requestSubmit();
    }, [name, protocol, fields]).catch(() => { });
    await sleep(1500);
    return (await servers()).find(s => s.name === name);
  };
  // This device's clipboard, written and read the way another program would (from the top page).
  const setLocal = text => page.evaluate(t => navigator.clipboard.writeText(t), text);
  const getLocal = () => page.evaluate(() => navigator.clipboard.readText().catch(e => "ERR " + e.message));
  const viewOf = async id => {
    for (let i = 0; i < 60; i++) {
      const frame = page.frames().find(f => /\/(display|agent)\/.+\/screen/.test(f.url()) && f.url().includes(id));
      if (frame && (await frame.evaluate(() => window.__screen ? window.__screen.frames : 0).catch(() => 0)) >= 2) { return frame; }
      await sleep(400);
    }
    return null;
  };
  const clickInto = async (view, x, y) => {
    const box = await view.locator("#screen").boundingBox();
    const size = await view.evaluate(() => { const c = document.getElementById("screen"); return { w: c.width, h: c.height }; });
    await page.mouse.click(box.x + x * box.width / size.w, box.y + y * box.height / size.h);
    await sleep(400);
  };
  const remoteClip = display => onDesktop("timeout 3 xclip -o -selection clipboard", display);
  const remoteCopy = (text, display) => onDesktop("pkill xclip; printf '" + text + "' | timeout 30 xclip -i -selection clipboard -loops 0 >/dev/null 2>&1 &", display);
  const waitFor = async (fn, want, tries = 25) => { let got; for (let i = 0; i < tries; i++) { got = await fn(); if (got === want) { return got; } await sleep(500); } return got; };

  const screenCase = async (label, id, display) => {
    onDesktop("pkill xclip; true", display);
    await page.goto(BASE + "/?open=" + id, { waitUntil: "domcontentloaded" });
    const view = await viewOf(id);
    check(label + ": the session shows a picture", !!view, true);
    if (!view) { return; }
    await sleep(2500);
    // 1. Copied on this device (another program: the page loses the focus first), then Ctrl+V in the session.
    await page.evaluate(() => window.blur());
    await setLocal("Von hier " + label + " 1");
    await clickInto(view, 300, 200);
    await page.keyboard.press("Control+v");
    check(label + ": copied here, Ctrl+V -> on the remote clipboard", await waitFor(() => remoteClip(display), "Von hier " + label + " 1"), "Von hier " + label + " 1");
    // 2. Copied in the session -> this device, with the session in front and nothing clicked.
    remoteCopy("Von dort " + label + " 2", display);
    check(label + ": copied there -> this device's clipboard", await waitFor(getLocal, "Von dort " + label + " 2"), "Von dort " + label + " 2");
    // 3. Copied here again (focus away and back), then Ctrl+V: the new text.
    await page.evaluate(() => window.blur());
    await setLocal("Von hier " + label + " 3");
    await clickInto(view, 300, 220);
    await page.keyboard.press("Control+v");
    check(label + ": copied here again, Ctrl+V -> the new text there", await waitFor(() => remoteClip(display), "Von hier " + label + " 3"), "Von hier " + label + " 3");
    // 4. Copied there, without leaving: still Ctrl+V there pastes it (no older text from here over it).
    remoteCopy("Von dort " + label + " 4", display);
    await sleep(1500);
    await page.keyboard.press("Control+v");
    await sleep(2500);
    check(label + ": copied there, Ctrl+V there -> the remote clipboard keeps it", remoteClip(display), "Von dort " + label + " 4");
    check(label + ": and this device has it as well", await getLocal(), "Von dort " + label + " 4");
  };

  try {
    if (!only || only === "rdp") {
      const rdp = await connection("Clip-RDP", "Rdp", { host: "desktop", port: "3389", targetUserName: "demo", targetPassword: "demo-only-pw", keyboardLayout: "en-us-qwerty", engine: "" });
      await screenCase("RDP", rdp.id, ":10");
    }
    if (!only || only === "vnc") {
      const vnc = await connection("Clip-VNC", "Vnc", { host: "desktop", port: "5901", targetPassword: "demo-pw1", engine: "" });
      await screenCase("VNC", vnc.id, ":1");
    }
    if (!only || only === "guac") {
      // Guacamole's way: the screen is drawn in the shell itself (no frame of its own).
      const g = await connection("Clip-RDP-Guac", "Rdp", { host: "desktop", port: "3389", targetUserName: "demo", targetPassword: "demo-only-pw", keyboardLayout: "en-us-qwerty", engine: "guacamole" });
      onDesktop("pkill xclip; true", ":10");
      await page.goto(BASE + "/?open=" + g.id, { waitUntil: "domcontentloaded" });
      await sleep(9000);
      const center = async () => { await page.mouse.click(700, 450); await sleep(400); };
      await page.evaluate(() => window.blur());
      await setLocal("Von hier GUAC 1");
      await center();
      await page.keyboard.press("Control+v");
      check("GUAC: copied here, Ctrl+V -> on the remote clipboard", await waitFor(() => remoteClip(":10"), "Von hier GUAC 1"), "Von hier GUAC 1");
      remoteCopy("Von dort GUAC 2", ":10");
      check("GUAC: copied there -> this device's clipboard", await waitFor(getLocal, "Von dort GUAC 2"), "Von dort GUAC 2");
      await page.evaluate(() => window.blur());
      await setLocal("Von hier GUAC 3");
      await center();
      await page.keyboard.press("Control+v");
      check("GUAC: copied here again, Ctrl+V -> the new text there", await waitFor(() => remoteClip(":10"), "Von hier GUAC 3"), "Von hier GUAC 3");
    }
    if (!only || only === "ssh") {
      const ssh = await connection("Clip-SSH", "Ssh", { host: "ssh", port: "2222", targetUserName: "demo", targetPassword: "demo-only-pw", engine: "" });
      await page.goto(BASE + "/?open=" + ssh.id, { waitUntil: "domcontentloaded" });
      await sleep(5000);
      const term = page.frames().find(f => /\/(ssh|terminal)/.test(f.url())) || page.mainFrame();
      const screen = term.locator(".xterm-screen").first();
      await screen.click();
      await sleep(300);
      onSsh("rm -f /tmp/clip-*.txt");
      await page.evaluate(() => window.blur());
      await setLocal("echo clipA > /tmp/clip-a.txt");
      await screen.click();
      await page.keyboard.press("Control+v");
      await page.keyboard.press("Enter");
      await sleep(1500);
      check("SSH: copied here, Ctrl+V -> typed into the shell", onSsh("cat /tmp/clip-a.txt 2>/dev/null"), "clipA");
      await setLocal("echo clipB > /tmp/clip-b.txt");
      await page.keyboard.press("Control+Shift+v");
      await page.keyboard.press("Enter");
      await sleep(1500);
      check("SSH: Ctrl+Shift+V -> typed into the shell", onSsh("cat /tmp/clip-b.txt 2>/dev/null"), "clipB");
      await page.keyboard.type("clear; echo MARKIERT-77\n", { delay: 20 });
      await sleep(1200);
      // A double click on the word in the terminal marks it.
      const mark = async () => {
        const pos = await term.evaluate(() => {
          const rows = [...document.querySelectorAll(".xterm-rows > div")];
          const el = rows.find(r => r.textContent.trim() === "MARKIERT-77");
          const r = el ? el.getBoundingClientRect() : null;
          return r ? { x: r.left + 20, y: r.top + r.height / 2 } : null;
        });
        if (!pos) { return false; }
        const frameBox = term === page.mainFrame() ? { x: 0, y: 0 } : await (await term.frameElement()).boundingBox();
        await page.mouse.dblclick(frameBox.x + pos.x, frameBox.y + pos.y);
        await sleep(300);
        return true;
      };
      for (const chord of ["Control+c", "Control+Shift+c", "Control+Insert"]) {
        await setLocal("vorher");
        if (await mark()) {
          await page.keyboard.press(chord);
          await sleep(800);
        }
        check("SSH: marked, " + chord + " -> this device's clipboard", await getLocal(), "MARKIERT-77");
      }
      // Nothing marked: Ctrl+C is ^C for the program as before.
      await page.keyboard.type("sleep 30; echo nicht-unterbrochen > /tmp/clip-c.txt\n", { delay: 15 });
      await sleep(1200);
      await page.keyboard.press("Control+c");
      await sleep(800);
      await page.keyboard.type("echo unterbrochen > /tmp/clip-c.txt\n", { delay: 15 });
      await sleep(1500);
      check("SSH: nothing marked, Ctrl+C stops the program", onSsh("cat /tmp/clip-c.txt 2>/dev/null"), "unterbrochen");
    }
  } catch (e) { console.log("ABORTED " + String(e.stack || e).split("\n").slice(0, 3).join(" | ")); failures.push("aborted"); }
  await b.close();
  console.log(failures.length ? "\n" + failures.length + " FAILED: " + failures.join(", ") : "\nall passed");
  process.exit(failures.length ? 1 : 0);
})();
