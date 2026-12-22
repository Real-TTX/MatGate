using System.Text.Json;
using Matgate.Models;

namespace Matgate.Web;

// A session at a desk (owner 22.12.2026: "the web app should be more like MatBoard ... when a connection is open one can
// do more"): on a wide screen the picture has the whole page, and what belongs to it lies around it as cards.
//
// <html data-desk="1"> says so - set by the shell's script (markSessionInFront) while a session is in front, from 901 px
// on, and never on a phone, in the compact view, in a focused view or in a popped-out window. Then:
//   top card      back to the overview, the menu, the tabs; the state (dot, fps, latency), the four areas, fold, disconnect
//   left card     the tools: paste, keys, Ctrl+Alt+Del, windows, send files, sound, microphone ... - in the user's order
//   foot          the machine's monitors (only with several), and the zoom with "fit to window" and full screen
//   right area    one at a time: display, clipboard, files, connection, keys
//   data-bar-at   "beside" (the default: the picture starts right of the tools and below the top card) or "over" (it has
//                 the whole page, the cards lie on it half transparent); kept per device. A terminal is always "beside".
//   data-desk-fold="1"   only a small capsule at the top is left, the picture has the whole page
// Nothing here is a second toolbar: the buttons are the session toolbar's own (#connection-tab-actions), set into the
// cards by arrangeDeskActions, and the areas are the dialogs there were before, docked at the right (syncDeskPanels keeps
// them to one). The right area never takes room from the picture - that would change the machine's resolution each time.
public sealed partial class HtmlViews
{
    // The start of the tab row: the way back to the overview, and the menu column that a session folds away.
    private static string DeskLead(HttpContext context)
    {
        var de = Language(context) == "de";
        var back = de ? "Zur Übersicht" : "Back to the overview";
        var menu = de ? "Menü auf- oder zuklappen" : "Expand or collapse the menu";
        return $$"""
            <span class="desk-lead">
                <button id="desk-back" type="button" class="tab-action-button icon-only" aria-label="{{A(back)}}" title="{{A(back)}}">{{Icon("arrow-left")}}</button>
                <button type="button" class="tab-action-button icon-only" data-shell-nav-toggle aria-label="{{A(menu)}}" title="{{A(menu)}}">{{Icon("panel-left")}}</button>
            </span>
            """;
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
            fold = de ? "Leisten einklappen" : "Fold the bars",
            unfold = de ? "Leisten ausklappen" : "Unfold the bars",
            tools = de ? "Werkzeuge der Sitzung" : "Tools of the session",
            view = de ? "Ansicht" : "View",
            monitors = de ? "Monitore" : "Monitors",
            monitor = de ? "Monitor" : "Monitor",
            zoomOut = de ? "Kleiner" : "Smaller",
            zoomIn = de ? "Größer" : "Larger",
            zoom = de ? "Skalierung" : "Scale",
            letters = de ? "Schriftgröße" : "Letter size",
            fixedSize = de ? "Fest" : "Fixed",
            ownSize = "1:1",
            fit = de ? "An Fenster anpassen" : "Fit to window",
            bar = de ? "Leisten" : "Bars",
            beside = de ? "Neben dem Bild" : "Beside the picture",
            over = de ? "Über dem Bild" : "Over the picture",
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
                        && root.dataset.shellLayout === '1' && root.dataset.viewMode !== 'minimal'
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

                // The toolbar's buttons into their cards. They stay inside #connection-tab-actions, which is no box of
                // its own then: the order the user chose and what they hid apply to the cards as they do to the row.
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
                    const inRow = ['resolution', 'clipboard', 'files', 'connection', 'fold', 'disconnect'];
                    const inView = ['zoomOut', 'zoomValue', 'zoomIn', 'autoResize', 'fit', 'fullscreen'];
                    const tools = card('desk-tools', deskText.tools);
                    const row = card('desk-row');
                    const view = card('desk-view', deskText.view);
                    Array.from(container.children).forEach(button => {
                        const key = button.dataset.action || '';
                        (inRow.indexOf(key) >= 0 ? row : inView.indexOf(key) >= 0 ? view : tools).appendChild(button);
                    });
                    // The tools as the user sorted them; else what goes to the machine first, then its windows and files, then
                    // sound. Paste and the keys are always at the top.
                    const own = Array.isArray(sessionPrefs.actionOrder) && sessionPrefs.actionOrder.length > 0;
                    const inTools = own
                        ? ['paste', 'keys']
                        : ['paste', 'keys', 'cad', 'windows', 'upload', 'fileArea', 'copyUrl', 'sound', 'mic', 'gamepad', 'pointer', 'rightClick', 'keyboard', 'osk', 'agent-overview', 'popOut'];
                    const rank = (order, button) => {
                        const at = order.indexOf(button.dataset.action);
                        return at < 0 ? order.length : at;
                    };
                    [[row, inRow], [view, inView], [tools, inTools]].forEach(([box, order]) => Array.from(box.children)
                        .sort((a, b) => rank(order, a) - rank(order, b))
                        .forEach(button => box.appendChild(button)));

                    // The display and the clipboard have buttons of the toolbar's: here they open and close their area.
                    [['resolution', 'display'], ['clipboard', 'clipboard']].forEach(([key, name]) => {
                        const button = row.querySelector(`[data-action="${key}"]`);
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
                    const clipboard = row.querySelector('[data-action="clipboard"]');
                    if (clipboard) {
                        const badge = document.createElement('span');
                        badge.className = 'desk-badge';
                        badge.hidden = true;
                        clipboard.appendChild(badge);
                    }

                    const foot = card('desk-foot');
                    const monitors = deskMonitors(card);
                    if (monitors) {
                        foot.appendChild(monitors);
                    }
                    if (view.children.length) {
                        foot.appendChild(view);
                    }
                    container.replaceChildren(tools, foot, row);
                    if (!tools.children.length) {
                        tools.remove();
                    }
                    fitDeskTools(tools, foot, monitors, menuOpen);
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
                        const button = createTabActionButton('', `${deskText.monitor} ${item.label}`, () => deskSession().api?.setMonitor(item.value), item.active ? 'active' : '', true);
                        button.textContent = String(index + 1);
                        button.dataset.monitor = item.value;
                        button.setAttribute('aria-pressed', item.active ? 'true' : 'false');
                        button.addEventListener('mousedown', event => event.preventDefault());
                        box.appendChild(button);
                    });
                    return box;
                }

                // The tools have the height between the top card and the foot. What does not fit goes into a "..." menu,
                // the last ones first - the order is the user's.
                function fitDeskTools(tools, foot, monitors, menuOpen) {
                    if (!tools.isConnected) {
                        return;
                    }
                    const beside = document.documentElement.dataset.barAt === 'beside';
                    const below = beside ? foot.offsetHeight + (foot.offsetHeight ? 8 : 0) : monitors ? monitors.offsetHeight + 8 : 0;
                    tools.style.setProperty('--desk-below', below + 'px');
                    if (tools.scrollHeight <= tools.clientHeight + 1) {
                        return;
                    }
                    const panel = document.createElement('div');
                    panel.className = 'tab-action-more-panel tab-action-overflow-panel';
                    panel.addEventListener('click', () => { panel.matgateUsed = true; }, true);
                    panel.addEventListener('click', () => { panel.style.display = 'none'; });
                    const open = () => {
                        panel.matgateUsed = false;
                        showOverflowPanel(trigger, panel);
                        // Beside the card, not below its button.
                        const at = trigger.getBoundingClientRect();
                        panel.style.right = 'auto';
                        panel.style.left = Math.round(at.right + 10) + 'px';
                        panel.style.top = Math.round(Math.max(8, Math.min(at.top, window.innerHeight - panel.offsetHeight - 8))) + 'px';
                    };
                    const trigger = createTabActionButton(actionIcons.more || '&#8943;', uiText.moreActions || 'More actions', () => {
                        if (panel.style.display === 'flex') {
                            panel.style.display = 'none';
                            return;
                        }
                        open();
                    }, 'tab-action-more-trigger', true);
                    tools.appendChild(trigger);
                    for (let guard = 0; guard < 40 && tools.scrollHeight > tools.clientHeight + 1; guard++) {
                        const last = trigger.previousElementSibling;
                        if (!last) {
                            break;
                        }
                        moveActionToPanel(last, panel);
                        panel.prepend(last);
                    }
                    if (menuOpen) {
                        open();
                    }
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
                    document.querySelectorAll('#connection-tab-actions [data-desk-panel]').forEach(button => {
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
                    const badge = deskOn() ? document.querySelector('#connection-tab-actions .desk-badge') : null;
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
                    document.getElementById('desk-back')?.addEventListener('click', () => activateNewConnectionTab());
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
                    // Wide or narrow, high or low: the cards come, go, and hold what fits.
                    window.addEventListener('resize', () => {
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
                    .desk-lead, .desk-panel, .desk-panel[hidden] { display: none; }
                    § {
                        --desk-button: 34px;
                        --desk-card: calc(var(--desk-button) + 10px);
                        --desk-nav: 0px;
                        --desk-t: calc(10px + env(safe-area-inset-top));
                        --desk-r: calc(10px + env(safe-area-inset-right));
                        --desk-b: calc(10px + env(safe-area-inset-bottom));
                        --desk-l: calc(10px + var(--desk-nav) + env(safe-area-inset-left));
                        --desk-below-top: calc(var(--desk-t) + var(--desk-card) + 8px);
                        --desk-surface: var(--surface);
                    }
                    §[data-nav="open"] { --desk-nav: var(--mg-nav-width, 256px); }
                    §[data-bar-at="over"], §[data-desk-fold="1"], §.session-immersive { --desk-surface: color-mix(in srgb, var(--surface) 84%, transparent); }
                    @media (pointer: coarse) { § { --desk-button: 42px; } }
                    § body { grid-template-columns: var(--desk-nav) minmax(0, 1fr); }
                    §:not([data-nav="open"]) body::before,
                    §:not([data-nav="open"]) :is(.brand, .view-mode-toggle, .shell-nav-links, .shell-nav-foot, .server-manager) { display: none; }

                    /* The picture: the whole page, or what the top card and the tools leave of it. */
                    § .shell-page-panels { grid-area: 1 / 2 / -1 / 3; }
                    §[data-bar-at="beside"]:not([data-desk-fold="1"]):not(.session-immersive) .shell-page-panels {
                        border-radius: 12px;
                        box-shadow: 0 0 0 1px color-mix(in srgb, var(--text) 12%, transparent);
                        margin: var(--desk-below-top) var(--desk-r) var(--desk-b) calc(18px + var(--desk-card) + env(safe-area-inset-left));
                        overflow: hidden;
                    }

                    /* A card: its surface is a layer of its own - on the card itself the blur would make it the frame of
                       every fixed box inside it (the tools and the foot are fixed, and stand inside the row). */
                    § :is(.shell-page-row, .desk-tools, .desk-monitors, .desk-view) {
                        align-items: center;
                        background: none;
                        border: 0;
                        border-radius: 12px;
                        box-shadow: var(--shadow, 0 4px 14px rgb(0 0 0 / .14));
                        box-sizing: border-box;
                        display: flex;
                        gap: 2px;
                        margin: 0;
                        padding: 5px;
                        z-index: 20;
                    }
                    § :is(.shell-page-row, .desk-tools, .desk-monitors, .desk-view)::before {
                        background: var(--desk-surface);
                        border: 1px solid color-mix(in srgb, var(--text) 11%, transparent);
                        border-radius: inherit;
                        content: '';
                        inset: 0;
                        pointer-events: none;
                        position: absolute;
                        z-index: -1;
                    }
                    §:is([data-bar-at="over"], [data-desk-fold="1"], .session-immersive) :is(.shell-page-row, .desk-tools, .desk-monitors, .desk-view)::before {
                        -webkit-backdrop-filter: blur(14px) saturate(1.3);
                        backdrop-filter: blur(14px) saturate(1.3);
                    }

                    /* ---- the top card */
                    § .shell-page-row {
                        height: var(--desk-card);
                        left: var(--desk-l);
                        min-height: 0;
                        position: fixed;
                        right: var(--desk-r);
                        top: var(--desk-t);
                    }
                    § .desk-lead { display: inline-flex; flex: 0 0 auto; gap: 2px; }
                    § .shell-page-row > .session-tabs {
                        align-items: center;
                        align-self: center;
                        display: flex;
                        flex: 0 1 auto;
                        gap: 2px;
                        height: var(--desk-button);
                        margin: 0;
                        max-width: none;
                        min-height: 0;
                        min-width: 90px;
                        overflow-x: auto;
                        padding: 0;
                        scrollbar-width: none;
                    }
                    § .session-tabs::-webkit-scrollbar { display: none; }
                    § .session-tab { align-items: center; background: transparent; border: 0; border-radius: 8px; box-shadow: none; height: var(--desk-button); max-width: 220px; min-height: 0; }
                    § .session-tab.active { background: color-mix(in srgb, var(--text) 9%, transparent); box-shadow: none; }
                    § .session-tab:not(.active):hover { background: color-mix(in srgb, var(--text) 5%, transparent); }
                    § .session-tab::after { display: none; }
                    § .session-tab-description { display: none; }
                    § .session-tab-main { background: transparent; font-size: 14px; min-height: 0; height: 100%; min-width: 0; padding: 0 4px 0 10px; }
                    § .session-tab-title { font-size: 14px; }
                    § .session-tab-close { height: 100%; min-height: 0; padding: 0 7px 0 3px; }
                    /* The way back at the start of the card leads to the start page: its tab is not needed here. */
                    § .session-tab--add { display: none; }

                    /* The state: a dot, the pictures a second and the latency; in words only when something is not right. */
                    § .shell-page-row > .session-statusbar { background: none; border: 0; flex: 0 1 auto; gap: 6px; min-height: 0; min-width: 0; padding: 0 2px; }
                    § .shell-page-row > .session-statusbar.is-off { padding: 0; }
                    § .shell-page-row > .session-statusbar :is(.status-primary, .status-clip, .status-spark, .status-chip[data-kind="rate"]) { display: none; }
                    /* All is well: the dot says so - and the word only to who hears the page. */
                    § .shell-page-row > .session-statusbar .status-metrics { position: relative; }
                    § .shell-page-row > .session-statusbar .status-metrics:has(.status-dot[data-tone="ok"]) .status-state { clip-path: inset(50%); height: 1px; overflow: hidden; position: absolute; white-space: nowrap; width: 1px; }
                    § .shell-page-row > .session-statusbar .status-metrics { background: color-mix(in srgb, var(--text) 7%, transparent); border: 0; border-radius: 999px; box-shadow: none; height: 26px; min-height: 0; padding: 0 10px; }
                    § .shell-page-row > .session-statusbar .status-metrics[aria-expanded="true"] { background: var(--accent-soft-strong); }
                    § .shell-page-row > .session-statusbar .status-chip { background: none; border: 0; padding: 0; }
                    § .shell-page-row > .session-statusbar .status-message { max-width: 240px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                    @media (max-width: 1100px) { § .shell-page-row > .session-statusbar :is(.status-system, .status-message) { display: none; } }

                    § #connection-tab-actions { display: contents; }
                    § .desk-row { align-items: center; display: flex; flex: 0 0 auto; gap: 2px; }

                    /* ---- the buttons, in every card alike */
                    § :is(.shell-page-row, .desk-tools, .desk-monitors, .desk-view) .tab-action-button {
                        align-items: center;
                        background: transparent;
                        border: 0;
                        border-radius: 8px;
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
                    § :is(.shell-page-row, .desk-tools, .desk-monitors, .desk-view) .tab-action-button > span:not(.desk-badge) { display: none; }
                    § :is(.shell-page-row, .desk-tools, .desk-monitors, .desk-view) .tab-action-button .icon { height: 18px; width: 18px; }
                    § :is(.shell-page-row, .desk-tools, .desk-monitors, .desk-view) .tab-action-button:hover { background: color-mix(in srgb, var(--text) 8%, transparent); }
                    § :is(.shell-page-row, .desk-tools, .desk-monitors, .desk-view) .tab-action-button:focus-visible { box-shadow: var(--focus-ring); outline: 0; }
                    § :is(.shell-page-row, .desk-tools, .desk-view) .tab-action-button.active { background: var(--accent); color: var(--bg); }
                    § .desk-monitors .tab-action-button { color: var(--muted); font-variant-numeric: tabular-nums; }
                    § .desk-monitors .tab-action-button.active { background: color-mix(in srgb, var(--text) 9%, transparent); color: var(--text); font-weight: 600; }
                    § .desk-row .tab-action-button[data-action="disconnect"] { color: var(--danger); margin-left: 11px; }
                    § .desk-row .tab-action-button[data-action="disconnect"]:hover { background: var(--danger-soft); }
                    § .desk-row .tab-action-button:first-child { margin-left: 11px; }
                    § .desk-row .tab-action-button:is(:first-child, [data-action="disconnect"])::before {
                        background: color-mix(in srgb, var(--text) 13%, transparent);
                        content: '';
                        height: 22px;
                        left: -6px;
                        position: absolute;
                        top: calc(50% - 11px);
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
                    .tab-action-button.active > .desk-badge { background: var(--surface); color: var(--accent); }

                    /* ---- the tools at the left */
                    § .desk-tools {
                        flex-direction: column;
                        justify-content: flex-start;
                        left: var(--desk-l);
                        max-height: calc(100dvh - var(--desk-below-top) - var(--desk-below, 0px) - var(--desk-b));
                        overflow: hidden;
                        position: fixed;
                        top: var(--desk-below-top);
                        width: var(--desk-card);
                    }
                    /* A thin rule where one kind of tool ends and the next begins; by the action, so the user's order stays. */
                    § .desk-tools > :is([data-action="windows"], [data-action="upload"], [data-action="sound"], [data-action="popOut"], [data-action="pointer"]):not(:first-child) { margin-top: 9px; }
                    § .desk-tools > :is([data-action="windows"], [data-action="upload"], [data-action="sound"], [data-action="popOut"], [data-action="pointer"]):not(:first-child)::before {
                        background: color-mix(in srgb, var(--text) 13%, transparent);
                        content: '';
                        height: 1px;
                        left: calc(50% - 12px);
                        position: absolute;
                        top: -6px;
                        width: 24px;
                    }
                    § .desk-tools > [data-action="windows"] + [data-action="upload"] { margin-top: 0; }
                    § .desk-tools > [data-action="windows"] + [data-action="upload"]::before { display: none; }

                    /* ---- the foot: in the two lower corners over the picture, beside it at the end of the tools' column */
                    § .desk-foot { display: contents; }
                    § :is(.desk-monitors, .desk-view) { bottom: var(--desk-b); height: var(--desk-card); position: fixed; }
                    § .desk-monitors { left: var(--desk-l); }
                    § .desk-view { right: var(--desk-r); }
                    § .desk-zoom-value.desk-zoom-value.desk-zoom-value {
                        align-items: center;
                        color: var(--text);
                        display: inline-flex;
                        flex: 0 0 auto;
                        font-size: 12px;
                        font-variant-numeric: tabular-nums;
                        height: var(--desk-button);
                        justify-content: center;
                        width: 46px;
                    }
                    §[data-bar-at="beside"] .desk-foot {
                        bottom: var(--desk-b);
                        display: flex;
                        flex-direction: column;
                        gap: 8px;
                        left: var(--desk-l);
                        position: fixed;
                        z-index: 20;
                    }
                    §[data-bar-at="beside"] :is(.desk-monitors, .desk-view) { bottom: auto; flex-direction: column; height: auto; left: auto; position: relative; right: auto; width: var(--desk-card); }
                    §[data-bar-at="beside"] .desk-zoom-value.desk-zoom-value.desk-zoom-value { font-size: 11px; height: 22px; width: var(--desk-button); }
                    §[data-bar-at="beside"] .desk-view > [data-action="zoomIn"] { order: -2; }
                    §[data-bar-at="beside"] .desk-view > [data-action="zoomValue"] { order: -1; }

                    /* ---- folded: a capsule at the top, the picture has the page */
                    §[data-desk-fold="1"] .shell-page-row { left: 0; margin: 0 auto; right: 0; width: fit-content; }
                    §[data-desk-fold="1"] :is(.desk-lead, .session-tabs, .popped-windows, .desk-tools, .desk-foot, .status-system),
                    §[data-desk-fold="1"] .desk-row > :not([data-action="fold"]) { display: none; }
                    §[data-desk-fold="1"] .desk-row .tab-action-button:first-child, §[data-desk-fold="1"] .desk-row .tab-action-button { margin-left: 0; }
                    §[data-desk-fold="1"] .desk-row > [data-action="fold"]::before { display: none; }

                    /* ---- full screen: the picture alone; the cards come over it with the pointer at the top edge */
                    §.session-immersive .shell-page-row { transform: none; transition: opacity .18s ease, visibility .18s ease; }
                    §.session-immersive .shell-page-row > .session-tabs { display: flex; }
                    §.session-immersive .shell-page-row > .session-statusbar { display: flex; }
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
                    §[data-bar-at="over"] :is(#desk-files, #desk-keys, #resolution-dialog, #clip-panel, #status-metrics-panel):not(.hidden):not([hidden]) { max-height: calc(100dvh - var(--desk-below-top) - var(--desk-b) - var(--desk-card) - 8px); }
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
