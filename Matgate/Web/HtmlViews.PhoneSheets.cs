namespace Matgate.Web;

// Sheets on a phone, as the MatGate app has them (owner 24.12.2026: "PWA und App angleichen"): what is asked for or shown on
// top of a page comes from below, as high as it needs to be, and the page stays in sight behind it.
//
//   .credential-dialog      a dialog: a sheet from below. The display dialog of a session is a card at the bar instead, so that
//                           the picture stays visible while its size changes. The file manager's dialog keeps the whole screen.
//   .menu-sheet             a menu of the page (the file manager's, the choice of a kind): a sheet from below
//   .menu-pop               a menu of one thing (a connection, a file): a small one at that thing
//   .mobile-tab-sheet       what is open, as cards: a sheet over nearly everything
//   .sheet-dim              what lies behind them; a touch on it is "no" or "close" - except where something was typed
//   .phone-strip            at the very top of the page: iOS paints the row of the clock and the island of an installed app in the
//                           colour of what is fixed at the page's upper edge - if that is higher than ten pixels and six of them
//                           are on the page. The others lie above it, and a picture begins below the six. Neither theme-color
//                           nor the background of the page is asked once the app runs (measured on iOS 27, 24.12.2026).
public sealed partial class HtmlViews
{
    private static string PhoneSheetStyles() => $$"""
                    .sheet-dim, .phone-strip { display: none; }
                    @media {{PhoneQuery}} {
                        /* ---- a dialog, from below. It ends where the keyboard begins (updateViewportHeight). */
                        .credential-dialog:not(.file-area-dialog) {
                            border: 0;
                            border-radius: 24px 24px 0 0;
                            bottom: var(--matgate-viewport-bottom, 0px);
                            box-shadow: 0 -6px 40px rgb(0 0 0 / 18%);
                            height: auto;
                            left: 0;
                            margin: 0 auto;
                            max-height: calc(var(--matgate-viewport-height, 100dvh) - 12px - env(safe-area-inset-top));
                            max-width: 560px;
                            position: fixed;
                            right: 0;
                            top: auto;
                            transform: none;
                            width: 100%;
                            z-index: 62;
                        }
                        .credential-dialog.confirm-dialog { z-index: 64; }
                        .credential-dialog:not(.file-area-dialog).hidden { transform: translateY(32px); }
                        @starting-style {
                            .credential-dialog:not(.file-area-dialog):not(.hidden) { opacity: 0; transform: translateY(32px); }
                        }
                        .credential-dialog:not(.file-area-dialog) > .dialog-body { padding: 6px calc(20px + env(safe-area-inset-right)) 18px calc(20px + env(safe-area-inset-left)); }
                        .credential-dialog:not(.file-area-dialog) > .dialog-body:last-child { padding-bottom: calc(18px + env(safe-area-inset-bottom)); }
                        .credential-dialog:not(.file-area-dialog) > .dialog-foot { background: none; border-top: 0; padding: 4px 20px calc(16px + env(safe-area-inset-bottom)); }
                        .credential-dialog:not(.file-area-dialog) > .dialog-foot > button { border-radius: 14px; min-height: 48px; }
                        .clipboard-dialog textarea { min-height: 140px; }

                        /* ---- the head of a sheet: the handle, what it is, the way back. It can be pulled down. */
                        :is(.credential-dialog:not(.file-area-dialog) > .dialog-head, .menu-sheet:not(.shell-burger-panel) > .menu-sheet-head, .mobile-tab-sheet > .mobile-tab-sheet-head) {
                            background: none;
                            border-bottom: 0;
                            min-height: 62px;
                            padding: 16px 12px 4px 20px;
                            position: relative;
                            touch-action: none;
                        }
                        :is(.credential-dialog:not(.file-area-dialog) > .dialog-head, .menu-sheet:not(.shell-burger-panel) > .menu-sheet-head, .mobile-tab-sheet > .mobile-tab-sheet-head)::before {
                            background: color-mix(in srgb, var(--text) 24%, transparent);
                            border-radius: 99px;
                            content: '';
                            height: 5px;
                            left: calc(50% - 18px);
                            position: absolute;
                            top: 6px;
                            width: 36px;
                        }
                        :is(.credential-dialog:not(.file-area-dialog) > .dialog-head h2, .menu-sheet:not(.shell-burger-panel) > .menu-sheet-head strong) { font-size: 20px; font-weight: 700; }
                        /* A round mark in a target a thumb hits. */
                        :is(.credential-dialog:not(.file-area-dialog) > .dialog-head > .dialog-x, .menu-sheet:not(.shell-burger-panel) > .menu-sheet-head > .menu-sheet-close, .mobile-tab-sheet .mobile-tab-sheet-head .mobile-tab-sheet-close, .mobile-tab-sheet .mobile-tab-sheet-head .mobile-tab-sheet-close:hover) {
                            background: radial-gradient(circle, color-mix(in srgb, var(--text) 9%, transparent) 15.5px, transparent 16px);
                            border: 0;
                            border-radius: 50%;
                            color: var(--muted);
                            font-size: 21px;
                            height: 44px;
                            min-height: 44px;
                            min-width: 44px;
                            width: 44px;
                        }

                        /* ---- the display dialog: a card at the bar, the picture beside it. A touch beside it closes it. */
                        .credential-dialog.resolution-dialog {
                            border-radius: 24px;
                            bottom: auto;
                            box-shadow: 0 8px 44px rgb(0 0 0 / 30%);
                            left: auto;
                            margin: 0;
                            max-height: calc(var(--matgate-viewport-height, 100dvh) - var(--phone-bar-end, 100px) - 10px);
                            right: calc(10px + env(safe-area-inset-right));
                            top: var(--phone-bar-end, 100px);
                            width: min(356px, calc(100% - 20px));
                        }
                        .credential-dialog.resolution-dialog > :is(.dialog-head, .dialog-foot) { display: none; }
                        .credential-dialog.resolution-dialog > .dialog-body { padding: 8px 18px; }
                        .credential-dialog.resolution-dialog:not(.file-area-dialog).hidden { transform: scale(.96); }

                        /* ---- a menu of the page, from below */
                        .toolbar-menu-panel.menu-sheet:not(.shell-burger-panel) {
                            border-radius: 24px 24px 0 0;
                            bottom: var(--matgate-viewport-bottom, 0px);
                            box-shadow: 0 -6px 40px rgb(0 0 0 / 18%);
                            margin: 0 auto;
                            max-height: calc(var(--matgate-viewport-height, 100dvh) - 12px - env(safe-area-inset-top));
                            max-width: 560px;
                            padding: 0 env(safe-area-inset-right) calc(8px + env(safe-area-inset-bottom)) env(safe-area-inset-left);
                            top: auto;
                            z-index: 66;
                        }
                        /* In an open dialog of the browser's own nothing of the page lies between: it dims by itself. */
                        dialog[open] .toolbar-menu-panel.menu-sheet { box-shadow: 0 0 0 200vmax rgb(10 14 12 / 36%); }
                        .menu-sheet:not(.shell-burger-panel) > .menu-sheet-head { background: var(--surface); position: sticky; }
                        .menu-sheet:not(.shell-burger-panel) .toolbar-menu-item { padding-inline: 20px; }

                        /* ---- a menu of one thing, at that thing */
                        .toolbar-menu-panel.menu-pop {
                            background: var(--surface);
                            border: 0;
                            border-radius: 20px;
                            bottom: auto;
                            box-shadow: 0 8px 44px rgb(0 0 0 / 26%), 0 0 0 1px color-mix(in srgb, var(--text) 6%, transparent);
                            display: grid;
                            gap: 0;
                            max-height: calc(100dvh - 20px);
                            max-width: min(300px, calc(100vw - 20px));
                            min-width: 230px;
                            overflow-y: auto;
                            overscroll-behavior: contain;
                            padding: 6px 0;
                            position: fixed;
                            right: auto;
                            width: max-content;
                            z-index: 66;
                        }
                        .menu-pop[hidden] { display: none; }
                        .menu-pop .toolbar-menu-item {
                            background: transparent;
                            border: 0;
                            border-radius: 0;
                            color: var(--text);
                            font-size: 16px;
                            font-weight: 400;
                            gap: 12px;
                            justify-content: flex-start;
                            min-height: 46px;
                            padding: 6px 18px;
                            text-align: left;
                            white-space: normal;
                            width: 100%;
                        }
                        .menu-pop .toolbar-menu-item .icon { color: var(--accent); flex: 0 0 auto; height: 20px; width: 20px; }
                        .menu-pop .toolbar-menu-item.danger, .menu-pop .toolbar-menu-item.danger .icon { color: var(--danger); }
                        .menu-pop .toolbar-menu-item:disabled { opacity: .45; }
                        .menu-pop .toolbar-menu-item:not(:disabled):active { background: var(--hover-strong-bg); }
                        .menu-pop .toolbar-menu-separator { background: var(--line); height: 1px; margin: 6px 18px; }

                        /* ---- what is open, as cards */
                        .mobile-tab-menu-panel.mobile-tab-sheet {
                            border-radius: 24px 24px 0 0;
                            box-shadow: 0 -6px 40px rgb(0 0 0 / 18%);
                            padding-top: 0;
                            top: calc(10px + env(safe-area-inset-top));
                            z-index: 60;
                        }
                        .mobile-tab-sheet > .mobile-tab-sheet-head { padding: 16px 0 4px 6px; }
                        .mobile-tab-sheet .mobile-tab-item, .mobile-tab-sheet .mobile-tab-item.active { border-radius: 18px; }
                        .mobile-tab-sheet .mobile-tab-item--add { border-style: solid; }

                        /* ---- what lies behind */
                        body:has(> :is(.credential-dialog:not(.hidden):not(.file-area-dialog), .menu-sheet:not([hidden]):not(.shell-burger-panel), .menu-pop:not([hidden]), .mobile-tab-sheet[style*="flex"])) > .sheet-dim {
                            background: rgb(10 14 12 / 36%);
                            display: block;
                            inset: 0;
                            position: fixed;
                            touch-action: none;
                            z-index: 58;
                        }
                        body:has(> :is(.credential-dialog.resolution-dialog:not(.hidden), .clip-panel--card:not(.hidden), .menu-pop:not([hidden]))) > .sheet-dim { background: transparent; }
                        /* Asked for from inside another one: that one steps back as well. */
                        body:has(> .confirm-dialog:not(.hidden)) > .sheet-dim { z-index: 63; }

                        /* ---- the connections: a page of the app's kind - its name, the search, and white groups on the page's ground */
                        .server-manager { background: var(--bg); padding-bottom: 0; }
                        .server-manager-head { justify-content: space-between; }
                        .server-manager-title { color: var(--text); display: block; font-size: 28px; font-weight: 800; letter-spacing: -.01em; padding-top: 4px; text-transform: none; }
                        .server-manager-head .tab-action-button.server-manager-close { border-radius: 50%; background: var(--surface); border-color: transparent; }
                        .server-manager-search { margin: 4px 16px 6px; }
                        .server-manager-search input:not([type="checkbox"]):not([type="radio"]) { background: var(--surface); border-color: transparent; border-radius: 14px; min-height: 46px; }
                        .server-manager-tree { gap: 0; padding: 0 16px calc(24px + env(safe-area-inset-bottom)); }
                        .server-manager-folder { border-radius: 10px; color: var(--muted); font-size: 15px; font-weight: 600; margin-top: 12px; min-height: 40px; padding-left: calc(4px + var(--depth, 0) * 14px); padding-right: 8px; }
                        .server-manager-item {
                            background: var(--surface);
                            border-radius: 0;
                            margin-left: calc(var(--depth, 0) * 14px);
                            min-height: 60px;
                            padding: 8px 10px 8px 14px;
                            position: relative;
                        }
                        .server-manager-item:is(:first-child, .server-manager-folder + *) { border-top-left-radius: 18px; border-top-right-radius: 18px; }
                        .server-manager-item:is(:last-child, :has(+ .server-manager-folder)) { border-bottom-left-radius: 18px; border-bottom-right-radius: 18px; }
                        .server-manager-item + .server-manager-item::before { background: var(--line); content: ''; height: 1px; left: 64px; position: absolute; right: 0; top: 0; }
                        .server-manager-item > .server-manager-item-icon {
                            /* the same surface as the sign on a card (HtmlViews.cs) */
                            --kind: var(--proto, var(--accent));
                            background: linear-gradient(145deg, light-dark(color-mix(in oklab, var(--kind) 84%, #fff), color-mix(in oklab, var(--kind) 82%, #000)), light-dark(color-mix(in oklab, var(--kind) 90%, #000), color-mix(in oklab, var(--kind) 62%, #000)));
                            border-radius: 9px;
                            color: #fff;
                            height: 36px;
                            width: 36px;
                        }
                        .server-manager-item > .server-manager-item-icon > .icon { height: 20px; width: 20px; }
                        .server-manager-item .server-manager-item-icon .server-icon-tag { background: #fff; color: var(--proto, var(--accent)); }
                        .server-manager-item .server-manager-item-text strong { font-size: 16px; font-weight: 600; }
                        .server-manager-item .server-manager-item-text small { font-size: 13px; }
                        .server-manager-item .server-manager-grip { opacity: .4; }
                    }

                    /* ---- the row of the clock: the colour of what is below it */
                    @media (display-mode: standalone) and (orientation: portrait), (display-mode: fullscreen) and (orientation: portrait) {
                        html[data-phone="1"] { --strip: var(--bg); }
                        html[data-phone="1"][data-session] { --strip: #000; }
                        html[data-phone="1"][data-session][data-bar-at="beside"] { --strip: var(--bar-surface); }
                        html[data-phone="1"][data-session]:not([data-bar-at="beside"]) body { padding-top: max(6px, env(safe-area-inset-top)); }
                        html[data-phone="1"][data-session="screen"][data-safe-area="0"]:not([data-bar-at="beside"]) body { padding-top: 6px; }
                        html[data-phone="1"] .phone-strip {
                            background: var(--strip);
                            display: block;
                            height: 26px;
                            left: 0;
                            pointer-events: none;
                            position: fixed;
                            right: 0;
                            top: -20px;
                            z-index: 90;
                        }
                        html[data-phone="1"] body:has(> :is(.credential-dialog:not(.hidden):not(.file-area-dialog):not(.resolution-dialog):not(.clip-panel--card), .menu-sheet:not([hidden]):not(.shell-burger-panel), .mobile-tab-sheet[style*="flex"])) > .phone-strip { background: color-mix(in srgb, var(--strip) 64%, rgb(10 14 12)); }
                    }
        """;

    // Part of the layout's script, before its menus (it uses closeSheet).
    private static string PhoneSheetScript() => $$"""
                        // ---- Sheets on a phone (HtmlViews.PhoneSheets.cs) ----------------------------------
                        const phoneSheets = window.matchMedia('{{PhoneQuery}}');
                        const sheetDim = document.createElement('div');
                        sheetDim.className = 'sheet-dim';
                        sheetDim.setAttribute('aria-hidden', 'true');
                        const phoneStrip = document.createElement('div');
                        phoneStrip.className = 'phone-strip';
                        phoneStrip.setAttribute('aria-hidden', 'true');
                        document.body.append(sheetDim, phoneStrip);
                        // Inside the shell a dialog lies beneath the header and moves with whatever holds it: on a phone
                        // the dialogs stand under <body>. Once, before any of them is open: moved later it would lose
                        // the focus, and the keyboard with it.
                        const placeSheets = () => {
                            if (phoneSheets.matches) {
                                document.querySelectorAll('.credential-dialog:not(.file-area-dialog)').forEach(dialog => {
                                    if (dialog.parentElement !== document.body && !dialog.parentElement.closest('form, dialog')) {
                                        document.body.appendChild(dialog);
                                    }
                                });
                            }
                        };
                        placeSheets();
                        phoneSheets.addEventListener('change', placeSheets);
                        // Where the bar ends is where the display dialog begins.
                        const displayCard = document.getElementById('resolution-dialog');
                        if (displayCard) {
                            const placeDisplayCard = () => {
                                const bar = phoneSheets.matches && !displayCard.classList.contains('hidden') ? document.querySelector('body > header') : null;
                                const box = bar ? bar.getBoundingClientRect() : null;
                                if (box) {
                                    // Held across, the folded bar is a column of the whole height: beside it, not below.
                                    const end = box.height && box.bottom < window.innerHeight * .5 ? box.bottom : 4;
                                    document.documentElement.style.setProperty('--phone-bar-end', Math.round(end + 8) + 'px');
                                }
                            };
                            new MutationObserver(placeDisplayCard).observe(displayCard, { attributeFilter: ['class'], attributes: true });
                            window.addEventListener('matgate:bar', placeDisplayCard);
                        }
                        const closePhoneSheet = sheet => {
                            const way = sheet ? sheet.querySelector('.menu-sheet-close, .mobile-tab-sheet-close, [data-dialog-x], [data-clip-close]') : null;
                            if (way) {
                                way.click();
                            }
                        };
                        // Beside a sheet: closed, or "no". Not where something may have been typed - but beside the clipboard's
                        // card, as in the app: what is in its field came from the clipboard or is in the list below it.
                        sheetDim.addEventListener('click', () => {
                            if (document.querySelector('body > :is(.menu-sheet:not(.shell-burger-panel), .menu-pop):not([hidden])')) {
                                closeToolbarMenu();
                                return;
                            }
                            closePhoneSheet(document.querySelector('body > .confirm-dialog:not(.hidden)')
                                || document.querySelector('body > :is(.resolution-dialog, .clip-panel):not(.hidden)'));
                        });
                        // Pulled down by its head a sheet closes, as everywhere on a phone.
                        let pulled = null;
                        document.addEventListener('pointerdown', event => {
                            const target = event.target instanceof Element ? event.target : null;
                            const head = target && phoneSheets.matches && event.button === 0 && !target.closest('button, a, input')
                                ? target.closest('.menu-sheet:not(.shell-burger-panel) > .menu-sheet-head, .mobile-tab-sheet > .mobile-tab-sheet-head, .credential-dialog:not(.file-area-dialog) > .dialog-head')
                                : null;
                            pulled = head ? { sheet: head.parentElement, id: event.pointerId, from: event.clientY, by: 0, at: performance.now() } : null;
                        });
                        document.addEventListener('pointermove', event => {
                            if (pulled && event.pointerId === pulled.id) {
                                pulled.by = Math.max(0, event.clientY - pulled.from);
                                pulled.sheet.style.transition = 'none';
                                pulled.sheet.style.translate = '0 ' + pulled.by + 'px';
                            }
                        });
                        const letGo = event => {
                            if (!pulled || event.pointerId !== pulled.id) {
                                return;
                            }

                            const { sheet, by, at } = pulled;
                            pulled = null;
                            sheet.style.transition = '';
                            sheet.style.translate = '';
                            if (event.type === 'pointerup' && (by > 90 || (by > 24 && by / (performance.now() - at) > .5))) {
                                closePhoneSheet(sheet);
                            }
                        };
                        document.addEventListener('pointerup', letGo);
                        document.addEventListener('pointercancel', letGo);
                        // Android takes the colour of its bar from theme-color, at any time: in a session the bar's own.
                        const stripBars = Array.from(document.querySelectorAll('meta[name="theme-color"]'));
                        stripBars.forEach(bar => { bar.dataset.page = bar.content; });
                        const followStrip = () => {
                            const session = document.documentElement.hasAttribute('data-session') && getComputedStyle(phoneStrip).display !== 'none';
                            stripBars.forEach(bar => { bar.content = session ? getComputedStyle(phoneStrip).backgroundColor : bar.dataset.page; });
                        };
                        new MutationObserver(followStrip).observe(document.documentElement, { attributeFilter: ['data-session', 'data-bar-at', 'data-theme'], attributes: true });

                        // A menu of one thing opens at that thing: below the finger where there is room, else above it.
                        const popMenu = (panel, at) => {
                            panel.classList.add('menu-pop');
                            const { width, height } = panel.getBoundingClientRect();
                            const left = at.x + width + 10 <= window.innerWidth ? at.x : at.x - width;
                            const top = at.y + height + 10 <= window.innerHeight ? at.y : at.y - height;
                            panel.style.left = Math.round(Math.max(10, Math.min(left, window.innerWidth - width - 10))) + 'px';
                            panel.style.top = Math.round(Math.max(10, Math.min(top, window.innerHeight - height - 10))) + 'px';
                        };

        """;
}
