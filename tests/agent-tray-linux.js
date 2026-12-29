// The agent's icon on a Linux desktop, for real: systemd, polkit, a person signed in at a desktop with a notification
// area (Xfce's panel under Xvfb), and the agent set up the way an administrator does it. Changes the machine it runs
// on (a user, the agent as a service) - for a throwaway one, as in the job "Tray on a Linux desktop" of agent.yml:
//
//   sudo node tests/agent-tray-linux.js <the agent's program> <folder for the pictures>
//
// The icon is read and used as the panel does it: over D-Bus (StatusNotifierItem, com.canonical.dbusmenu).
const { spawnSync } = require("child_process");
const fs = require("fs");
const path = require("path");
const { connect } = require("./agent-connect");
const PROGRAM = path.resolve(process.argv[2]);
const PICTURES = path.resolve(process.argv[3] || "tray-linux");
const AGENT = "/opt/matgate-agent/matgate-agent";
const MENU_ENTRY = "/usr/local/share/applications/matgate-agent.desktop";
const AUTOSTART = "/etc/xdg/autostart/matgate-agent-tray.desktop";
const RULE = "/etc/polkit-1/rules.d/49-matgate-test.rules";
const PERSON = "anna";
const sleep = ms => new Promise(r => setTimeout(r, ms));
const failures = [];
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log(String(Math.round(process.uptime())).padStart(4) + " s  " + (ok ? "ok   " : "FAIL ") + name + "  got=" + JSON.stringify(got) + (ok ? "" : " want=" + JSON.stringify(want)));
  if (!ok) failures.push(name);
};
const root = command => {
  const ran = spawnSync("bash", ["-c", command], { encoding: "utf8", timeout: 60000 });
  return { code: ran.status, out: (ran.stdout || "").trim(), err: (ran.stderr || "").trim() };
};
let uid;
const anna = (command, environment = "DISPLAY=:7") => {
  const ran = spawnSync("runuser", ["-u", PERSON, "--", "env", "-u", "DISPLAY", ...environment.split(" ").filter(Boolean), "HOME=/home/" + PERSON, "LANG=C.UTF-8",
    `XDG_RUNTIME_DIR=/run/user/${uid}`, `DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/${uid}/bus`, "bash", "-c", command], { encoding: "utf8", timeout: 20000, cwd: "/tmp" });
  return { code: ran.status, out: (ran.stdout || "").trim(), err: (ran.stderr || "").trim() };
};
// What is wanted within the time, or what there was last.
const until = async (read, wanted, seconds = 20) => {
  let got;
  for (const end = Date.now() + seconds * 1000; ;) {
    got = await read();
    if (typeof wanted === "function" ? wanted(got) : JSON.stringify(got) === JSON.stringify(wanted)) return got;
    if (Date.now() > end) return got;
    await sleep(300);
  }
};

// As a click in the menu of the applications. What it starts lives on and must not hold our end of its output.
const launch = entry => anna(`gio launch ${entry} >/dev/null 2>&1`);

// ---- the icon, as the panel sees it ----
const ask = (to, at, call) => anna(`gdbus call --session --dest ${to} --object-path ${at} --method ${call}`).out;
const property = (item, name) => ask(item, "/StatusNotifierItem", `org.freedesktop.DBus.Properties.Get org.kde.StatusNotifierItem ${name}`);
const icon = () => (ask("org.kde.StatusNotifierWatcher", "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties.Get org.kde.StatusNotifierWatcher RegisteredStatusNotifierItems")
  .match(/org\.kde\.StatusNotifierItem-\d+-\d+/g) || []).find(item => property(item, "Title").includes("MatGate Agent")) || null;
const menuOf = item => (property(item, "Menu").match(/'(\/[^']+)'/) || [])[1];
const entries = () => {
  const item = icon();
  if (!item) return [];
  const layout = ask(item, menuOf(item), "com.canonical.dbusmenu.GetLayout -- 0 -1 '@as []'");
  return [...layout.matchAll(/\((\d+), \{([^}]*)\}/g)]
    .map(([, id, properties]) => ({ id, text: (properties.match(/'label': <['"]([^'"]*)['"]>/) || [])[1], enabled: !/'enabled': <false>/.test(properties) }))
    .filter(entry => entry.text);
};
const state = () => (entries()[1] || {}).text || null;
const click = text => {
  const item = icon();
  const entry = entries().find(entry => entry.text === text);
  if (!item || !entry) { check("the menu offers " + text, entry || null, "an entry"); return; }
  ask(item, menuOf(item), `com.canonical.dbusmenu.Event -- ${entry.id} clicked '<"">' 0`);
};
const icons = () => root(`pgrep -u ${PERSON} -x matgate-agent`).out.split("\n").filter(Boolean);
const service = () => root("systemctl show matgate-agent --property=MainPID --value").out;
const active = () => root("systemctl is-active matgate-agent").out;
const windows = () => anna("xdotool search --onlyvisible --name '^MatGate Agent' getwindowname %@ 2>/dev/null").out.split("\n").filter(Boolean).sort();
const closeWindows = async () => { anna("for w in $(xdotool search --onlyvisible --name '^MatGate Agent' 2>/dev/null); do timeout 3 xdotool windowactivate --sync $w key Escape; sleep 0.2; done"); await until(windows, [], 5); };
const picture = name => {
  anna(`import -window root /tmp/${name}.png`);
  root(`mkdir -p '${PICTURES}' && mv /tmp/${name}.png '${PICTURES}/'`);
};
// Everything set, without the token (it stays, but nobody needs to read it here).
const settings = () => root("grep -v '\"Token\"' /etc/matgate-agent/matgate-agent.json | sha256sum").out;

// The end, or a step without which the rest would only wait for what cannot come.
const finish = () => {
  if (failures.length > 0) {
    picture("failed");
    for (const command of ["loginctl list-sessions --no-pager", "systemctl status anna-desktop matgate-agent --no-pager -n 25", `journalctl _UID=${uid} --no-pager | tail -30`, `ps -u ${PERSON} -o pid,args`]) {
      const said = root(command);
      console.log("--- " + command + "\n" + said.out + said.err);
    }
  }
  root(`rm -f ${RULE} /tmp/matgate-agent-next; systemctl stop anna-desktop; [ ! -f /tmp/environment.before ] || cp /tmp/environment.before /etc/environment; chmod -R a+rX '${PICTURES}'`);
  console.log(failures.length === 0 ? "ALL OK" : failures.length + " FAILED: " + failures.join(", "));
  process.exit(failures.length === 0 ? 0 : 1);
};

const DESKTOP = `#!/bin/bash
export DISPLAY=:7 LANG=C.UTF-8 DBUS_SESSION_BUS_ADDRESS="unix:path=$XDG_RUNTIME_DIR/bus"
Xvfb :7 -screen 0 1280x800x24 -nolisten tcp &
for i in $(seq 50); do xdpyinfo >/dev/null 2>&1 && break; sleep 0.1; done
xsetroot -solid '#3b5168'
# What every desktop does at sign-in: the person's service manager learns of the display.
dbus-update-activation-environment --systemd DISPLAY
openbox &
mkdir -p ~/.config/xfce4/xfconf/xfce-perchannel-xml
cat > ~/.config/xfce4/xfconf/xfce-perchannel-xml/xfce4-panel.xml <<'X'
<?xml version="1.0" encoding="UTF-8"?>
<channel name="xfce4-panel" version="1.0">
  <property name="configver" type="int" value="2"/>
  <property name="panels" type="array"><value type="int" value="1"/>
    <property name="panel-1" type="empty">
      <property name="position" type="string" value="p=6;x=0;y=0"/><property name="length" type="uint" value="100"/>
      <property name="position-locked" type="bool" value="true"/><property name="size" type="uint" value="32"/>
      <property name="plugin-ids" type="array"><value type="int" value="1"/><value type="int" value="2"/><value type="int" value="3"/><value type="int" value="4"/></property>
    </property>
  </property>
  <property name="plugins" type="empty">
    <property name="plugin-1" type="string" value="applicationsmenu"/>
    <property name="plugin-2" type="string" value="separator"><property name="expand" type="bool" value="true"/><property name="style" type="uint" value="0"/></property>
    <property name="plugin-3" type="string" value="systray"><property name="square-icons" type="bool" value="true"/></property>
    <property name="plugin-4" type="string" value="clock"/>
  </property>
</channel>
X
xfce4-panel --disable-wm-check &
wait
`;

(async () => {
  // ---- a person at a desktop ----
  root(`id ${PERSON} || useradd --create-home --shell /bin/bash ${PERSON}`);
  uid = root(`id -u ${PERSON}`).out;
  fs.writeFileSync("/tmp/anna-desktop.sh", DESKTOP, { mode: 0o755 });
  // GitHub's machines name the folders of their own user (XDG_CONFIG_HOME, XDG_RUNTIME_DIR) for everybody who signs in.
  root("cp /etc/environment /tmp/environment.before; sed -i /^XDG_/d /etc/environment");
  // A session of logind's, as a display manager opens one.
  root(`systemctl reset-failed anna-desktop 2>/dev/null; systemd-run --unit=anna-desktop --uid=${PERSON} --property=PAMName=login --setenv=XDG_SESSION_CLASS=user --setenv=XDG_SESSION_TYPE=x11 --working-directory=/home/${PERSON} /tmp/anna-desktop.sh`);
  const watching = await until(() => ask("org.kde.StatusNotifierWatcher", "/StatusNotifierWatcher", "org.freedesktop.DBus.Peer.Ping"), "()", 30);
  check("a desktop with a notification area", watching, "()");
  if (watching !== "()") finish();

  // ---- setup: the icon is there at once, whatever umask the administrator has ----
  const setup = (program, options) => root(`umask 077; cd /tmp; '${program}' setup ${options}`);
  const first = setup(PROGRAM, "--port 7600 --tunnel --no-claude --matgate-url https://matgate.example.com");
  check("the setup", first.code, 0);
  if (first.code !== 0) { console.log(first.out + "\n" + first.err); finish(); }
  check("the icon comes with the setup, for who is signed in", (await until(icon, item => item !== null, 25)) !== null, true);
  if (!icon()) finish();
  check("and says that the agent runs", await until(state, "Läuft"), "Läuft");
  check("one icon, the person's own", icons().length, 1);
  check("its menu", entries().map(entry => entry.text).slice(1), ["Läuft", "MatGate Agent öffnen", "Verbindungsdaten …", "Info …", "Einrichten …", "Log-Ordner öffnen", "Dienst starten …", "Dienst beenden …", "Dienst neu starten …", "Beenden"]);
  check("starting is not offered while it runs", entries().filter(entry => !entry.enabled).map(entry => entry.text).slice(1), ["Läuft", "Dienst starten …"]);
  check("the entries for the desktop are valid", root(`desktop-file-validate ${MENU_ENTRY} ${AUTOSTART}`), { code: 0, out: "", err: "" });
  check("no window of its own accord", windows(), []);
  picture("1-icon");
  // Where the panel draws the icon: its own menu, for the picture.
  anna("xdotool mousemove 600 400; sleep 0.3; xdotool mousemove 1196 16; sleep 0.4; xdotool click 3; sleep 1.5");
  picture("2-menu");
  anna("xdotool key Escape; xdotool mousemove 600 400");

  // ---- the entry in the menu of the applications ----
  launch(MENU_ENTRY);
  check("the menu entry opens Info of the icon that runs", await until(windows, ["MatGate Agent – Info"]), ["MatGate Agent – Info"]);
  check("still one icon", (await until(icons, all => all.length === 1, 8)).length, 1);
  await sleep(700);
  picture("3-info");
  await closeWindows();

  // ---- the restart: systemd and polkit decide ----
  const shell = anna("systemctl restart matgate-agent");
  check("this person may not restart a service", shell.code !== 0, true);
  let running = service();
  click("Dienst neu starten …");
  check("neither may the icon: it says how", await until(windows, ["MatGate Agent"]), ["MatGate Agent"]);
  check("the service was not touched", service(), running);
  await sleep(700);
  picture("4-refused");
  await closeWindows();
  check("the log is an administrator's", anna(`${AGENT} log`).code, 1);
  check("so are the settings", anna("cat /etc/matgate-agent/matgate-agent.json").code, 1);

  fs.writeFileSync(RULE, `polkit.addRule(function (action, subject) {
  if (action.id == "org.freedesktop.systemd1.manage-units" && action.lookup("unit") == "matgate-agent.service" && subject.user == "${PERSON}") { return polkit.Result.YES; }
});
`, { mode: 0o644 });
  await until(() => anna("systemctl try-restart matgate-agent").code, 0);
  running = service();
  const same = icons();
  click("Dienst neu starten …");
  check("the restart from the menu, allowed", (await until(service, pid => pid !== running && pid !== "0")) !== running, true);
  check("then the agent runs again", await until(state, "Läuft"), "Läuft");
  check("its status answers", JSON.parse(anna(`${AGENT} status`).out || "{}").Port, 7600);
  check("the icon stayed", icons(), same);
  check("nothing had to be said", windows(), []);

  // As usual, Matgate is connected: the restart does not wait for that connection.
  const matgate = await connect(7600, JSON.parse(root("cat /etc/matgate-agent/matgate-agent.json").out.replace(/^\uFEFF/, "")).Token);
  await sleep(500);
  running = service();
  const from = Date.now();
  click("Dienst neu starten …");
  await until(service, pid => pid !== running && pid !== "0", 45);
  const seconds = Math.round((Date.now() - from) / 1000);
  check(`the restart while Matgate is connected (${seconds} s)`, seconds < 8, true);
  matgate.destroy();
  check("the agent runs after it", await until(state, "Läuft"), "Läuft");

  // ---- stopped behind its back, started from the menu ----
  root("systemctl stop matgate-agent");
  check("a stopped agent", await until(state, "Gestoppt"), "Gestoppt");
  check("only starting is offered", entries().filter(entry => entry.text.startsWith("Dienst") && entry.enabled).map(entry => entry.text), ["Dienst starten …"]);
  picture("5-stopped");

  // An agent that starts makes its socket and opens it to everybody a moment later: whoever is refused in between goes
  // on looking (the start from the menu below shows it).
  const shown = icons();
  fs.rmSync("/tmp/matgate-agent-status", { force: true });
  const closed = require("net").createServer().listen("/tmp/matgate-agent-status");
  await sleep(200);
  fs.chmodSync("/tmp/matgate-agent-status", 0o600);
  await sleep(6000);
  closed.close();
  check("refused by an agent that starts, the icon stays", icons(), shown);
  click("Dienst starten …");
  check("started from the menu", await until(active, "active"), "active");
  check("and it runs", await until(state, "Läuft"), "Läuft");

  // ---- the restart from the menu of the applications ----
  running = service();
  anna(`${AGENT} tray --restart`);
  check("the restart from the menu entry", (await until(service, pid => pid !== running && pid !== "0")) !== running, true);
  check("shows Info for the state", await until(windows, ["MatGate Agent – Info"]), ["MatGate Agent – Info"]);
  await closeWindows();

  // ---- an agent that MatGate updated had no setup: the service writes the entry ----
  root(`rm -f ${MENU_ENTRY}; systemctl restart matgate-agent`);
  check("the service writes the menu entry", await until(() => fs.existsSync(MENU_ENTRY), true), true);

  // ---- an update ----
  const before = settings();
  const old = icons();
  root(`cp '${PROGRAM}' /tmp/matgate-agent-next && chmod 755 /tmp/matgate-agent-next && touch /tmp/matgate-agent-next`);
  check("an update", setup("/tmp/matgate-agent-next", "--keep-settings").code, 0);
  check("the icon is the new program's", (await until(icons, all => all.length === 1 && all[0] !== old[0], 25)).filter(pid => !old.includes(pid)).length, 1);
  check("runs", await until(state, "Läuft"), "Läuft");
  check("every setting stayed", settings(), before);
  await sleep(4000);
  check("and the icon, too", icons().length, 1);

  // ---- a desktop that shows no icons ----
  anna("pkill -x xfce4-panel");
  await until(() => ask("org.kde.StatusNotifierWatcher", "/StatusNotifierWatcher", "org.freedesktop.DBus.Peer.Ping"), "", 10);
  check("without a notification area nothing ends", [icons().length, active()], [1, "active"]);
  launch(MENU_ENTRY);
  check("Info opens all the same", await until(windows, ["MatGate Agent – Info"]), ["MatGate Agent – Info"]);
  await sleep(700);
  picture("6-no-panel");
  await closeWindows();
  anna("setsid -f xfce4-panel --disable-wm-check >/dev/null 2>&1");
  check("a panel that comes later gets the icon", await until(state, "Läuft", 25), "Läuft");

  // ---- signing in again ----
  root(`pkill -u ${PERSON} -x matgate-agent`);
  await until(icons, []);
  launch(AUTOSTART);
  check("the autostart brings the icon", await until(state, "Läuft", 25), "Läuft");
  check("and no window", windows(), []);

  // ---- no desktop at all ----
  const bare = anna(`${AGENT} tray`, "");
  check("without a display it says so", [bare.code, bare.err], [2, ""]);
  const gone = anna(`${AGENT} tray`, "DISPLAY=:55");
  check("with a display that is gone it says so", [gone.code, gone.err], [2, ""]);
  await closeWindows();

  // ---- without the icon, and with it again ----
  check("set up without the icon", setup("/tmp/matgate-agent-next", "--port 7600 --no-tray").code, 0);
  check("the icon ends", await until(icons, []), []);
  check("no autostart, the menu entry stays", [fs.existsSync(AUTOSTART), fs.existsSync(MENU_ENTRY)], [false, true]);
  check("set up with it", setup("/tmp/matgate-agent-next", "--port 7600").code, 0);
  check("the icon is back", await until(state, "Läuft", 25), "Läuft");

  // ---- removed ----
  check("uninstall", root(`${AGENT} uninstall`).code, 0);
  check("the icon ends with it", await until(icons, []), []);
  const left = () => [MENU_ENTRY, AUTOSTART, "/opt/matgate-agent", "/etc/matgate-agent", "/etc/systemd/system/matgate-agent.service"].filter(file => fs.existsSync(file));
  check("nothing is left", left(), []);

  // ---- removed in the window: it runs from the program that goes meanwhile, and has its last page still to show ----
  check("set up once more", setup("/tmp/matgate-agent-next", "--port 7600").code, 0);
  fs.appendFileSync(RULE, `polkit.addRule(function (action, subject) {
  if (action.id == "org.freedesktop.policykit.exec" && action.lookup("program") == "${AGENT}" && subject.user == "${PERSON}") { return polkit.Result.YES; }
});
`);
  await sleep(1000);
  anna(`rm -f /tmp/removal.txt; setsid -f bash -c "${AGENT} uninstall --gui; echo exit \\$?" >/tmp/removal.txt 2>&1`);
  const removal = () => anna("xdotool search --onlyvisible --name '^MatGate Agent' 2>/dev/null").out.split("\n").filter(Boolean);
  check("the window for removing it", (await until(removal, all => all.length === 1)).length, 1);
  await sleep(1500);
  picture("7-remove");
  anna(`timeout 5 xdotool windowactivate --sync ${removal()[0]} key Return`);
  check("only the settings are left", await until(left, ["/etc/matgate-agent"]), ["/etc/matgate-agent"]);
  await sleep(2000);
  picture("8-removed");
  anna(`timeout 5 xdotool windowactivate --sync ${removal()[0]} key Return`);
  const said = () => fs.existsSync("/tmp/removal.txt") ? fs.readFileSync("/tmp/removal.txt", "utf8").trim() : "";
  check("the window ends in good order", await until(said, "exit 0", 10), "exit 0");
  root("rm -rf /etc/matgate-agent /tmp/removal.txt");

  finish();
})();
