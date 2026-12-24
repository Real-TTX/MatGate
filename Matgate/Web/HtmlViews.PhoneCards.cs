using System.Text.Json;

namespace Matgate.Web;

// The two cards of a session on a phone, line by line the same as in the MatGate app (owner 24.12.2026: "Anzeige und
// Zwischenablage auch noch angleichen"). What one of them gets the other gets as well, in the same place and with the
// same words (ios/Session/SessionView.swift DisplayPanel, SessionBar.swift ClipboardPanel):
//
//   the display     resolution, scale (while the picture fits the window), quality, monitor (several), numbers in the
//                   picture, their corner, the bar, sound, safe area, the keyboard's room, full screen (where a browser
//                   has one), whole picture. A line is a name and its value; a touch opens the device's own menu (a
//                   <select>). Everything applies at once and the card stays: the picture beside it shows the result.
//   the clipboard   the text (or the picture) for the computer and the button that pastes it in, "to the computer" and
//                   "to the phone", whether it is pasted there, as keystrokes, as a file, a file of this device, and what
//                   went over it in this session. What was sent closes the card.
//
// At a desk both stay what they are: areas beside the picture (HtmlViews.DeskSession.cs).
public sealed partial class HtmlViews
{
    private static string PhoneCardTextJson(HttpContext context)
    {
        var de = Language(context) == "de";
        return JsonSerializer.Serialize(new
        {
            numbers = de ? "Zahlen im Bild" : "Numbers in the picture",
            off = de ? "Aus" : "Off",
            corner = de ? "Ecke" : "Corner",
            safeArea = de ? "Sicherer Bereich" : "Safe area",
            keyboard = de ? "An Tastatur anpassen" : "Fit to the keyboard",
            field = de ? "Text für den PC" : "Text for the computer",
            toComputer = de ? "Zum PC" : "To the computer",
            insert = de ? "Einfügen" : "Paste",
            toPhone = de ? "Aufs Handy" : "To the phone",
            toIPhone = de ? "Aufs iPhone" : "To the iPhone",
            toIPad = de ? "Aufs iPad" : "To the iPad",
            pasteAfter = de ? "Danach einfügen (Strg+V)" : "Then paste (Ctrl+V)",
            keys = de ? "Als Tastendrücke eintippen" : "Type as keystrokes",
            asFile = de ? "Als Datei" : "As a file",
            pick = de ? "Datei wählen" : "Choose a file",
            recent = de ? "Zuletzt" : "Recent",
            copied = de ? "Kopiert" : "Copied",
            placed = de ? "In der Zwischenablage des PCs" : "On the computer’s clipboard",
            remote = de ? "Am PC kopiert" : "Copied on the computer",
            drop = de ? "Bild entfernen" : "Remove the picture",
            picture = de ? "Bild" : "Picture",
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private static string PhoneCardIconJson() => JsonSerializer.Serialize(new
    {
        size = Icon("card-size"),
        scale = Icon("zoom-in"),
        quality = Icon("card-gauge"),
        monitor = Icon("monitor"),
        numbers = Icon("card-chart"),
        corner = Icon("card-corner"),
        bar = Icon("card-bar"),
        sound = Icon("volume"),
        safeArea = Icon("card-safe"),
        keyboard = Icon("bar-keyboard"),
        fullscreen = Icon("maximize"),
        whole = Icon("bar-whole"),
        choice = Icon("card-choice"),
        paste = Icon("bar-paste"),
        toComputer = Icon("card-to-computer"),
        toPhone = Icon("card-to-phone"),
        file = Icon("file"),
        pick = Icon("folder"),
        sent = Icon("card-sent"),
        got = Icon("card-got"),
        close = Icon("x"),
    }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    // Part of the phone's rules (HtmlViews.PhoneSheets.cs opens the media query).
    private static string PhoneCardStyles() => $$"""
                    [data-clip-paste] { display: none; }
                    @media {{PhoneQuery}} {
                        /* ---- a line: its sign, its name, its value */
                        .card-rows { display: grid; }
                        .card-row, .card-row:hover {
                            align-items: center;
                            background: none;
                            border: 0;
                            border-radius: 10px;
                            box-shadow: none;
                            color: var(--text);
                            display: flex;
                            font-size: 16px;
                            font-weight: 400;
                            gap: 10px;
                            justify-content: flex-start;
                            margin: 0;
                            min-height: 44px;
                            padding: 0;
                            position: relative;
                            text-align: left;
                            width: 100%;
                        }
                        .card-row > .icon { flex: 0 0 auto; height: 21px; stroke-width: 1.8; width: 21px; }
                        .card-row > .card-row-name { flex: 1 1 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                        .card-row > .card-row-value { flex: 0 1 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                        .card-row > .card-row-value + .icon { color: var(--accent); height: 16px; margin-left: -5px; stroke-width: 2.2; width: 16px; }
                        /* The device's own menu, over the whole line. */
                        .card-row > select { cursor: pointer; font-size: 16px; height: 100%; inset: 0; margin: 0; min-height: 0; opacity: 0; padding: 0; position: absolute; width: 100%; }
                        .card-row:has(> select:focus-visible) { outline: 2px solid var(--accent); outline-offset: 2px; }
                        .card-row > .switch-track { height: 28px; width: 50px; }
                        .card-row > .switch-track::after { height: 22px; width: 22px; }
                        .card-row[aria-checked="true"] > .switch-track::after { transform: translateX(22px); }
                        .card-row.card-row--action { color: var(--accent); }
                        .card-row:disabled { opacity: .45; }

                        /* ---- the display */
                        .resolution-dialog .card-rows > .resolution-scale { gap: 10px; padding-bottom: 6px; }
                        .resolution-dialog .card-rows > .resolution-scale .resolution-scale-head { font-size: 16px; font-weight: 400; gap: 4px 10px; grid-template-columns: 21px 1fr auto; margin: 0; min-height: 44px; }
                        .resolution-dialog .card-rows > .resolution-scale .resolution-scale-head > .icon { height: 21px; stroke-width: 1.8; width: 21px; }
                        .resolution-dialog .card-rows > .resolution-scale .resolution-scale-head span { color: inherit; font-size: inherit; font-weight: inherit; letter-spacing: 0; margin: 0; text-transform: none; }
                        .resolution-dialog .card-rows > .resolution-scale .resolution-scale-head strong { color: var(--muted); font-weight: 400; margin: 0; }
                        .resolution-dialog .card-rows > .resolution-scale .resolution-scale-slider { grid-column: 1 / -1; }

                        /* ---- the clipboard */
                        .clip-panel--card > .dialog-body { gap: 12px; grid-template-columns: minmax(0, 1fr) auto; }
                        .clip-panel--card > .dialog-body > * { grid-column: 1 / -1; }
                        .clip-panel--card .clip-panel-what { font-size: 14px; font-weight: 400; }
                        .clip-panel--card .clip-panel-what:empty { display: none; }
                        .clip-panel--card > .dialog-body > .clip-panel-other { grid-column: 1; }
                        .clip-panel--card .clip-panel-other > span { display: none; }
                        .clip-panel--card .clip-panel-other textarea {
                            background: color-mix(in srgb, var(--text) 7%, transparent);
                            border-color: transparent;
                            border-radius: 12px;
                            field-sizing: content;
                            font-family: inherit;
                            font-size: 16px;
                            max-height: 132px;
                            min-height: 64px;
                            padding: 10px 12px;
                            resize: none;
                        }
                        .clip-panel--card [data-clip-paste] {
                            align-self: start;
                            background: var(--accent);
                            border: 0;
                            border-radius: 999px;
                            color: var(--on-accent, #fff);
                            display: inline-flex;
                            grid-column: 2;
                            height: 44px;
                            justify-content: center;
                            min-height: 44px;
                            padding: 0;
                            width: 52px;
                        }
                        .clip-panel--card [data-clip-paste] .icon { height: 20px; width: 20px; }
                        /* A picture stands where the text would. */
                        .clip-panel--card.clip-panel--picture > .dialog-body > .clip-panel-other { display: none; }
                        .clip-panel--card.clip-panel--picture > .dialog-body > .clip-panel-preview { grid-column: 1; }
                        .clip-panel--card .clip-picture { display: inline-block; position: relative; }
                        .clip-panel--card .clip-picture img { max-height: 132px; }
                        .clip-panel--card .clip-picture button { background: rgb(20 24 22 / 72%); border: 0; border-radius: 50%; color: #fff; height: 32px; justify-content: center; min-height: 32px; min-width: 32px; padding: 0; position: absolute; right: 6px; top: 6px; width: 32px; }
                        .clip-panel--card .clip-picture button::after { content: ''; inset: -6px; position: absolute; }
                        .clip-panel--card .clip-picture button .icon { height: 16px; width: 16px; }
                        .clip-panel--card .card-tiles { display: grid; gap: 10px; grid-template-columns: repeat(auto-fit, minmax(120px, 1fr)); }
                        .clip-panel--card .card-tiles > button {
                            background: color-mix(in srgb, var(--text) 7%, transparent);
                            border: 0;
                            border-radius: 14px;
                            box-shadow: none;
                            color: var(--text);
                            font-size: 15px;
                            font-weight: 600;
                            gap: 8px;
                            justify-content: center;
                            min-height: 46px;
                            padding: 6px 10px;
                        }
                        .clip-panel--card .card-tiles--big > button { flex-direction: column; gap: 6px; min-height: 74px; }
                        .clip-panel--card .card-tiles--big > button .icon { height: 26px; width: 26px; }
                        .clip-panel--card .card-tiles--big > button:not(:disabled) { background: var(--accent); color: var(--on-accent, #fff); }
                        .clip-panel--card .card-tiles > button:disabled { color: var(--muted); opacity: .6; }
                        .clip-panel--card .clip-panel-actions[data-clip-other-actions] { display: grid; gap: 12px; }
                        .clip-panel--card [data-clip-history] { gap: 0; }
                        .clip-panel--card [data-clip-history] h3 { font-size: 15px; font-weight: 600; margin: 4px 0; }
                        .clip-panel--card [data-clip-history] .card-row > .icon { color: var(--accent); height: 18px; width: 18px; }
                        .clip-panel--card [data-clip-history] .card-row[data-clip-from="pc"] > .icon,
                        .clip-panel--card [data-clip-history] a.card-row > .icon { color: var(--warning, #d9822b); }
                        .clip-panel--card [data-clip-history] h3:not(:first-child) { margin-top: 14px; }
                        .clip-panel--card .card-thumb { border-radius: 8px; flex: 0 0 auto; height: 44px; margin: 4px 0; max-width: 96px; object-fit: cover; }
                        .clip-panel--card a.card-row { text-decoration: none; }
                        .clip-panel--card [data-clip-history] .card-row > time { color: var(--muted); flex: 0 0 auto; font-size: 13px; font-variant-numeric: tabular-nums; }
                    }
        """;

    // Part of the shell's script, beside the areas of a desk (it uses both dialogs and what fills them).
    private static string PhoneCardScript(HttpContext context) => $$"""
                // ---- The two cards of a session on a phone (HtmlViews.PhoneCards.cs) -----------------
                const cardText = {{PhoneCardTextJson(context)}};
                const cardIcons = {{PhoneCardIconJson()}};

                function cardLine(tag, icon, label) {
                    const row = document.createElement(tag);
                    row.className = 'card-row';
                    row.innerHTML = (cardIcons[icon] || '') + '<span class="card-row-name"></span>';
                    row.querySelector('.card-row-name').textContent = label;
                    if (tag === 'button') {
                        row.type = 'button';
                    }
                    return row;
                }
                // One of several: the value at the end of the line, the choice in the device's own menu.
                function cardChoice(key, icon, label, items, value, onPick) {
                    const row = cardLine('label', icon, label);
                    row.dataset.card = key;
                    const now = items.find(item => item.value === value) || items[0];
                    const shown = document.createElement('span');
                    shown.className = 'card-row-value';
                    shown.textContent = now.title || now.label;
                    const select = document.createElement('select');
                    select.setAttribute('aria-label', label);
                    items.forEach(item => select.add(new Option(item.label, item.value, false, item === now)));
                    select.addEventListener('change', () => onPick(select.value));
                    row.append(shown);
                    row.insertAdjacentHTML('beforeend', cardIcons.choice);
                    row.append(select);
                    return row;
                }
                function cardSwitch(key, icon, label, on, onToggle) {
                    const row = cardLine('button', icon, label);
                    row.dataset.card = key;
                    row.setAttribute('role', 'switch');
                    row.setAttribute('aria-checked', on ? 'true' : 'false');
                    row.insertAdjacentHTML('beforeend', '<span class="switch-track" aria-hidden="true"></span>');
                    row.addEventListener('click', () => {
                        const now = row.getAttribute('aria-checked') !== 'true';
                        row.setAttribute('aria-checked', now ? 'true' : 'false');
                        onToggle(now);
                    });
                    return row;
                }

                // Where the bar stands, and full screen where a browser has it - for every kind of picture.
                function phoneBarLine(after) {
                    return cardChoice('bar', 'bar', uiText.barPlace, [{ value: 'beside', label: uiText.barBeside }, { value: 'over', label: uiText.barOver }],
                        phoneBarBeside() ? 'beside' : 'over', value => {
                            keepOnDevice('matgate.phone.bar', value);
                            updateTabActions();
                            window.dispatchEvent(new CustomEvent('matgate:bar'));
                            after();
                        });
                }
                function phoneFullscreenLine() {
                    if (!phoneFullscreen()) {
                        return [];
                    }
                    return [cardSwitch('fullscreen', 'fullscreen', uiText.fullscreen || 'Fullscreen', !!(document.fullscreenElement || document.webkitFullscreenElement), () => {
                        toggleFullscreen(document.documentElement).catch(() => { });
                        closeResolutionDialog();
                    })];
                }
                function keepOnDevice(key, value) {
                    try {
                        localStorage.setItem(key, value);
                    }
                    catch {
                        // No storage: it stays as it is.
                    }
                }
                // Another kind of picture (Guacamole) keeps its own choices; the end of its dialog is the phone's.
                function addPhoneLines(box) {
                    if (!phoneBar() || !box) {
                        return;
                    }
                    const rows = document.createElement('div');
                    rows.className = 'card-rows';
                    rows.append(phoneBarLine(openResolutionDialog), ...phoneFullscreenLine());
                    box.append(rows);
                }

                function openPhoneDisplay(screen) {
                    const api = screen.api;
                    const state = api.state();
                    const again = () => openPhoneDisplay(screen);
                    const rows = document.createElement('div');
                    rows.className = 'card-rows';
                    const sizes = state.resolutionOptions || [];
                    if (sizes.length > 1) {
                        rows.append(cardChoice('resolution', 'size', uiText.sizeHeading, sizes, state.resolution, value => { api.setResolution(value); again(); }));
                    }
                    if (typeof api.setScale === 'function' && state.resizable !== false && state.resolution === 'auto') {
                        const scale = screenScale(api, state, again);
                        scale.querySelector('.resolution-scale-head').insertAdjacentHTML('afterbegin', cardIcons.scale);
                        rows.append(scale);
                    }
                    const qualities = state.qualities || [];
                    if (qualities.length > 1) {
                        rows.append(cardChoice('quality', 'quality', state.texts?.quality || 'Quality', qualities, (qualities.find(item => item.active) || {}).value, value => { api.setQuality(value); again(); }));
                    }
                    const monitors = state.monitors || [];
                    if (monitors.length > 1) {
                        rows.append(cardChoice('monitor', 'monitor', state.texts?.monitor || 'Monitor', monitors, (monitors.find(item => item.active) || {}).value, value => { api.setMonitor(value); again(); }));
                    }
                    if (typeof api.setPerf === 'function') {
                        const names = state.texts?.perfSizes || ['Small', 'Medium', 'Large'];
                        const numbers = cardChoice('numbers', 'numbers', cardText.numbers,
                            [{ value: 'off', label: cardText.off }, ...['small', 'medium', 'large'].map((value, index) => ({ value, label: names[index] }))],
                            state.perf ? state.perfSize : 'off', value => {
                                if (value !== 'off') {
                                    api.setPerfSize?.(value);
                                }
                                api.setPerf(value !== 'off');
                                again();
                            });
                        numbers.dataset.perf = state.perf ? '1' : '0';
                        rows.append(numbers);
                        if (state.perf && typeof api.setPerfPosition === 'function') {
                            const places = state.texts?.perfPlaces || ['Top left', 'Top right', 'Bottom left', 'Bottom right'];
                            rows.append(cardChoice('corner', 'corner', cardText.corner,
                                ['top-left', 'top-right', 'bottom-left', 'bottom-right'].map((value, index) => ({ value, label: places[index] })),
                                state.perfAt, value => { api.setPerfPosition(value); again(); }));
                        }
                    }
                    rows.append(phoneBarLine(again));
                    if (state.canSound !== false && typeof api.toggleSound === 'function') {
                        rows.append(cardSwitch('sound', 'sound', uiText.soundSwitch, !!state.sound, () => api.toggleSound()));
                    }
                    const free = phoneInsets();
                    if (free.top + free.right + free.bottom + free.left > 0) {
                        rows.append(cardSwitch('safe-area', 'safeArea', cardText.safeArea, phoneSafeArea(), on => {
                            keepOnDevice('matgate.phone.safeArea', on ? '1' : '0');
                            updateTabActions();
                        }));
                    }
                    if (state.touch && typeof api.setKeyboardResize === 'function') {
                        const keyboard = cardSwitch('keyboard', 'keyboard', cardText.keyboard, !!state.keyboardResize, on => {
                            api.setKeyboardResize(on);
                            keyboard.dataset.keyboardResize = on ? '1' : '0';
                        });
                        keyboard.dataset.keyboardResize = state.keyboardResize ? '1' : '0';
                        rows.append(keyboard);
                    }
                    rows.append(...phoneFullscreenLine());
                    if (typeof api.wholePicture === 'function') {
                        const whole = cardLine('button', 'whole', uiText.wholePicture);
                        whole.classList.add('card-row--action');
                        whole.dataset.card = 'whole';
                        whole.addEventListener('click', () => {
                            api.wholePicture();
                            closeResolutionDialog();
                        });
                        rows.append(whole);
                    }
                    resolutionOptions.replaceChildren(rows);
                    resolutionExtra?.replaceChildren();
                    resolutionDialog.classList.remove('hidden');
                }

                // The strips at the screen's edges that belong to the device: the island, the round corners, the way home.
                // Only the stylesheet knows them - measured by an element.
                function phoneInsets() {
                    const probe = document.createElement('div');
                    probe.style.cssText = 'position:fixed;visibility:hidden;padding:env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom) env(safe-area-inset-left)';
                    document.body.appendChild(probe);
                    const box = getComputedStyle(probe);
                    const free = { top: parseFloat(box.paddingTop) || 0, right: parseFloat(box.paddingRight) || 0, bottom: parseFloat(box.paddingBottom) || 0, left: parseFloat(box.paddingLeft) || 0 };
                    probe.remove();
                    return free;
                }
                function phoneSafeArea() {
                    try {
                        return localStorage.getItem('matgate.phone.safeArea') !== '0';
                    }
                    catch {
                        return true;
                    }
                }
                // The picture on the whole screen: its numbers keep clear of those strips (inside a frame the device's
                // values are not known).
                function placePhoneNumbers(whole) {
                    const page = activeTabId ? null : (shellTabs.get(activeShellTabId) || {}).iframe;
                    try {
                        const style = page && page.contentDocument && page.contentDocument.documentElement.style;
                        if (style) {
                            const free = whole ? phoneInsets() : { top: 0, right: 0, bottom: 0, left: 0 };
                            const beside = document.documentElement.dataset.barAt === 'beside';
                            const side = document.documentElement.dataset.barSide === '1';
                            style.setProperty('--shell-top', (beside && !side ? 0 : free.top) + 'px');
                            style.setProperty('--shell-right', free.right + 'px');
                            style.setProperty('--shell-bottom', free.bottom + 'px');
                            style.setProperty('--shell-left', (side ? 0 : free.left) + 'px');
                        }
                    }
                    catch {
                        // Not a page of MatGate's own.
                    }
                }

                // ---- the clipboard
                let cardPicture = null; // what was pasted in and is a picture (readClipboardContent)
                function setCardPicture(found) {
                    const preview = clipPanel.querySelector('[data-clip-preview]');
                    const old = preview.querySelector('.clip-picture');
                    if (old) {
                        URL.revokeObjectURL(old.querySelector('img').src);
                        old.remove();
                    }
                    cardPicture = found;
                    clipPanel.classList.toggle('clip-panel--picture', !!found);
                    if (found) {
                        const box = document.createElement('div');
                        box.className = 'clip-picture';
                        const image = document.createElement('img');
                        image.src = URL.createObjectURL(found.image.blob);
                        image.alt = describeClip(found);
                        const drop = document.createElement('button');
                        drop.type = 'button';
                        drop.innerHTML = cardIcons.close;
                        drop.setAttribute('aria-label', cardText.drop);
                        drop.addEventListener('click', () => {
                            setCardPicture(null);
                            refreshPhoneClip();
                        });
                        box.append(image, drop);
                        preview.prepend(box);
                    }
                }
                const cardPastesAfter = () => {
                    try {
                        return localStorage.getItem('matgate.phone.pasteAfter') !== '0';
                    }
                    catch {
                        return true;
                    }
                };
                const cardDevice = () => /iPhone/.test(navigator.userAgent) ? cardText.toIPhone
                    : /iPad/.test(navigator.userAgent) || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1) ? cardText.toIPad : cardText.toPhone;

                async function pasteIntoCard(quietly) {
                    const what = clipPanel.querySelector('[data-clip-what]');
                    const field = clipPanel.querySelector('[data-clip-text]');
                    try {
                        const found = await readClipboardContent();
                        showClipState(found);
                        what.textContent = '';
                        const target = clipTarget();
                        if (found.image && !found.text && target && (target.pasteImage || target.pasteFiles)) {
                            setCardPicture(found);
                        }
                        else if (found.text) {
                            setCardPicture(null);
                            field.value = found.text;
                        }
                        else if (!quietly) {
                            what.textContent = uiText.clipEmpty || 'The clipboard is empty.';
                        }
                    }
                    catch {
                        if (!quietly) {
                            what.textContent = uiText.clipDeniedTouch;
                            field.focus();
                        }
                    }
                    refreshPhoneClip();
                }

                // Open already: what can be done now - after typing, after something new came from the computer.
                function refreshPhoneClip() {
                    const target = clipPanel && clipPanel.classList.contains('clip-panel--card') && !clipPanel.classList.contains('hidden') ? clipTarget() : null;
                    if (!target) {
                        return;
                    }
                    const field = clipPanel.querySelector('[data-clip-text]');
                    const clips = target.clips ? target.clips() : [];
                    const has = !!cardPicture || !!field.value;
                    const set = (action, enabled) => {
                        const button = clipPanel.querySelector('[data-clip-action="' + action + '"]');
                        if (button) {
                            button.disabled = !enabled;
                        }
                    };
                    set('text', has);
                    set('keys', !cardPicture && !!field.value);
                    set('file', has);
                    const files = target.remoteFiles ? target.remoteFiles() : [];
                    const picture = target.remotePicture ? target.remotePicture() : null;
                    set('fetch', !!newestOfComputer(target));
                    const box = clipPanel.querySelector('[data-clip-history]');
                    const mark = 'card:' + clips.map(item => item.id).join(',') + ':' + (picture ? picture.at : '') + ':' + files.map(file => file.url || file.name).join();
                    if (box.dataset.shown === mark) {
                        return;
                    }
                    box.dataset.shown = mark;
                    box.querySelectorAll('.card-thumb').forEach(old => URL.revokeObjectURL(old.src));
                    box.hidden = !clips.length && !files.length && !picture;
                    const title = text => {
                        const head = document.createElement('h3');
                        head.textContent = text;
                        return head;
                    };
                    const when = at => {
                        const time = document.createElement('time');
                        time.textContent = new Date(at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
                        return time;
                    };
                    // What was copied on the computer and is no text: the picture onto this device's clipboard, a file as a download.
                    const there = files.map(file => {
                        const row = cardLine(file.url ? 'a' : 'span', file.url ? 'got' : 'pick', file.name);
                        row.dataset.clipRemoteFile = file.name;
                        if (file.url) {
                            row.href = file.url;
                            row.download = file.name.split('/').pop();
                            const size = document.createElement('time');
                            size.textContent = clipSize(file.size);
                            row.append(size);
                        }
                        return row;
                    });
                    if (picture) {
                        const row = cardLine('button', '', cardText.picture);
                        row.dataset.clipRemotePicture = '';
                        const thumb = document.createElement('img');
                        thumb.className = 'card-thumb';
                        thumb.alt = '';
                        thumb.src = URL.createObjectURL(picture.blob);
                        row.prepend(thumb);
                        row.append(when(picture.at));
                        row.addEventListener('click', () => fetchPicture(picture.blob));
                        there.push(row);
                    }
                    box.replaceChildren(...(there.length ? [title(cardText.remote), ...there] : []), ...(clips.length ? [title(cardText.recent)] : []), ...clips.map(item => {
                        const row = cardLine('button', item.from === 'pc' ? 'got' : 'sent', item.text.trim().replace(/\s*\n\s*/g, ' ⏎ ').slice(0, 160));
                        row.dataset.clipFrom = item.from;
                        row.append(when(item.at));
                        row.addEventListener('click', () => {
                            if (item.from === 'pc') {
                                fetchClip(item.text);
                                return;
                            }
                            setCardPicture(null);
                            field.value = item.text;
                            refreshPhoneClip();
                        });
                        return row;
                    }));
                }
                // What "onto the phone" brings: what was copied over there last. Files are there only while they are the last.
                const isPicture = file => !!file.url && /\.(png|jpe?g|gif|bmp|webp|heic)$/i.test(file.name);
                function newestOfComputer(target) {
                    const files = target.remoteFiles ? target.remoteFiles() : [];
                    if (files.length) {
                        return files.length === 1 && files[0].url ? { file: files[0] } : null;
                    }
                    const text = (target.clips ? target.clips() : []).find(item => item.from === 'pc');
                    const picture = target.remotePicture ? target.remotePicture() : null;
                    return picture && (!text || picture.at >= text.at) ? { picture } : text ? { text } : null;
                }
                // A picture onto this device's clipboard, which takes PNG only. A picture that has to come first is handed over as a
                // promise: Safari allows it only within the tap.
                async function fetchPicture(blob) {
                    try {
                        await navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })]);
                    }
                    catch {
                        return false;
                    }
                    closeClipPanel();
                    showClipNote(cardText.copied);
                    return true;
                }
                async function pictureOf(file) {
                    const answer = await fetch(file.url);
                    if (!answer.ok) {
                        throw new Error('gone');
                    }
                    // It comes as plain bytes, and is decoded only when it says that it is a picture.
                    const type = 'image/' + file.name.split('.').pop().toLowerCase().replace('jpg', 'jpeg');
                    const image = await createImageBitmap(new Blob([await answer.arrayBuffer()], { type }));
                    const sheet = document.createElement('canvas');
                    sheet.width = image.width;
                    sheet.height = image.height;
                    sheet.getContext('2d').drawImage(image, 0, 0);
                    return await new Promise((done, failed) => sheet.toBlob(blob => blob ? done(blob) : failed(new Error('png')), 'image/png'));
                }
                async function fetchNewest(target) {
                    const newest = newestOfComputer(target);
                    if (newest?.text) {
                        await fetchClip(newest.text.text);
                    }
                    else if (newest?.picture) {
                        await fetchPicture(newest.picture.blob);
                    }
                    else if (newest?.file && !(isPicture(newest.file) && await fetchPicture(pictureOf(newest.file)))) {
                        clipPanel.querySelector('[data-clip-remote-file]')?.click();
                    }
                }
                async function fetchClip(text) {
                    if (await window.MatgateCopyText?.(text)) {
                        closeClipPanel();
                        showClipNote(cardText.copied);
                    }
                }

                // How a session's clipboard looks on a phone. False: nothing in front to take it.
                function openPhoneClip() {
                    const target = clipTarget();
                    if (!target) {
                        return false;
                    }
                    const find = name => clipPanel.querySelector('[data-clip-' + name + ']');
                    const field = find('text');
                    clipPanel.classList.add('clip-panel--card');
                    if (clipPanel.parentElement !== document.body) {
                        document.body.appendChild(clipPanel);
                    }
                    find('what').textContent = '';
                    find('preview').replaceChildren();
                    find('actions').replaceChildren();
                    setCardPicture(null);
                    field.value = '';
                    field.placeholder = cardText.field;
                    field.setAttribute('aria-label', cardText.field);
                    field.oninput = refreshPhoneClip;
                    find('paste').onclick = () => pasteIntoCard(false);

                    const lines = [];
                    const button = (action, icon, label, run) => {
                        const item = clipAction(label, cardIcons[icon], run, false, action);
                        return item;
                    };
                    const tiles = (big, ...items) => {
                        const row = document.createElement('div');
                        row.className = 'card-tiles' + (big ? ' card-tiles--big' : '');
                        row.append(...items);
                        return row;
                    };
                    const sentFiles = files => (!asked || cardPastesAfter() ? uiText.clipPasted || 'Pasted' : cardText.placed) + ': ' + files.map(file => file.name).join(', ');
                    const asked = !!target.setText; // the computer has a clipboard of its own, and pasting there can be left out
                    const send = t => {
                        const paste = !asked || cardPastesAfter();
                        if (cardPicture) {
                            return imageFile(cardPicture, 'png').then(file => {
                                (t.pasteImage || (picture => t.pasteFiles([picture], paste)))(file, paste);
                                return paste ? undefined : cardText.placed;
                            });
                        }
                        if (asked) {
                            t.setText(field.value, paste);
                        }
                        else {
                            t.pasteText(field.value);
                        }
                        return paste ? undefined : cardText.placed;
                    };
                    lines.push(tiles(true,
                        button('text', 'toComputer', asked ? cardText.toComputer : cardText.insert, send),
                        ...(target.clips ? [button('fetch', 'toPhone', cardDevice(), t => {
                            fetchNewest(t);
                            return false;
                        })] : [])));
                    if (asked) {
                        const after = cardLine('button', '', cardText.pasteAfter);
                        after.dataset.card = 'paste-after';
                        after.setAttribute('role', 'switch');
                        after.setAttribute('aria-checked', cardPastesAfter() ? 'true' : 'false');
                        after.insertAdjacentHTML('beforeend', '<span class="switch-track" aria-hidden="true"></span>');
                        after.addEventListener('click', () => {
                            const on = after.getAttribute('aria-checked') !== 'true';
                            after.setAttribute('aria-checked', on ? 'true' : 'false');
                            keepOnDevice('matgate.phone.pasteAfter', on ? '1' : '0');
                        });
                        lines.push(after);
                    }
                    const type = target.typeKeys || target.typeText;
                    if (type) {
                        lines.push(tiles(false, button('keys', 'keyboard', cardText.keys, () => { type(field.value); })));
                    }
                    if (target.pasteFiles) {
                        lines.push(tiles(false,
                            button('file', 'file', cardText.asFile, async t => {
                                const file = cardPicture ? await imageFile(cardPicture, 'png') : textFile(field.value);
                                t.pasteFiles([file], !asked || cardPastesAfter());
                                return sentFiles([file]);
                            }),
                            button('pick', 'pick', cardText.pick, () => { find('file').click(); return false; })));
                    }
                    find('other-actions').replaceChildren(...lines);
                    find('file').onchange = () => {
                        const files = Array.from(find('file').files || []);
                        find('file').value = '';
                        const t = clipTarget();
                        if (files.length && t && t.pasteFiles) {
                            t.pasteFiles(files, !asked || cardPastesAfter());
                            closeClipPanel();
                            showClipNote(sentFiles(files));
                            t.focus();
                        }
                    };
                    find('history').dataset.shown = '';
                    clipPanel.classList.remove('hidden');
                    clipPanel.setAttribute('aria-modal', 'true');
                    refreshPhoneClip();
                    // Read by itself only where the browser allows it without asking; else there is the button for it.
                    if (navigator.permissions && navigator.permissions.query) {
                        navigator.permissions.query({ name: 'clipboard-read' }).then(permission => {
                            if (permission.state === 'granted' && !field.value) {
                                pasteIntoCard(true);
                            }
                        }).catch(() => { });
                    }
                    return true;
                }

        """;
}
