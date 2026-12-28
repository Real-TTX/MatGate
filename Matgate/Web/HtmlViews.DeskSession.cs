using System.Text.Json;
using Matgate.Models;

namespace Matgate.Web;

// A session at a desk: on a wide screen the picture has everything below the one bar at the top (owner 24.12.2026: "the bar
// at the left is too much"), and what belongs to the session stands in that bar.
//
// <html data-desk="1"> says so - set by the shell's script (markSessionInFront) while a session is in front, from 901 px
// on, and never on a phone, in a focused view or in a popped-out window. Then the bar has, after the tabs:
//   the state     dot and latency; a press shows the connection's numbers
//   .desk-tools   the tools most used (clipboard, keys, display, files, sound), the others with their names behind "...";
//                 who sorted the tools gets them in that order, as many as there is room for
//   .desk-monitors the machine's monitors, only with several
//   .desk-row     full screen, max view, disconnect
//   right area    one at a time: display, clipboard, files, connection, keys
//   data-bar-at   "beside" (the default: the picture starts below the bar) or "over" (it has the whole window, the bar lies
//                 on it half transparent); kept per device. A terminal is always "beside".
//   data-desk-fold="1"   the max view: the picture has the whole window, a capsule lies on it - the name of the session, its
//                 latency and frames; with the pointer on it the tools as well, and the way to the other sessions
// Nothing here is a second toolbar: the buttons are the session toolbar's own (#connection-tab-actions), set into their
// places by arrangeDeskActions, and the areas are the dialogs there were before, docked at the right (syncDeskPanels keeps
// them to one). The right area never takes room from the picture - that would change the machine's resolution each time.
public sealed partial class HtmlViews
{
    // In the max view there are no tabs: the name of the session in front, and behind it the others.
    private static string DeskSwitch(HttpContext context)
    {
        var label = Language(context) == "de" ? "Sitzung wechseln" : "Switch the session";
        return $"""<button id="desk-switch" type="button" class="desk-switch" aria-haspopup="menu" aria-label="{A(label)}" title="{A(label)}"><span data-desk-name></span>{Icon("chevron-down")}</button>""";
    }

    // The two areas there was no dialog for before: the files and the keys.
    private static string DeskPanels(HttpContext context)
    {
        var de = Language(context) == "de";
        var close = A(T(context, "Close"));
        return $$"""
            <section id="desk-files" class="desk-panel" aria-labelledby="desk-files-title" hidden>
                <div class="dialog-head"><h2 id="desk-files-title">{{(de ? "Dateien" : "Files")}}</h2><button type="button" class="dialog-x" data-desk-close aria-label="{{close}}" title="{{close}}">&times;</button></div>
                <div class="dialog-body">
                    <button type="button" class="send-files-drop" data-desk-drop>
                        {{Icon("upload")}}
                        <strong>{{(de ? "Dateien hierher ziehen" : "Drop files here")}}</strong>
                        <small>{{(de ? "oder klicken, um sie auszuwählen" : "or click to pick them")}}</small>
                    </button>
                    <input type="file" data-desk-file multiple hidden>
                    <div data-desk-remote hidden><h3 class="resolution-heading">{{(de ? "Am PC kopiert" : "Copied on the machine")}}</h3><ul class="desk-list"></ul></div>
                    <div data-desk-sent hidden><h3 class="resolution-heading">{{(de ? "Zuletzt gesendet" : "Sent last")}}</h3><ul class="desk-list"></ul></div>
                </div>
            </section>
            <section id="desk-keys" class="desk-panel" aria-labelledby="desk-keys-title" hidden>
                <div class="dialog-head"><h2 id="desk-keys-title">{{(de ? "Tasten" : "Keys")}}</h2><button type="button" class="dialog-x" data-desk-close aria-label="{{close}}" title="{{close}}">&times;</button></div>
                <div class="dialog-body" data-desk-keys></div>
            </section>
            """;
    }

    private static string DeskTextJson(HttpContext context)
    {
        var de = Language(context) == "de";
        return JsonSerializer.Serialize(new
        {
            keys = de ? "Tasten" : "Keys",
            files = de ? "Dateien" : "Files",
            connection = de ? "Verbindung" : "Connection",
            fold = de ? "Max-Ansicht" : "Max view",
            unfold = de ? "Leiste wieder zeigen" : "Show the bar again",
            newConnection = T(context, "New connection"),
            tools = de ? "Werkzeuge der Sitzung" : "Tools of the session",
            view = de ? "Ansicht" : "View",
            monitors = de ? "Monitore" : "Monitors",
            monitorsAll = de ? "Alle" : "All",
            monitor = de ? "Monitor" : "Monitor",
            zoomOut = de ? "Kleiner" : "Smaller",
            zoomIn = de ? "Größer" : "Larger",
            zoom = de ? "Skalierung" : "Scale",
            letters = de ? "Schriftgröße" : "Letter size",
            fixedSize = de ? "Fest" : "Fixed",
            ownSize = "1:1",
            fit = de ? "An Fenster anpassen" : "Fit to window",
            bar = de ? "Leiste" : "Bar",
            beside = de ? "Oberhalb" : "Above the picture",
            over = de ? "Auf dem Bild" : "On the picture",
            reconnect = de ? "Neu verbinden" : "Reconnect",
            fromPc = de ? "Vom PC" : "From the machine",
            fromHere = de ? "Von hier" : "From here",
            copy = de ? "Hierher kopieren" : "Copy to this device",
            copied = de ? "Kopiert" : "Copied",
            again = de ? "Noch einmal einfügen" : "Paste again",
            clear = de ? "Liste leeren" : "Clear the list",
            clearHint = de ? "Die Liste gibt es nur in diesem Tab, sie wird nirgends gespeichert." : "The list is in this tab only, it is stored nowhere.",
            fresh = de ? "neu vom PC" : "new from the machine",
            sending = de ? "wird gesendet" : "sending",
            done = de ? "gesendet" : "sent",
            failed = de ? "nicht angekommen" : "did not arrive",
            download = de ? "Herunterladen" : "Download",
            folder = de ? "Ordner" : "Folder",
            closePanel = T(context, "Close"),
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private static string DeskIconJson() => JsonSerializer.Serialize(new
    {
        keys = Icon("keycap"),
        connection = Icon("activity"),
        fold = Icon("chevron-up"),
        fit = Icon("fit"),
        check = Icon("check"),
        download = Icon("download"),
    }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    // The keys of the area "Keys", as each kind of session takes them (KeyBar has the one translation): the user's own
    // key bar first, when they made one.
    internal static string DeskKeysJson(MatgateUser user, bool de)
    {
        static KeyBarButton Press(params string[] keys) => new() { Id = "desk-" + string.Join("-", keys).ToLowerInvariant(), Keys = [.. keys] };
        static KeyBarButton Hold(string key) => new() { Id = "desk-hold-" + key.ToLowerInvariant(), Keys = [key], Sticky = true };

        var functionKeys = Enumerable.Range(1, 12).Select(number => Press("F" + number)).ToArray();
        KeyBarButton[] own = user.KeyBar is null ? [] : [.. KeyBar.For(user)];
        var holdTitle = de ? "Halten bis zur nächsten Taste" : "Hold for the next key";
        var keysTitle = de ? "Tasten" : "Keys";
        var shortcutsTitle = de ? "Kürzel" : "Shortcuts";
        var functionTitle = de ? "Funktionstasten" : "Function keys";
        var ownTitle = de ? "Meine Tasten" : "My keys";

        (string Title, KeyBarButton[] Buttons)[] screen =
        [
            (ownTitle, own),
            (holdTitle, [Hold("Ctrl"), Hold("Alt"), Hold("Shift"), Hold("Win")]),
            (keysTitle, [Press("Esc"), Press("Tab"), Press("Win"), Press("Insert"), Press("Delete"), Press("PrintScreen"), Press("Home"), Press("End"), Press("Menu"), Press("PageUp"), Press("PageDown"), Press("Enter")]),
            (shortcutsTitle, [Press("Ctrl", "Alt", "Delete"), Press("Alt", "Tab"), Press("Alt", "F4"), Press("Win", "D"), Press("Win", "E"), Press("Win", "R"), Press("Win", "L"), Press("Ctrl", "Shift", "Esc"), Press("Ctrl", "C"), Press("Ctrl", "V")]),
            (functionTitle, functionKeys),
        ];
        (string Title, KeyBarButton[] Buttons)[] terminal =
        [
            (ownTitle, own),
            (holdTitle, [Hold("Ctrl"), Hold("Alt"), Hold("Shift")]),
            (keysTitle, [Press("Esc"), Press("Tab"), Press("Shift", "Tab"), Press("Up"), Press("Down"), Press("Enter"), Press("Left"), Press("Right"), Press("Delete"), Press("Home"), Press("End"), Press("Insert"), Press("PageUp"), Press("PageDown")]),
            (shortcutsTitle, [Press("Ctrl", "C"), Press("Ctrl", "D"), Press("Ctrl", "Z"), Press("Ctrl", "L"), Press("Ctrl", "R"), Press("Ctrl", "U"), Press("Ctrl", "A"), Press("Ctrl", "E"), Press("Ctrl", "W")]),
            (functionTitle, functionKeys),
        ];
        return JsonSerializer.Serialize(new
        {
            screen = screen.Select(group => new { group.Title, Buttons = KeyBar.ForScreen(group.Buttons, de) }).Where(group => group.Buttons.Count > 0),
            terminal = terminal.Select(group => new { group.Title, Buttons = KeyBar.ForTerminal(group.Buttons, de) }).Where(group => group.Buttons.Count > 0),
            // A Guacamole session takes whole presses only: nothing is held there.
            guacamole = screen.Select(group => new { group.Title, Buttons = KeyBar.ForGuacamole(group.Buttons.Where(button => !button.Sticky && button.Scope != KeyBar.ScopeTerminal), de) }).Where(group => group.Buttons.Count > 0),
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    // Part of the shell's script (one closure with the tabs, the toolbar and the dialogs). Only functions and vars: the
    // toolbar is built before this part has run.
    private static string DeskSessionScript() => """
                // ---- A session at a desk (HtmlViews.DeskSession.cs) ---------------------------------------------
                var deskPanel = '';      // the area that is open: display, clipboard, files, connection, keys
                var deskTab = '';        // the tab it belongs to
                var deskClipSeen = null; // tab -> what of the machine's clipboard one has seen
                var deskDisplayShown = '';
                var deskResizeTimer = 0;

                function deskOn() {
                    return document.documentElement.dataset.desk === '1';
                }

                function deskAllowed() {
                    const root = document.documentElement;
                    return window.matchMedia('(min-width: 901px)').matches && !phoneBar() && !isPoppedWindow
                        && root.dataset.shellLayout === '1'
                        && !root.hasAttribute('data-viewer') && root.dataset.embedded !== '1';
                }

                function deskStored(key) {
                    try {
                        return localStorage.getItem('matgate.desk.' + key) || '';
                    }
                    catch {
                        return '';
                    }
                }

                function storeDesk(key, value) {
                    try {
                        localStorage.setItem('matgate.desk.' + key, value);
                    }
                    catch {
                        // No storage: it stays as it is.
                    }
                }

                function deskBeside() {
                    return deskStored('bar') !== 'over';
                }

                // On or off, before the toolbar is built: its buttons go into the cards or into the row.
                function setDesk(on) {
                    const root = document.documentElement;
                    if (deskOn() !== on) {
                        if (on) {
                            root.dataset.desk = '1';
                        }
                        else {
                            closeDeskPanels();
                            delete root.dataset.desk;
                            delete root.dataset.deskPanel;
                        }
                        placeStatusBar();
                        scheduleResize();
                    }
                    const folded = on && deskStored('fold') === '1';
                    if ((root.dataset.deskFold === '1') !== folded) {
                        if (folded) {
                            root.dataset.deskFold = '1';
                        }
                        else {
                            delete root.dataset.deskFold;
                        }
                        scheduleResize();
                    }
                    // Another session in front: the open area is about that one now.
                    const tab = on ? String(activeTabId || activeShellTabId || '') : '';
                    if (deskTab !== tab) {
                        deskTab = tab;
                        if (on && deskPanel) {
                            window.setTimeout(reopenDeskPanel, 0);
                        }
                    }
                }

                // The page of the session in front (a screen or a terminal of MatGate's own), and the Guacamole tab.
                function deskSession() {
                    const tab = tabs.get(activeTabId) || null;
                    const shellTab = tab ? null : shellTabs.get(activeShellTabId) || null;
                    const screen = shellTab ? agentScreenOf(shellTab) : null;
                    const terminal = shellTab && !screen ? sshTerminalOf(shellTab) : null;
                    return { tab, shellTab, screen, terminal, api: ((screen || terminal || {}).api) || null };
                }

                function deskPanelButton(name, icon, label) {
                    const button = createTabActionButton(icon, label, () => toggleDeskPanel(name), '', true);
                    button.dataset.deskPanel = name;
                    return button;
                }

                // What a session has at a desk besides the toolbar's own buttons.
                function addDeskActions() {
                    if (!deskOn()) {
                        return;
                    }
                    const { tab, screen, terminal, api } = deskSession();
                    const keepKeyboard = button => {
                        button.addEventListener('mousedown', event => event.preventDefault());
                        return button;
                    };
                    const target = clipTarget();
                    if (target) {
                        addTabAction('paste', keepKeyboard(createTabActionButton(actionIcons.paste, uiText.pasteNow, () => pasteNow(), '', true)));
                    }
                    addTabAction('keys', keepKeyboard(deskPanelButton('keys', deskIcons.keys, deskText.keys)));
                    if (target && target.pasteFiles) {
                        addTabAction('files', deskPanelButton('files', actionIcons.folder, deskText.files));
                    }
                    addTabAction('connection', deskPanelButton('connection', deskIcons.connection, deskText.connection));

                    const state = api && api.state ? api.state() : {};
                    const zoomButton = (key, icon, label, run) => addTabAction(key, keepKeyboard(createTabActionButton(icon, label, run, '', true)));
                    if (screen && api) {
                        const free = state.resizable !== false && typeof api.setScale === 'function';
                        const fits = state.resolution === 'auto';
                        if (free) {
                            const now = fits ? state.scale || 100 : 100;
                            zoomButton('zoomOut', actionIcons.zoomOut, deskText.zoomOut, () => deskScale(Math.ceil(now / 25) * 25 - 25));
                            zoomButton('zoomIn', actionIcons.zoomIn, deskText.zoomIn, () => deskScale(Math.floor(now / 25) * 25 + 25));
                            const value = deskPanelButton('display', '', `${deskText.zoom}: ${fits ? now + ' %' : state.resolutionLabel || ''}`);
                            value.classList.add('desk-zoom-value');
                            value.textContent = fits ? now + ' %' : state.resolution === 'native' ? deskText.ownSize : deskText.fixedSize;
                            addTabAction('zoomValue', value);
                        }
                        const fit = createTabActionButton(deskIcons.fit, deskText.fit, () => {
                            const page = deskSession().api;
                            if (page && free) {
                                page.setScale(100);
                            }
                            else if (page) {
                                page.setResolution('auto');
                            }
                        }, '', true);
                        addTabAction('fit', keepKeyboard(fit));
                    }
                    else if (terminal && api && typeof api.setFontSize === 'function') {
                        const now = api.fontSize();
                        zoomButton('zoomOut', actionIcons.zoomOut, deskText.zoomOut, () => deskSession().api?.setFontSize(now - 1));
                        zoomButton('zoomIn', actionIcons.zoomIn, deskText.zoomIn, () => deskSession().api?.setFontSize(now + 1));
                        const value = document.createElement('span');
                        value.className = 'desk-zoom-value';
                        value.title = `${deskText.letters}: ${now}`;
                        value.textContent = String(now);
                        addTabAction('zoomValue', value);
                    }

                    const folded = document.documentElement.dataset.deskFold === '1';
                    const fold = createTabActionButton(deskIcons.fold, folded ? deskText.unfold : deskText.fold, () => {
                        storeDesk('fold', folded ? '0' : '1');
                        closeDeskPanels();
                        updateTabActions();
                    }, '', true);
                    fold.setAttribute('aria-expanded', folded ? 'false' : 'true');
                    addTabAction('fold', keepKeyboard(fold));
                }

                function deskScale(percent) {
                    const api = deskSession().api;
                    if (api) {
                        api.setScale(Math.max(25, Math.min(300, percent)));
                    }
                }

                // The toolbar's buttons into their places in the bar. They stay inside #connection-tab-actions, which is no box of
                // its own then: the order the user chose and what they hid apply here as they do to any other row.
                // menuOpen: the "..." menu was open - the session says something at any time, and that must not close it.
                function arrangeDeskActions(container, menuOpen) {
                    if (!deskOn()) {
                        return false;
                    }
                    const card = (name, label) => {
                        const box = document.createElement('div');
                        box.className = name;
                        if (label) {
                            box.setAttribute('role', 'group');
                            box.setAttribute('aria-label', label);
                        }
                        return box;
                    };
                    const atEnd = ['fullscreen', 'fold', 'disconnect'];
                    const inView = ['zoomOut', 'zoomValue', 'zoomIn', 'fit'];
                    // In the bar: what the user sorted to the front, as far as there is room - without an order of their own the
                    // few that are used all the time. On a touch screen the keyboard is one of them: nothing is typed without it.
                    const own = Array.isArray(sessionPrefs.actionOrder) && sessionPrefs.actionOrder.length > 0;
                    const inBar = ['clipboard', 'keys', 'resolution', 'files', 'sound'].concat(isTouchDevice ? ['keyboard'] : []);
                    const inMenu = ['paste', 'cad', 'windows', 'upload', 'fileArea', 'copyUrl', 'mic', 'gamepad', 'pointer', 'rightClick', 'keyboard', 'osk', 'agent-overview', 'connection', 'autoResize', 'popOut'];
                    const tools = card('desk-tools', deskText.tools);
                    const view = card('desk-view', deskText.zoom);
                    const row = card('desk-row');
                    const rest = [];
                    Array.from(container.children).forEach(button => {
                        const key = button.dataset.action || '';
                        if (atEnd.indexOf(key) >= 0) {
                            row.appendChild(button);
                        }
                        else if (inView.indexOf(key) >= 0) {
                            view.appendChild(button);
                        }
                        else if (own ? key !== 'connection' : inBar.indexOf(key) >= 0) {
                            tools.appendChild(button);
                        }
                        else {
                            rest.push(button);
                        }
                    });
                    const sorted = (buttons, order) => buttons.sort((a, b) => {
                        const rank = button => (order.indexOf(button.dataset.action) + 1 || order.length + 1);
                        return rank(a) - rank(b);
                    });
                    sorted(Array.from(row.children), atEnd).forEach(button => row.appendChild(button));
                    sorted(Array.from(view.children), inView).forEach(button => view.appendChild(button));
                    if (!own) {
                        sorted(Array.from(tools.children), inBar).forEach(button => tools.appendChild(button));
                    }

                    // The display and the clipboard have buttons of the toolbar's: here they open and close their area.
                    [['resolution', 'display'], ['clipboard', 'clipboard']].forEach(([key, name]) => {
                        const button = tools.querySelector(`[data-action="${key}"]`);
                        if (!button) {
                            return;
                        }
                        button.classList.remove('active');
                        button.dataset.deskPanel = name;
                        button.addEventListener('click', event => {
                            event.stopImmediatePropagation();
                            toggleDeskPanel(name);
                        }, true);
                    });
                    const clipboard = tools.querySelector('[data-action="clipboard"]');
                    if (clipboard) {
                        const badge = document.createElement('span');
                        badge.className = 'desk-badge';
                        badge.hidden = true;
                        clipboard.appendChild(badge);
                    }

                    container.replaceChildren(tools, ...[deskMonitors(card)].filter(Boolean), row);
                    deskMenu(tools, sorted(rest, inMenu), view, menuOpen);
                    fitDeskTools(tools);
                    markDeskButtons();
                    updateDeskBadge();
                    refreshDeskPanel();
                    return true;
                }

                function deskMonitors(card) {
                    const { screen, api } = deskSession();
                    const list = screen && api ? api.state().monitors || [] : [];
                    if (list.length < 2) {
                        return null;
                    }
                    const box = card('desk-monitors', deskText.monitors);
                    list.forEach((item, index) => {
                        // "-2": all monitors in one picture.
                        const all = item.value === '-2';
                        const button = createTabActionButton('', all ? item.label : `${deskText.monitor} ${item.label}`, () => deskSession().api?.setMonitor(item.value), item.active ? 'active' : '', true);
                        button.textContent = all ? deskText.monitorsAll : String(index + 1);
                        button.dataset.monitor = item.value;
                        button.setAttribute('aria-pressed', item.active ? 'true' : 'false');
                        button.addEventListener('mousedown', event => event.preventDefault());
                        box.appendChild(button);
                    });
                    return box;
                }

                // The "..." at the end of the tools: the others, with their names, and the zoom as one line.
                function deskMenu(tools, buttons, view, menuOpen) {
                    const panel = document.createElement('div');
                    panel.className = 'tab-action-more-panel tab-action-overflow-panel desk-menu';
                    buttons.forEach(button => moveActionToPanel(button, panel));
                    if (view.children.length) {
                        const line = document.createElement('div');
                        line.className = 'desk-menu-zoom';
                        const label = document.createElement('span');
                        label.textContent = document.documentElement.dataset.session === 'terminal' ? deskText.letters : deskText.zoom;
                        line.append(label, view);
                        panel.appendChild(line);
                    }
                    // The zoom is pressed more than once: it leaves the menu open, everything else closes it.
                    const stays = event => event.target instanceof Element && !!event.target.closest('.desk-view') && !event.target.closest('[data-desk-panel]');
                    panel.addEventListener('click', event => { panel.matgateUsed = !stays(event); }, true);
                    panel.addEventListener('click', event => {
                        if (!stays(event)) {
                            panel.style.display = 'none';
                        }
                    });
                    const trigger = createTabActionButton(actionIcons.more || '&#8943;', uiText.moreActions || 'More actions', () => {
                        if (panel.style.display === 'flex') {
                            panel.style.display = 'none';
                            return;
                        }
                        panel.matgateUsed = false;
                        showOverflowPanel(trigger, panel);
                    }, 'tab-action-more-trigger', true);
                    trigger.addEventListener('mousedown', event => event.preventDefault());
                    trigger.setAttribute('aria-haspopup', 'true');
                    trigger.setAttribute('aria-expanded', 'false');
                    // Whoever closes the menu only hides it.
                    new MutationObserver(() => trigger.setAttribute('aria-expanded', panel.style.display === 'flex' ? 'true' : 'false')).observe(panel, { attributes: true, attributeFilter: ['style'] });
                    tools.appendChild(trigger);
                    tools.matgateMenu = panel;
                    document.body.appendChild(panel);
                    if (menuOpen) {
                        showOverflowPanel(trigger, panel);
                    }
                }

                // The open tabs come first: where they would have to share too little, the last tools go into the menu. At least the
                // first three stay. In the max view there are no tabs, there every tool has room.
                function fitDeskTools(tools) {
                    const bar = document.querySelector('.shell-page-row');
                    const panel = tools.matgateMenu;
                    if (!panel || !bar || document.documentElement.dataset.deskFold === '1' || !tabsRoot || !tabsRoot.clientWidth) {
                        return;
                    }
                    const wanted = Math.min(openTabCount() * 140, bar.clientWidth * .55);
                    for (let guard = 0; guard < 40 && tools.children.length > 4 && (bar.scrollWidth > bar.clientWidth + 1 || tabsRoot.clientWidth < wanted - 1); guard++) {
                        const last = tools.children[tools.children.length - 2];
                        moveActionToPanel(last, panel);
                        panel.prepend(last);
                    }
                }

                function openTabCount() {
                    return tabsRoot ? tabsRoot.querySelectorAll('.session-tab:not([data-tab-kind="add"])').length : 0;
                }

                // Home, Connections and Files by their names, or as icons where the tabs need the room. By the number of the tabs and as
                // if a session was in front, not by what is there now: from Home to a session and back no tab may move.
                function fitBarWords() {
                    const links = document.querySelector('.shell-nav-links');
                    if (!links) {
                        return;
                    }
                    const words = Array.from(links.querySelectorAll('.mat-nav__item > span')).reduce((sum, word) => sum + word.scrollWidth + 10, 0);
                    document.documentElement.toggleAttribute('data-nav-icons', 190 + words + openTabCount() * 150 + 500 > window.innerWidth);
                }

                // ---- the max view: the name of the session on the capsule, and the way to the others
                function showDeskSwitch() {
                    const name = document.querySelector('#desk-switch [data-desk-name]');
                    const tab = tabsRoot ? tabsRoot.querySelector('.session-tab.active:not([data-tab-kind="add"])') : null;
                    if (name) {
                        name.textContent = tab ? deskTabName(tab) : '';
                    }
                }

                function deskTabName(tab) {
                    return ((tab.querySelector('.session-tab-title > span:last-child') || tab.querySelector('.session-tab-title') || {}).textContent || '').trim();
                }

                function openDeskSwitch(button) {
                    const items = Array.from(tabsRoot.querySelectorAll('.session-tab:not([data-tab-kind="add"])')).map(tab => ({
                        label: deskTabName(tab),
                        iconHtml: (tab.querySelector('.session-tab-title .icon, .session-tab-title svg') || { outerHTML: '' }).outerHTML,
                        active: tab.classList.contains('active'),
                        onSelect: () => tab.querySelector('.session-tab-main').click()
                    }));
                    items.push({ separator: true });
                    items.push({ label: 'Home', iconHtml: (document.querySelector('[data-nav-home] .icon') || { outerHTML: '' }).outerHTML, onSelect: () => activateNewConnectionTab() });
                    items.push({ label: deskText.newConnection, iconHtml: (document.querySelector('#tab-plus .icon') || { outerHTML: '' }).outerHTML, onSelect: () => window.setTimeout(() => openBarAsk(button), 0) });
                    const box = button.getBoundingClientRect();
                    window.MatgateOpenMenu({ trigger: button, at: { x: box.left, y: box.bottom + 8 }, title: button.title, items });
                }

                // ---- the area at the right
                function deskPanelParts() {
                    const box = id => document.getElementById(id);
                    return {
                        display: { box: resolutionDialog, open: openDeskDisplay, close: closeResolutionDialog },
                        clipboard: { box: clipPanel, open: openClipPanel, close: closeClipPanel },
                        files: { box: box('desk-files'), open: openDeskFiles, close: () => { box('desk-files').hidden = true; } },
                        connection: { box: box('status-metrics-panel'), open: openStatusPanel, close: closeStatusPanel },
                        keys: { box: box('desk-keys'), open: openDeskKeys, close: () => { box('desk-keys').hidden = true; } },
                    };
                }

                // One area at a time, whatever opened it: the newest one stays.
                function syncDeskPanels() {
                    if (!deskOn()) {
                        deskPanel = '';
                        return;
                    }
                    const parts = deskPanelParts();
                    const open = Object.keys(parts).filter(name => parts[name].box && !parts[name].box.hidden && !parts[name].box.classList.contains('hidden'));
                    const next = open.find(name => name !== deskPanel) || open[0] || '';
                    open.filter(name => name !== next).forEach(name => parts[name].close());
                    if (deskPanel === next) {
                        return;
                    }
                    deskPanel = next;
                    if (next) {
                        document.documentElement.dataset.deskPanel = next;
                    }
                    else {
                        delete document.documentElement.dataset.deskPanel;
                    }
                    markDeskButtons();
                }

                function markDeskButtons() {
                    document.querySelectorAll('button[data-desk-panel]').forEach(button => {
                        const on = button.dataset.deskPanel === deskPanel;
                        button.setAttribute('aria-expanded', on ? 'true' : 'false');
                        button.classList.toggle('active', on && !button.classList.contains('desk-zoom-value'));
                    });
                }

                function openDeskPanel(name) {
                    deskPanelParts()[name].open();
                    syncDeskPanels();
                }

                function toggleDeskPanel(name) {
                    if (deskPanel !== name) {
                        openDeskPanel(name);
                        return;
                    }
                    closeDeskPanels();
                    clipTarget()?.focus();
                }

                function closeDeskPanels() {
                    if (deskPanel) {
                        deskPanelParts()[deskPanel].close();
                        syncDeskPanels();
                    }
                }

                // Another tab came to the front while an area was open.
                function reopenDeskPanel() {
                    const name = deskPanel;
                    if (!name || !deskOn()) {
                        return;
                    }
                    const { tab, screen } = deskSession();
                    const target = clipTarget();
                    const has = { display: !!(screen || (tab && supportsResolution(tab.protocol))), clipboard: !!target, files: !!(target && target.pasteFiles), connection: true, keys: true };
                    deskPanelParts()[name].close();
                    deskDisplayShown = '';
                    if (has[name]) {
                        openDeskPanel(name);
                    }
                    else {
                        syncDeskPanels();
                    }
                }

                // The session said that something changed: the open area shows it - but not under a press on it.
                function refreshDeskPanel() {
                    if (deskPanel === 'display') {
                        refreshDeskDisplay();
                    }
                    else if (deskPanel === 'clipboard') {
                        renderDeskClips();
                    }
                    else if (deskPanel === 'files') {
                        renderDeskFiles();
                    }
                }

                // A box filled anew keeps the keyboard where it was in it.
                function keepDeskFocus(box, render) {
                    const items = () => Array.from(box.querySelectorAll('button, input, a[href], textarea, select')).filter(item => !item.hidden);
                    const at = items().indexOf(document.activeElement);
                    const top = (box.querySelector('.dialog-body') || box).scrollTop;
                    render();
                    (box.querySelector('.dialog-body') || box).scrollTop = top;
                    if (at >= 0) {
                        items()[at]?.focus({ preventScroll: true });
                    }
                }

                // ---- display: the dialog there is, and where the bars stand
                function deskDisplayState() {
                    const { screen, tab } = deskSession();
                    const state = screen && screen.api ? screen.api.state() : null;
                    return state
                        ? JSON.stringify([deskTab, state.resolution, state.scale, state.resizable, state.perf, state.perfAt, state.perfSize, state.keyboardResize, state.resolutionOptions, state.monitors, state.qualities, deskBeside()])
                        : JSON.stringify([deskTab, tab && tab.displayRes, tab && tab.autoResize, deskBeside()]);
                }

                function openDeskDisplay() {
                    deskDisplayShown = deskDisplayState();
                    openResolutionDialog();
                }

                function refreshDeskDisplay() {
                    if (deskPanel !== 'display' || !resolutionDialog || resolutionDialog.matches(':active') || deskDisplayState() === deskDisplayShown) {
                        return;
                    }
                    const sizes = resolutionDialog.querySelector('[data-fixed-sizes]');
                    const listed = !!sizes && sizes.getAttribute('aria-expanded') === 'true';
                    keepDeskFocus(resolutionDialog, openDeskDisplay);
                    const now = resolutionDialog.querySelector('[data-fixed-sizes]');
                    if (listed && now && now.getAttribute('aria-expanded') !== 'true') {
                        now.click();
                    }
                }

                // Something was chosen in the display dialog. At a desk it stays open and shows the choice.
                function resolutionChosen(then) {
                    if (deskOn()) {
                        window.setTimeout(refreshDeskDisplay, 0);
                        return;
                    }
                    closeResolutionDialog();
                    if (then) {
                        then();
                    }
                }

                function addDeskPlacement(box) {
                    if (!deskOn() || !box || document.documentElement.dataset.session !== 'screen') {
                        return;
                    }
                    const beside = deskBeside();
                    const choice = (label, value, active) => {
                        const button = document.createElement('button');
                        button.type = 'button';
                        button.className = active ? 'active' : '';
                        button.dataset.deskBar = value;
                        button.setAttribute('aria-pressed', active ? 'true' : 'false');
                        button.textContent = label;
                        button.addEventListener('click', () => {
                            storeDesk('bar', value);
                            updateTabActions();
                            resolutionChosen();
                        });
                        return button;
                    };
                    box.append(resolutionHeading(deskText.bar), resolutionChoices([choice(deskText.beside, 'beside', beside), choice(deskText.over, 'over', !beside)]));
                }

                // ---- keys
                function openDeskKeys() {
                    const box = document.getElementById('desk-keys');
                    const body = box.querySelector('[data-desk-keys]');
                    const { tab, terminal } = deskSession();
                    const groups = deskKeys[tab ? 'guacamole' : terminal ? 'terminal' : 'screen'] || [];
                    body.replaceChildren(...groups.map(group => {
                        const part = document.createElement('div');
                        const grid = document.createElement('div');
                        grid.className = 'desk-keys-grid';
                        grid.toggleAttribute('data-hold', group.buttons.length > 0 && group.buttons.every(key => key.sticky));
                        part.append(resolutionHeading(group.title), grid);
                        group.buttons.forEach(key => {
                            const item = document.createElement('button');
                            item.type = 'button';
                            item.textContent = key.label;
                            item.title = key.title;
                            item.dataset.key = key.id;
                            item.setAttribute('aria-label', key.title);
                            if (key.sticky) {
                                item.setAttribute('aria-pressed', 'false');
                            }
                            // The keyboard stays with the session: a held Ctrl counts for what is typed next.
                            item.addEventListener('mousedown', event => event.preventDefault());
                            item.addEventListener('click', () => {
                                const now = deskSession();
                                if (now.tab) {
                                    sendSessionCombo(now.tab, key.syms);
                                }
                                else if (now.api && typeof now.api.pressKey === 'function') {
                                    now.api.pressKey(key, item);
                                }
                            });
                            grid.appendChild(item);
                        });
                        return part;
                    }));
                    box.hidden = false;
                }

                // ---- files
                function sendDeskFiles(files) {
                    const list = Array.from(files || []);
                    if (!list.length) {
                        return;
                    }
                    const { tab } = deskSession();
                    if (tab) {
                        askForTargetFolder(tab, list);
                        return;
                    }
                    clipTarget()?.pasteFiles?.(list);
                }

                function openDeskFiles() {
                    document.getElementById('desk-files').hidden = false;
                    renderDeskFiles();
                }

                function deskListRow(name, title) {
                    const row = document.createElement('li');
                    const text = document.createElement('span');
                    text.className = 'desk-list-name';
                    text.textContent = name;
                    text.title = title || name;
                    row.appendChild(text);
                    return row;
                }

                function deskListButton(icon, label, run) {
                    const button = document.createElement('button');
                    button.type = 'button';
                    button.className = 'desk-list-button';
                    button.title = label;
                    button.setAttribute('aria-label', label);
                    button.innerHTML = icon;
                    button.addEventListener('mousedown', event => event.preventDefault());
                    button.addEventListener('click', run);
                    return button;
                }

                function deskRemoteRow(file) {
                    const row = deskListRow(file.name);
                    const size = document.createElement('small');
                    size.textContent = file.url ? clipSize(file.size) : deskText.folder;
                    row.appendChild(size);
                    if (file.url) {
                        const link = document.createElement('a');
                        link.className = 'desk-list-button';
                        link.href = file.url;
                        link.download = file.name.split('/').pop();
                        link.title = deskText.download;
                        link.setAttribute('aria-label', `${deskText.download}: ${file.name}`);
                        link.innerHTML = deskIcons.download;
                        row.appendChild(link);
                    }
                    return row;
                }

                function renderDeskFiles() {
                    const box = document.getElementById('desk-files');
                    if (!box || box.hidden || box.matches(':active')) {
                        return;
                    }
                    const { api } = deskSession();
                    const target = clipTarget();
                    keepDeskFocus(box, () => {
                        const fill = (selector, rows) => {
                            const part = box.querySelector(selector);
                            part.hidden = !rows.length;
                            part.querySelector('ul').replaceChildren(...rows);
                        };
                        fill('[data-desk-remote]', (target && target.remoteFiles ? target.remoteFiles() : []).map(deskRemoteRow));
                        fill('[data-desk-sent]', (api && typeof api.transfers === 'function' ? api.transfers() : []).map(file => {
                            const row = deskListRow(file.name, `${file.name} · ${clipSize(file.size)}`);
                            row.dataset.state = file.state;
                            const state = document.createElement('small');
                            const percent = file.size ? Math.min(99, Math.floor(file.sent / file.size * 100)) : 0;
                            state.textContent = file.state === 'done' ? deskText.done : file.state === 'failed' ? deskText.failed : percent ? percent + ' %' : deskText.sending;
                            row.appendChild(state);
                            if (file.state === 'sending') {
                                row.style.setProperty('--done', percent + '%');
                            }
                            return row;
                        }));
                    });
                }
                window.MatgateTransfersChanged = () => {
                    if (deskPanel === 'files') {
                        renderDeskFiles();
                    }
                };

                // ---- the clipboard: what went over it in this session, in the clipboard panel
                function deskClips() {
                    const { screen, api } = deskSession();
                    return screen && api && typeof api.clipHistory === 'function' ? api.clipHistory() : [];
                }

                function clipMark(found) {
                    return found && found.image ? 'image ' + found.image.blob.size : found && found.text ? 'text ' + found.text : '';
                }

                // Something new was copied on this device while the area is open: it shows it - but never over a text
                // someone is writing in it.
                function refreshDeskClip(found) {
                    const field = clipPanel ? clipPanel.querySelector('[data-clip-text]') : null;
                    if (deskOn() && deskPanel === 'clipboard' && field && field.value === clipPanel.filledText && clipMark(found) !== clipPanel.shownClip) {
                        openClipPanel(true);
                    }
                }

                function deskFilesMark() {
                    const target = clipTarget();
                    return target && target.remoteFiles ? target.remoteFiles().map(file => file.url || file.name).join('|') : '';
                }

                function renderDeskClips() {
                    const box = clipPanel ? clipPanel.querySelector('[data-clip-history]') : null;
                    if (!box) {
                        return;
                    }
                    const items = deskOn() ? deskClips() : [];
                    box.hidden = !items.length;
                    if (deskOn() && deskPanel === 'clipboard') {
                        deskClipSeen = deskClipSeen || new Map();
                        deskClipSeen.set(deskTab, { clip: Math.max(0, ...items.map(item => item.id)), files: deskFilesMark() });
                        updateDeskBadge();
                    }
                    const mark = items.map(item => item.id).join(',');
                    if (box.dataset.shown === deskTab + ':' + mark || box.matches(':active')) {
                        return;
                    }
                    box.dataset.shown = deskTab + ':' + mark;
                    const part = (title, from, icon, label, run) => {
                        const mine = items.filter(item => item.from === from);
                        if (!mine.length) {
                            return [];
                        }
                        const list = document.createElement('ul');
                        list.className = 'desk-list';
                        list.dataset.clipFrom = from;
                        list.append(...mine.map(item => {
                            const row = deskListRow(item.text.trim().split('\n')[0].slice(0, 120), item.text.slice(0, 600));
                            row.appendChild(deskListButton(icon, label, () => run(item)));
                            return row;
                        }));
                        return [resolutionHeading(title), list];
                    };
                    const clear = document.createElement('button');
                    clear.type = 'button';
                    clear.className = 'resolution-note-link';
                    clear.textContent = deskText.clear;
                    clear.title = deskText.clearHint;
                    clear.addEventListener('click', () => {
                        deskSession().api?.clearClipHistory?.();
                        renderDeskClips();
                    });
                    box.replaceChildren(
                        ...part(deskText.fromPc, 'pc', actionIcons.copy, deskText.copy, async item => {
                            await window.MatgateCopyText?.(item.text);
                            showClipNote(deskText.copied);
                            clipTarget()?.focus();
                        }),
                        ...part(deskText.fromHere, 'here', actionIcons.paste, deskText.again, item => {
                            const target = clipTarget();
                            if (target) {
                                target.pasteText(item.text);
                                target.focus();
                            }
                        }),
                        clear);
                }

                // On the clipboard's button: how much came from the machine since one last looked.
                function updateDeskBadge() {
                    const badge = deskOn() ? document.querySelector('.desk-badge') : null;
                    if (!badge) {
                        return;
                    }
                    const seen = (deskClipSeen && deskClipSeen.get(deskTab)) || { clip: 0, files: '' };
                    const target = clipTarget();
                    const files = target && target.remoteFiles ? target.remoteFiles() : [];
                    const count = deskClips().filter(item => item.from === 'pc' && item.id > seen.clip).length
                        + (files.length && deskFilesMark() !== seen.files ? files.length : 0);
                    badge.hidden = !count;
                    badge.textContent = count > 9 ? '9+' : String(count || '');
                    const button = badge.parentElement;
                    const label = uiText.clipOpen || 'Clipboard';
                    button.title = label;
                    button.setAttribute('aria-label', count ? `${label}, ${count} ${deskText.fresh}` : label);
                }

                // ---- the connection: the status bar's numbers, with the way to connect anew
                function reconnectDeskSession() {
                    const { tab, api } = deskSession();
                    if (tab) {
                        restartTab(tab);
                    }
                    else if (api && typeof api.reconnect === 'function') {
                        api.reconnect();
                        api.focus?.();
                    }
                }

                // The status panel's parts as an area: a head like the others have, and the button at the end.
                function deskConnectionPanel(parts) {
                    const head = document.createElement('div');
                    head.className = 'dialog-head';
                    const title = document.createElement('h2');
                    title.textContent = deskText.connection;
                    const close = document.createElement('button');
                    close.type = 'button';
                    close.className = 'dialog-x';
                    close.title = deskText.closePanel;
                    close.setAttribute('aria-label', deskText.closePanel);
                    close.textContent = '\u00d7';
                    close.addEventListener('click', () => {
                        closeDeskPanels();
                        clipTarget()?.focus();
                    });
                    head.append(title, close);
                    const body = document.createElement('div');
                    body.className = 'dialog-body';
                    body.append(...parts);
                    const { tab, api } = deskSession();
                    if (tab || (api && typeof api.reconnect === 'function')) {
                        const again = document.createElement('button');
                        again.type = 'button';
                        again.className = 'status-reconnect';
                        again.dataset.deskReconnect = '';
                        again.textContent = deskText.reconnect;
                        again.addEventListener('click', reconnectDeskSession);
                        body.append(again);
                    }
                    return [head, body];
                }

                function wireDesk() {
                    // Over whatever is in front: the start page they are written in is away behind a page tab.
                    ['desk-files', 'desk-keys'].forEach(id => document.body.appendChild(document.getElementById(id)));
                    const switcher = document.getElementById('desk-switch');
                    let switcherWasOpen = false;
                    // Asked at the window, before the press itself closes the menu.
                    window.addEventListener('pointerdown', event => {
                        switcherWasOpen = !!switcher && event.target instanceof Node && switcher.contains(event.target) && switcher.getAttribute('aria-expanded') === 'true';
                    }, true);
                    switcher?.addEventListener('click', () => {
                        if (switcherWasOpen) {
                            switcherWasOpen = false;
                            window.MatgateCloseMenus();
                            return;
                        }
                        openDeskSwitch(switcher);
                    });
                    // The capsule shows its tools under the pointer (the stylesheet); a finger has none: a tap on it opens it, one beside it
                    // closes it again. The capsule grows under that finger, so the tap that opens it presses nothing in it.
                    const capsule = document.querySelector('.shell-page-row');
                    const closeCapsule = () => capsule.removeAttribute('data-open');
                    let tapOpens = false;
                    capsule?.addEventListener('pointerdown', event => {
                        tapOpens = event.pointerType === 'touch' && document.documentElement.dataset.deskFold === '1'
                            && !document.documentElement.dataset.deskPanel && !capsule.hasAttribute('data-open') && !capsule.querySelector('[aria-expanded="true"]');
                        if (!tapOpens) {
                            return;
                        }
                        event.preventDefault();
                        event.stopPropagation();
                        capsule.setAttribute('data-open', '');
                        try {
                            document.querySelector('.shell-page-panel:not(.hidden) iframe')?.contentWindow.addEventListener('pointerdown', closeCapsule, { once: true, capture: true });
                        }
                        catch {
                            // A page of another address: a tap beside the capsule in MatGate's own page closes it.
                        }
                    }, true);
                    capsule?.addEventListener('click', event => {
                        if (tapOpens) {
                            tapOpens = false;
                            event.preventDefault();
                            event.stopPropagation();
                        }
                    }, true);
                    document.addEventListener('pointerdown', event => {
                        if (capsule && event.target instanceof Element && !event.target.closest('.shell-page-row, .tab-action-overflow-panel, .toolbar-menu-panel, .desk-panel')) {
                            closeCapsule();
                        }
                    }, true);
                    document.querySelectorAll('[data-desk-close]').forEach(button => button.addEventListener('click', () => {
                        closeDeskPanels();
                        clipTarget()?.focus();
                    }));
                    const files = document.getElementById('desk-files');
                    if (files) {
                        const drop = files.querySelector('[data-desk-drop]');
                        const picker = files.querySelector('[data-desk-file]');
                        drop.addEventListener('click', () => picker.click());
                        picker.addEventListener('change', () => {
                            sendDeskFiles(picker.files);
                            picker.value = '';
                        });
                        ['dragenter', 'dragover'].forEach(type => files.addEventListener(type, event => {
                            if (hasFileDragPayload(event)) {
                                event.preventDefault();
                                drop.classList.add('send-files-drop--over');
                            }
                        }));
                        ['dragleave', 'dragend'].forEach(type => files.addEventListener(type, () => drop.classList.remove('send-files-drop--over')));
                        files.addEventListener('drop', event => {
                            drop.classList.remove('send-files-drop--over');
                            if (hasFileDragPayload(event)) {
                                event.preventDefault();
                                sendDeskFiles(event.dataTransfer && event.dataTransfer.files);
                            }
                        });
                    }
                    // Back from another program the focus goes to the session's page, which says nothing up here: the
                    // clipboard's area looks again when one comes to it.
                    clipPanel?.addEventListener('pointerenter', () => {
                        if (deskOn()) {
                            followClipboard();
                        }
                    });
                    const parts = deskPanelParts();
                    const observer = new MutationObserver(syncDeskPanels);
                    Object.keys(parts).forEach(name => parts[name].box && observer.observe(parts[name].box, { attributes: true, attributeFilter: ['class', 'hidden'] }));
                    // Escape in an area closes it (the dialogs among them see to that themselves).
                    document.addEventListener('keydown', event => {
                        if (event.key === 'Escape' && !event.defaultPrevented && deskPanel && event.target instanceof Element && event.target.closest('.desk-panel')) {
                            closeDeskPanels();
                            clipTarget()?.focus();
                        }
                    });
                    // Wide or narrow: the tools come, go, and hold what fits.
                    window.addEventListener('resize', () => {
                        fitBarWords();
                        window.clearTimeout(deskResizeTimer);
                        deskResizeTimer = window.setTimeout(() => {
                            if (deskOn() || (document.documentElement.dataset.session && deskAllowed())) {
                                updateTabActions();
                            }
                        }, 120);
                    });
                }
                wireDesk();
        """;

    // The selector of a session at a desk. It outweighs the shell's own rules for the same boxes (some of them carry an
    // id and half a dozen attributes), so nothing here needs !important.
    private const string DeskSelector = "html:is([data-desk=\"1\"], #desk#desk)";

    private static string DeskSessionStyles() => """
                    /* ==== A session at a desk (HtmlViews.DeskSession.cs) ==== */
                    .desk-panel, .desk-panel[hidden] { display: none; }
                    § {
                        --desk-button: var(--mg-bar-item);
                        --desk-r: calc(10px + env(safe-area-inset-right));
                        --desk-b: calc(10px + env(safe-area-inset-bottom));
                        --desk-below-top: calc(var(--mg-bar-h) + 8px);
                    }

                    /* The picture: everything below the bar, up to the edges - or the whole window, the bar half transparent on it. */
                    § :is(.brand, .shell-nav-links, .shell-page-row, .shell-nav-end) { position: relative; z-index: 20; }
                    §:is([data-bar-at="over"], [data-desk-fold="1"], .session-immersive) .shell-page-panels { grid-area: 1 / 1 / 3 / -1; }
                    §[data-bar-at="over"] body::before {
                        -webkit-backdrop-filter: blur(14px) saturate(1.3);
                        backdrop-filter: blur(14px) saturate(1.3);
                        background: color-mix(in srgb, var(--mat-bg) 72%, transparent);
                        z-index: 19;
                    }

                    /* The state: a dot, the latency and the pictures a second; in words only when something is not right. */
                    § .shell-page-row > .session-statusbar { background: none; border: 0; flex: 0 1 auto; gap: 6px; margin-left: 4px; min-height: 0; min-width: 0; padding: 0 2px; }
                    § .shell-page-row > .session-statusbar.is-off { padding: 0; }
                    § .shell-page-row > .session-statusbar :is(.status-primary, .status-clip, .status-spark, .status-chip[data-kind="rate"]) { display: none; }
                    /* All is well: the dot says so - and the word only to who hears the page. */
                    § .shell-page-row > .session-statusbar .status-metrics { cursor: pointer; flex: none; position: relative; }
                    § .shell-page-row > .session-statusbar .status-metrics:has(.status-dot[data-tone="ok"]) .status-state { clip-path: inset(50%); height: 1px; overflow: hidden; position: absolute; white-space: nowrap; width: 1px; }
                    § .shell-page-row > .session-statusbar .status-metrics { background: color-mix(in srgb, var(--text) 7%, transparent); border: 0; border-radius: 999px; box-shadow: none; height: 26px; min-height: 0; padding: 0 10px; }
                    § .shell-page-row > .session-statusbar .status-metrics[aria-expanded="true"] { background: var(--accent-soft-strong); }
                    § .shell-page-row > .session-statusbar .status-chip { background: none; border: 0; padding: 0; }
                    § .shell-page-row > .session-statusbar .status-message { max-width: 240px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                    @media (max-width: 1240px) { § .shell-page-row > .session-statusbar { flex: none; } § .shell-page-row > .session-statusbar :is(.status-system, .status-message) { display: none; } }

                    § #connection-tab-actions { display: contents; }
                    § :is(.desk-tools, .desk-monitors, .desk-row) { align-items: center; display: flex; flex: 0 0 auto; gap: 1px; position: relative; }

                    /* ---- the buttons */
                    § :is(.shell-page-row, .desk-view) .tab-action-button {
                        align-items: center;
                        background: transparent;
                        border: 0;
                        border-radius: 9px;
                        box-shadow: none;
                        color: var(--text);
                        display: inline-flex;
                        flex: 0 0 auto;
                        font-size: 13px;
                        height: var(--desk-button);
                        justify-content: center;
                        margin: 0;
                        min-height: 0;
                        min-width: var(--desk-button);
                        padding: 0;
                        position: relative;
                        width: var(--desk-button);
                    }
                    § :is(.shell-page-row, .desk-view) .tab-action-button > span:not(.desk-badge) { display: none; }
                    § :is(.shell-page-row, .desk-view) .tab-action-button .icon { height: 18px; width: 18px; }
                    § :is(.shell-page-row, .desk-view) .tab-action-button:hover { background: color-mix(in srgb, var(--text) 8%, transparent); }
                    § :is(.shell-page-row, .desk-view) .tab-action-button:focus-visible { box-shadow: var(--focus-ring); outline: 0; }
                    § .shell-page-row .tab-action-button.active { background: var(--accent-soft-strong); color: var(--mat-accent-text); }
                    § .desk-monitors .tab-action-button { color: var(--muted); font-variant-numeric: tabular-nums; }
                    § .desk-monitors .tab-action-button.active { background: color-mix(in srgb, var(--text) 9%, transparent); color: var(--text); font-weight: 600; }
                    § .desk-row .tab-action-button[data-action="disconnect"] { color: var(--danger); }
                    § .desk-row .tab-action-button[data-action="disconnect"]:hover { background: var(--danger-soft); }
                    /* a thin rule between the tools, the monitors and the last three */
                    § :is(.desk-monitors, .desk-row) { margin-left: 11px; }
                    § :is(.desk-monitors, .desk-row)::before {
                        background: color-mix(in srgb, currentColor 18%, transparent);
                        content: '';
                        height: 20px;
                        left: -6px;
                        position: absolute;
                        top: calc(50% - 10px);
                        width: 1px;
                    }
                    § [data-action="fold"] .icon { transition: transform .2s ease; }
                    §[data-desk-fold="1"] [data-action="fold"] .icon { transform: rotate(180deg); }
                    .desk-badge {
                        background: var(--accent);
                        border-radius: 999px;
                        color: var(--bg);
                        font-size: 10.5px;
                        font-variant-numeric: tabular-nums;
                        font-weight: 700;
                        line-height: 15px;
                        min-width: 15px;
                        padding: 0 3px;
                        position: absolute;
                        right: 1px;
                        text-align: center;
                        top: 1px;
                    }
                    .desk-badge[hidden] { display: none; }

                    /* ---- the "..." menu: the other tools with their names, the zoom as a line of its own */
                    .desk-menu.desk-menu { background: var(--mat-surface); border: 0; border-radius: 14px; box-shadow: 0 0 0 1px var(--mat-border), var(--mat-shadow-3); gap: 1px; max-height: calc(100dvh - 80px); min-width: 250px; }
                    .desk-menu .tab-action-menu-item { border-radius: 9px; font-size: var(--mat-fs-md); min-height: 36px; padding: 0 10px; }
                    .desk-menu .tab-action-menu-item .icon { color: var(--mat-text-muted); height: 18px; width: 18px; }
                    .desk-menu .tab-action-menu-item:is(:hover, :focus-visible) { background: var(--mat-surface-3); }
                    @media (pointer: coarse) { .desk-menu .tab-action-menu-item { min-height: 44px; } }
                    .desk-menu-zoom { align-items: center; border-top: 1px solid var(--mat-border); display: flex; gap: 10px; justify-content: space-between; margin-top: 5px; padding: 6px 4px 1px 10px; }
                    .desk-menu-zoom:first-child { border: 0; margin: 0; }
                    .desk-view { align-items: center; display: flex; gap: 1px; }
                    § .desk-zoom-value.desk-zoom-value.desk-zoom-value {
                        align-items: center;
                        color: var(--text);
                        display: inline-flex;
                        flex: 0 0 auto;
                        font-size: 12.5px;
                        font-variant-numeric: tabular-nums;
                        height: var(--desk-button);
                        justify-content: center;
                        width: 50px;
                    }

                    /* ---- the max view: the picture has the whole window, a capsule lies on it. It says which session this is and how it
                       is doing; with the pointer on it, or a finger's tap, it has the tools as well. Full screen is the same, only that
                       the capsule is away until the pointer is at the top edge. */
                    §:is([data-desk-fold="1"], .session-immersive) :is(body::before, .brand, .shell-nav-links, .shell-nav-end, .server-manager, .popped-windows, .status-system) { display: none; }
                    §:is([data-desk-fold="1"], .session-immersive) body::before { display: none; }
                    §:is([data-desk-fold="1"], .session-immersive) .shell-page-panels { margin-left: 0; }
                    §:is([data-desk-fold="1"], .session-immersive) { --desk-below-top: calc(62px + env(safe-area-inset-top)); --desk-button: 34px; }
                    §:is([data-desk-fold="1"], .session-immersive) .shell-page-row {
                        --accent-soft-strong: rgb(255 255 255 / .24);
                        --danger: #ffa79f;
                        --danger-soft: rgb(255 120 110 / .24);
                        --muted: rgb(255 255 255 / .78);
                        --text: #fff;
                        -webkit-backdrop-filter: blur(9px) saturate(1.3);
                        backdrop-filter: blur(9px) saturate(1.3);
                        background: rgb(16 22 22 / .34);
                        border-radius: 20px;
                        box-shadow: 0 0 0 1px rgb(255 255 255 / .14);
                        color: #fff;
                        gap: 2px;
                        height: 34px;
                        left: 0;
                        margin: 0 auto;
                        max-width: calc(100vw - 24px);
                        padding: 0 6px 0 5px;
                        position: fixed;
                        right: 0;
                        text-shadow: 0 1px 2px rgb(0 0 0 / .45);
                        top: calc(10px + env(safe-area-inset-top));
                        transition: background .16s ease, box-shadow .16s ease, opacity .18s ease, visibility .18s ease;
                        width: fit-content;
                    }
                    §:is([data-desk-fold="1"], .session-immersive) .shell-page-row::before { display: none; }
                    §:is([data-desk-fold="1"], .session-immersive) .shell-page-row .tab-action-button.active { color: #fff; }
                    §:is([data-desk-fold="1"], .session-immersive) .shell-page-row > .session-statusbar { display: flex; margin: 0; }
                    §:is([data-desk-fold="1"], .session-immersive) .shell-page-row > .session-statusbar .status-metrics { background: none; color: rgb(255 255 255 / .86); padding: 0 6px; }
                    §:is([data-desk-fold="1"], .session-immersive) .shell-page-row > .session-statusbar .status-metrics:hover { background: rgb(255 255 255 / .14); }
                    §:is([data-desk-fold="1"], .session-immersive) .shell-page-row > .session-statusbar :is(.status-chip, .status-state, .status-message) { color: inherit; }
                    §:is([data-desk-fold="1"], .session-immersive) .desk-switch {
                        align-items: center;
                        background: none;
                        border: 0;
                        border-radius: 14px;
                        box-shadow: none;
                        color: #fff;
                        cursor: pointer;
                        display: inline-flex;
                        flex: 0 1 auto;
                        font: inherit;
                        font-size: 13px;
                        font-weight: 600;
                        gap: 5px;
                        height: 28px;
                        min-height: 0;
                        min-width: 0;
                        padding: 0 6px 0 11px;
                        text-shadow: inherit;
                    }
                    §:is([data-desk-fold="1"], .session-immersive) .desk-switch:is(:hover, [aria-expanded="true"]) { background: rgb(255 255 255 / .16); }
                    § .desk-switch > span { max-width: 240px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                    § .desk-switch > .icon { flex: none; height: 14px; opacity: .8; width: 14px; }
                    /* at rest: name and numbers */
                    §[data-desk-fold="1"]:not(.session-immersive):not([data-desk-panel]) .shell-page-row:not(:hover, [data-open]):not(:has(:focus-visible, [aria-expanded="true"])) :is(.desk-tools, .desk-monitors, .desk-row) { display: none; }
                    §.session-immersive .shell-page-row,
                    §[data-desk-fold="1"][data-desk-panel] .shell-page-row,
                    §[data-desk-fold="1"] .shell-page-row:is(:hover, [data-open], :has(:focus-visible, [aria-expanded="true"])) {
                        background: rgb(16 22 22 / .58);
                        border-radius: 15px;
                        box-shadow: 0 0 0 1px rgb(255 255 255 / .18), 0 10px 30px rgb(0 0 0 / .3);
                        height: 44px;
                    }

                    §.session-immersive:not(.immersive-bar-open) .shell-page-row,
                    §.session-immersive:not(.immersive-bar-open) :is(.desk-panel, #resolution-dialog, #clip-panel, #status-metrics-panel) { opacity: 0; pointer-events: none; visibility: hidden; }

                    /* ---- the area at the right: one of five, always over the picture (it never changes the machine's resolution) */
                    § :is(#desk-files, #desk-keys, #resolution-dialog, #clip-panel, #status-metrics-panel):not(.hidden):not([hidden]) {
                        background: var(--surface);
                        border: 1px solid color-mix(in srgb, var(--text) 11%, transparent);
                        border-radius: 12px;
                        bottom: auto;
                        box-shadow: var(--shadow-pop, 0 12px 32px rgb(0 0 0 / .2));
                        box-sizing: border-box;
                        display: flex;
                        flex-direction: column;
                        gap: 0;
                        left: auto;
                        max-height: calc(100dvh - var(--desk-below-top) - var(--desk-b) - 1px);
                        overflow: hidden;
                        padding: 0;
                        position: fixed;
                        right: var(--desk-r);
                        top: var(--desk-below-top);
                        transform: none;
                        width: 320px;
                        z-index: 22;
                    }
                    § :is(#desk-files, #desk-keys, #resolution-dialog, #clip-panel, #status-metrics-panel) .dialog-head { min-height: 48px; padding: 5px 7px 5px 16px; }
                    § :is(#desk-files, #desk-keys, #resolution-dialog, #clip-panel, #status-metrics-panel) .dialog-head h2 { font-size: 15px; }
                    § :is(#desk-files, #desk-keys, #resolution-dialog, #clip-panel, #status-metrics-panel) .dialog-body { gap: 12px; padding: 12px 14px 14px; }
                    § #resolution-dialog > .dialog-foot { display: none; }
                    § #resolution-dialog .resolution-scale-presets { grid-template-columns: repeat(3, minmax(0, 1fr)); }
                    § #resolution-dialog .resolution-seg > button { font-size: 13px; padding: 5px 6px; }
                    § #resolution-dialog .resolution-seg--cards > button { padding: 7px 10px; }
                    § #resolution-dialog .resolution-toggle { min-height: 42px; padding: 8px 12px; }
                    § #resolution-dialog .resolution-toggle-text strong { font-size: 13.5px; font-weight: 500; }
                    § #clip-panel :is(.clip-panel-what, .clip-panel-other) { font-size: 13.5px; }
                    § :is(#clip-panel .clip-panel-actions > button, #status-metrics-panel .status-reconnect) { font-size: 14px; min-height: 36px; }
                    § #status-metrics-panel .status-panel-head { font-size: 14px; }
                    § #clip-panel :is(.clip-panel-actions) { display: grid; }
                    § #clip-panel .clip-panel-actions:empty { display: none; }
                    § #clip-panel .clip-panel-actions > button { justify-content: center; }
                    § #clip-panel .clip-panel-other textarea { min-height: 62px; }
                    [data-clip-history] { display: grid; gap: 8px; grid-template-columns: minmax(0, 1fr); justify-items: start; min-width: 0; }
                    [data-clip-history][hidden] { display: none; }
                    [data-clip-history] > ul { justify-self: stretch; }
                    § :is(#resolution-dialog, #clip-panel) { transition: none; }
                    § #status-metrics-panel .status-reconnect { justify-content: center; }

                    .desk-list { display: grid; grid-template-columns: minmax(0, 1fr); list-style: none; min-width: 0; margin: 6px 0 0; padding: 0; }
                    .desk-list > li {
                        align-items: center;
                        border-radius: 8px;
                        display: flex;
                        font-size: 13px;
                        gap: 8px;
                        min-height: 34px;
                        padding: 0 2px 0 8px;
                        position: relative;
                    }
                    .desk-list > li:hover { background: color-mix(in srgb, var(--text) 5%, transparent); }
                    .desk-list-name { flex: 1 1 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                    .desk-list small { color: var(--muted); flex: 0 0 auto; font-size: 12px; font-variant-numeric: tabular-nums; padding-right: 6px; }
                    .desk-list > li[data-state="done"] small { color: var(--success); }
                    .desk-list > li[data-state="failed"] small { color: var(--danger); }
                    .desk-list > li[data-state="sending"]::after { background: var(--accent); border-radius: 2px; bottom: 1px; content: ''; height: 2px; left: 8px; position: absolute; width: calc((100% - 16px) * .01 * 1); width: min(var(--done, 0%), calc(100% - 16px)); }
                    .desk-list-button {
                        align-items: center;
                        background: transparent;
                        border: 0;
                        border-radius: 8px;
                        box-shadow: none;
                        color: var(--muted);
                        cursor: pointer;
                        display: inline-flex;
                        flex: 0 0 auto;
                        height: 32px;
                        justify-content: center;
                        min-height: 0;
                        padding: 0;
                        width: 32px;
                    }
                    .desk-list-button:hover, .desk-list-button:focus-visible { background: color-mix(in srgb, var(--text) 9%, transparent); color: var(--text); }
                    .desk-list-button .icon { height: 16px; width: 16px; }
                    .desk-keys-grid { display: grid; gap: 5px; grid-template-columns: repeat(3, minmax(0, 1fr)); margin-top: 7px; }
                    .desk-keys-grid[data-hold] { grid-template-columns: repeat(4, minmax(0, 1fr)); }
                    .desk-keys-grid > button {
                        background: var(--surface-2);
                        border: 0;
                        border-radius: 8px;
                        box-shadow: none;
                        font-size: 13px;
                        justify-content: center;
                        min-height: 34px;
                        overflow: hidden;
                        padding: 3px 4px;
                        white-space: nowrap;
                    }
                    .desk-keys-grid > button:hover { background: color-mix(in srgb, var(--text) 10%, var(--surface-2)); }
                    .desk-keys-grid > button.on { background: var(--accent); color: var(--bg); }
                    @media (prefers-reduced-motion: reduce) { § [data-action="fold"] .icon, §.session-immersive .shell-page-row { transition: none; } }
        """.Replace("§", DeskSelector);
}
