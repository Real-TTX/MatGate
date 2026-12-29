// The agent on a Mac, for real, in what needs a machine to see it: set up with sudo it starts for the person, too; a restart
// does not wait for the connection Matgate keeps open; taken away on the server it removes itself once, and one that is set
// up again stays. Changes the machine it runs on - for a throwaway one, as in the job "Build osx-arm64 agent" of agent.yml:
//
//   node tests/agent-mac.js <the agent's program>      (as a user who may use sudo without a password)
const { spawnSync } = require("child_process");
const fs = require("fs");
const os = require("os");
const path = require("path");
const { connect, send } = require("./agent-connect");
const PROGRAM = path.resolve(process.argv[2]);
const AGENT = "/usr/local/lib/matgate-agent/matgate-agent";
const CONFIG = "/Library/Application Support/Matgate Agent/matgate-agent.json";
const UNPACKED = path.join(os.homedir(), ".net");
const PORT = 7614;
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log(String(Math.round(process.uptime())).padStart(4) + " s  " + (ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};
const run = (program, ...args) => {
  const ran = spawnSync(program, args, { encoding: "utf8", timeout: 60000 });
  return { code: ran.status, out: ((ran.stdout || "") + (ran.stderr || "")).trim() };
};
const root = (...command) => run("sudo", ...command);
const until = async (read, wanted, seconds) => {
  for (const end = Date.now() + seconds * 1000; ;) {
    const got = await read();
    if (JSON.stringify(got) === JSON.stringify(wanted) || Date.now() > end) return got;
    await sleep(500);
  }
};
const setupWith = (program, ...options) => root(program, "setup", "--port", String(PORT), "--no-tunnel", "--no-screen", ...options);
const setup = (...options) => setupWith(PROGRAM, ...options);
const token = () => JSON.parse(root("cat", CONFIG).out.replace(/^\uFEFF/, "")).Token;
const starts = () => run(AGENT, "--version").code;
// As root: the person may not look into such a folder, and find then says nothing of it.
const owners = () => root("sh", "-c", `find "${UNPACKED}" -maxdepth 2 -uid 0 -path "*/.net*" 2>/dev/null`).out.split("\n").filter(line => line.startsWith("/"));
const removal = () => root("launchctl", "print", "system/com.matgate.agent.remove").code === 0;

(async () => {
  // ---- set up with sudo, which leaves HOME as it is ----
  root("rm", "-rf", UNPACKED);
  // .NET names the folder after the file: once like the installed program, once as it is downloaded (below).
  const same = path.join(os.tmpdir(), "matgate-agent");
  fs.copyFileSync(PROGRAM, same);
  check("the setup with sudo, by a person who never ran the agent", setupWith(same, "--no-tray").code, 0);
  check("the agent starts for the person", await until(starts, 0, 15), 0);
  check("nothing of root's is left in the home folder", await until(owners, [], 5), []);

  // A person who ran another version before: only this version's folder is root's. And one who has files of other programs there, and the icon.
  root("sh", "-c", `mkdir -p "${UNPACKED}/another-program"; chown ${os.userInfo().uid} "${UNPACKED}/another-program"`);
  check("set up once more, with the icon", setup().code, 0);
  const icon = () => run("pgrep", "-u", String(os.userInfo().uid), "-f", "matgate-agent tray").code === 0;
  check("the icon runs", await until(icon, true, 15), true);
  check("nothing of root's is left of the downloaded file either", await until(owners, [], 5), []);
  check("which starts for the person, too", run(PROGRAM, "--version").code, 0);
  root("sh", "-c", `chown root "${UNPACKED}"; chown -R root "${UNPACKED}/matgate-agent/"*`);
  run("pkill", "-f", "matgate-agent tray");
  check("one version's files are root's: the agent does not start", starts() !== 0, true);
  root("launchctl", "kickstart", "-k", "system/com.matgate.agent");
  check("the service heals it when it starts", await until(starts, 0, 15), 0);
  check("and leaves nothing behind", owners(), []);
  check("other programs' files are still there", fs.existsSync(path.join(UNPACKED, "another-program")), true);
  check("the icon is there again", await until(icon, true, 15), true);

  // ---- a restart while Matgate is connected ----
  await until(async () => { try { (await connect(PORT, token())).destroy(); return true; } catch { return false; } }, true, 15);
  const matgate = await connect(PORT, token());
  await sleep(500);
  const from = Date.now();
  root("launchctl", "bootout", "system/com.matgate.agent");
  const seconds = Math.round((Date.now() - from) / 1000);
  check(`a stop does not wait for Matgate (${seconds} s)`, seconds < 8, true);
  matgate.destroy();
  check("uninstall", root(AGENT, "uninstall").code, 0);

  check("the icon ends with it", await until(icon, false, 15), false);
  check("set up again before the next sign-in", setup().code, 0);
  check("the icon runs again", await until(icon, true, 15), true);
  root(AGENT, "uninstall");

  // ---- taken away on the server ----
  const secret = path.join(os.tmpdir(), "matgate-agent-token");
  const desk = () => { fs.writeFileSync(secret, "a-token-for-this-test-only"); return setup("--desk", "--matgate-url", "https://matgate.invalid", "--token-file", secret).code; };
  check("set up by an app", desk(), 0);
  const server = await connect(PORT, "a-token-for-this-test-only");
  await sleep(500);
  send(server, "desk.uninstall");
  check("taken away on the server, it removes itself", await until(() => fs.existsSync(AGENT), false, 45), false);
  server.destroy();
  check("the removal is over then", await until(removal, false, 8), false);
  check("set up by an app again", desk(), 0);
  await sleep(25000);
  check("it stays", [fs.existsSync(AGENT), run("pgrep", "-f", "matgate-agent run").code], [true, 0]);
  root(AGENT, "uninstall");
  root("launchctl", "remove", "com.matgate.agent.remove");
  console.log(failures.length === 0 ? "ALL OK" : failures.length + " FAILED: " + failures.join(", "));
  process.exit(failures.length === 0 ? 0 : 1);
})().catch(error => { console.log("FAIL  " + error.stack); process.exit(1); });
