namespace Matgate.Web;

// The phone's one bar (owner 21.12.2026: no bar at the bottom; in a session one bar at the top, folded to three
// buttons, half transparent, over the picture or beside it - the same as in the MatGate app).
//
// <html data-phone="1"> says that the shell is on a phone (or an iPad held upright): always the compact view, no
// status bar and nothing at the bottom. Without a session the header is that bar: logo, files, open tabs, menu.
// With one in front (<html data-session="screen|terminal">, set by the shell's script) the same header is the
// session's bar:
//   folded              unfold, keyboard, paste - a capsule over the picture, or a line beside it with the name
//   data-bar="open"     a card: home, tabs, the session's name and latency, menu; below them every action
//   data-bar-at         "over" (the default) or "beside", kept per device; a terminal's bar is always beside it,
//                       because its first line is text one wants to read
// The buttons are the session toolbar's own (#connection-tab-actions): folding only hides the others.
public sealed partial class HtmlViews
{
    internal const string PhoneQuery = "(max-width: 720px), (max-width: 900px) and (pointer: coarse), (max-height: 500px) and (pointer: coarse)";

    // In the head, before the first paint. A focused view and a popped-out window have no header to be the bar.
    private static string PhoneHeadScript() => $$"""
                <script>
                    (() => {
                        const root = document.documentElement;
                        if (root.dataset.shellLayout !== '1' || root.hasAttribute('data-viewer') || root.dataset.embedded === '1'
                            || new URLSearchParams(location.search).get('popped') === '1') {
                            return;
                        }

                        const query = window.matchMedia('{{PhoneQuery}}');
                        const apply = () => {
                            if (query.matches) {
                                root.dataset.phone = '1';
                                root.dataset.viewMode = 'minimal';
                            }
                            else {
                                delete root.dataset.phone;
                                delete root.dataset.bar;
                            }
                        };
                        apply();
                        query.addEventListener('change', () => {
                            apply();
                            window.dispatchEvent(new CustomEvent('matgate:phone'));
                        });
                    })();
                </script>
        """;

    // What the header has besides its usual parts on a phone: the way to the files (else the credentials), and the
    // session bar's button to unfold it.
    private static string PhoneBarParts(HttpContext context, IReadOnlyList<HeaderEntry> entries, string requestPath)
    {
        var de = Language(context) == "de";
        var place = entries.Any(entry => entry.Key == "files") ? "files" : "credentials";
        var open = de ? "Leiste ausklappen" : "Unfold the bar";
        var close = de ? "Leiste einklappen" : "Fold the bar";
        return $$"""
            <button id="phone-bar-fold" type="button" class="phone-bar-fold" aria-expanded="false" aria-label="{{A(open)}}" title="{{A(open)}}" data-label-open="{{A(open)}}" data-label-close="{{A(close)}}">{{Icon("chevron-down")}}</button>
            {{MenuItems(context, entries.Where(entry => entry.Key == place), "phone-bar-place", requestPath)}}
            """;
    }

    private static string PhoneBarStyles() => """
                    /* ==== The phone's one bar (HtmlViews.PhoneBar.cs) ==== */
                    .phone-bar-fold, .phone-bar-place { display: none; }
                    html[data-phone="1"] .session-statusbar, html[data-phone="1"] .shell-page-row,
                    html[data-phone="1"] .immersive-handle, html[data-phone="1"] [data-view-mode-toggle],
                    html[data-phone="1"] header .shell-header-sep, html[data-phone="1"] header #view-mode-toggle { display: none; }
                    html[data-phone="1"] header { align-items: center; }
                    html[data-phone="1"] header .brand { order: 0; }
                    html[data-phone="1"] header .shell-merge-slot { flex: 1 1 auto; min-width: 0; order: 2; }
                    html[data-phone="1"] header .phone-bar-place { order: 3; }
                    html[data-phone="1"] header .mobile-tab-menu { align-items: center; display: flex; order: 4; }
                    html[data-phone="1"] header .shell-burger { align-items: center; order: 5; }
                    html[data-phone="1"] header :is(.phone-bar-place, .mobile-tab-menu-trigger, .shell-burger-trigger) {
                        align-items: center;
                        background: transparent;
                        border: 0;
                        border-radius: 12px;
                        box-shadow: none;
                        color: var(--text);
                        display: inline-flex;
                        flex: 0 0 auto;
                        height: 44px;
                        justify-content: center;
                        min-height: 44px;
                        min-width: 44px;
                        padding: 0;
                        width: 44px;
                    }
                    html[data-phone="1"] header .phone-bar-place > span { display: none; }
                    html[data-phone="1"] header :is(.phone-bar-place, .shell-burger-trigger) .icon { height: 22px; width: 22px; }
                    /* How many tabs are open: the number in a small square, as a phone's browser shows it. */
                    html[data-phone="1"] header .mobile-tab-count { border: 2px solid currentColor; border-radius: 6px; box-sizing: border-box; font-size: 12px; line-height: 18px; min-width: 22px; padding: 0 3px; text-align: center; }
                    html[data-phone="1"]:not([data-session]) body { padding-bottom: env(safe-area-inset-bottom); }

                    /* ---- a session in front ----
                       (The toolbar's id twice: its own rules for the shell carry more attributes than these.) */
                    html[data-phone="1"][data-session] body {
                        background: #0f1412;
                        padding: env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom) env(safe-area-inset-left);
                    }
                    html[data-phone="1"][data-session][data-bar-at="beside"] body { padding-top: calc(44px + env(safe-area-inset-top)); }
                    html[data-phone="1"][data-session] body > header {
                        --bar-glass: rgb(12 18 15 / .42);
                        --bar-line: rgb(255 255 255 / .16);
                        --bar-press: rgb(255 255 255 / .18);
                        background: none;
                        border: 0;
                        border-radius: 999px;
                        box-shadow: 0 4px 18px rgb(0 0 0 / .22);
                        color: #fff;
                        flex-wrap: nowrap;
                        gap: 0;
                        justify-content: center;
                        left: 0;
                        margin: 0 auto;
                        min-height: 0;
                        padding: 2px 4px;
                        position: fixed;
                        right: 0;
                        top: calc(6px + env(safe-area-inset-top));
                        width: fit-content;
                        z-index: 20;
                    }
                    /* The glass is a layer of its own: on the header itself the blur would make it the frame of
                       every fixed panel inside it (the menu's sheet, the numbers). */
                    html[data-phone="1"][data-session] body > header::before {
                        -webkit-backdrop-filter: blur(14px) saturate(1.4);
                        backdrop-filter: blur(14px) saturate(1.4);
                        background: var(--bar-glass);
                        border: 1px solid var(--bar-line);
                        border-radius: inherit;
                        content: '';
                        inset: 0;
                        pointer-events: none;
                        position: absolute;
                        z-index: -1;
                    }
                    html[data-phone="1"][data-session][data-bar-at="beside"] body > header {
                        --bar-glass: var(--surface);
                        --bar-line: transparent;
                        --bar-press: color-mix(in srgb, var(--text) 12%, transparent);
                        border-radius: 0;
                        box-shadow: none;
                        color: var(--text);
                        padding: env(safe-area-inset-top) calc(4px + env(safe-area-inset-right)) 0 calc(4px + env(safe-area-inset-left));
                        top: 0;
                        width: auto;
                    }
                    html[data-phone="1"][data-session] header .phone-bar-fold { display: inline-flex; order: 0; }
                    html[data-phone="1"][data-session] header .phone-bar-place { display: none; }
                    html[data-phone="1"][data-session] header .shell-merge-slot { flex: 0 0 auto; order: 2; }
                    html[data-phone="1"][data-session]:not([data-bar="open"]) header :is(.brand, .mobile-tab-menu, .shell-burger) { display: none; }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions:not(:empty) {
                        background: none;
                        border: 0;
                        border-radius: 0;
                        box-shadow: none;
                        display: flex;
                        flex-wrap: nowrap;
                        gap: 0;
                        margin: 0;
                        overflow: visible;
                        padding: 0;
                        width: auto;
                    }
                    html[data-phone="1"][data-session]:not([data-bar="open"]) header #connection-tab-actions#connection-tab-actions > :not([data-action="keyboard"]):not([data-action="paste"]) { display: none; }
                    html[data-phone="1"][data-session] header :is(.phone-bar-fold, .mobile-tab-menu-trigger, .shell-burger-trigger, #connection-tab-actions#connection-tab-actions > .tab-action-button) {
                        align-items: center;
                        background: transparent;
                        border: 0;
                        border-radius: 999px;
                        box-shadow: none;
                        color: inherit;
                        cursor: pointer;
                        flex: 0 0 auto;
                        height: 40px;
                        justify-content: center;
                        margin: 0;
                        min-height: 40px;
                        min-width: 46px;
                        padding: 0;
                        width: 46px;
                    }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > .tab-action-button { display: inline-flex; }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > .tab-action-button > span { display: none; }
                    html[data-phone="1"][data-session] header :is(.phone-bar-fold, .shell-burger-trigger, #connection-tab-actions#connection-tab-actions > .tab-action-button) .icon { height: 21px; width: 21px; }
                    html[data-phone="1"][data-session] header :is(.phone-bar-fold, .mobile-tab-menu-trigger, .shell-burger-trigger, #connection-tab-actions#connection-tab-actions > .tab-action-button):active { background: var(--bar-press); }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > .tab-action-button.active { background: var(--accent); color: var(--on-accent, #fff); }
                    .phone-bar-fold .icon { transition: transform .2s ease; }
                    html[data-bar="open"] .phone-bar-fold .icon { transform: rotate(180deg); }

                    /* The name, the state's dot and the latency: in the unfolded bar, and always beside the picture. */
                    html[data-phone="1"][data-session]:is([data-bar="open"], [data-bar-at="beside"]) header > .session-statusbar {
                        background: none;
                        border: 0;
                        color: inherit;
                        display: flex;
                        flex: 1 1 0;
                        gap: 8px;
                        min-height: 40px;
                        min-width: 0;
                        order: 1;
                        padding: 0 6px;
                    }
                    html[data-phone="1"] header .session-statusbar :is(.status-actions, #status-target, .status-state, .status-spark, [data-kind="rate"]) { display: none; }
                    html[data-phone="1"] header .session-statusbar .status-primary { flex: 1 1 auto; }
                    html[data-phone="1"] header .session-statusbar #status-title { color: inherit; font-size: 14px; }
                    html[data-phone="1"] header .session-statusbar .status-metrics { background: none; border: 0; box-shadow: none; color: inherit; flex: 0 0 auto; padding: 0 4px; }
                    html[data-phone="1"] header .session-statusbar .status-chip { background: none; border: 0; padding: 0 2px; }
                    html[data-phone="1"][data-bar-at="over"] header .session-statusbar .status-chip { color: #fff; }
                    html[data-phone="1"] header .session-statusbar .status-metrics-panel {
                        bottom: auto;
                        color: var(--text);
                        left: 8px;
                        max-height: calc(100dvh - 120px);
                        overflow-y: auto;
                        right: 8px;
                        top: calc(64px + env(safe-area-inset-top));
                        width: auto;
                    }
                    html[data-phone="1"][data-session] header .toolbar-menu-panel { color: var(--text); }

                    /* Unfolded: the same bar as a card, laid over the picture in both places - the picture keeps its size. */
                    html[data-phone="1"][data-session][data-bar="open"] body > header {
                        --bar-glass: rgb(12 18 15 / .68);
                        border-radius: 20px;
                        box-shadow: 0 10px 34px rgb(0 0 0 / .32);
                        flex-wrap: wrap;
                        justify-content: flex-start;
                        padding: 6px;
                        width: min(calc(100% - 16px), 460px);
                    }
                    html[data-phone="1"][data-session][data-bar="open"][data-bar-at="beside"] body > header {
                        --bar-glass: var(--surface);
                        border-radius: 0 0 20px 20px;
                        padding: calc(2px + env(safe-area-inset-top)) calc(4px + env(safe-area-inset-right)) 6px calc(4px + env(safe-area-inset-left));
                        width: auto;
                    }
                    html[data-phone="1"][data-session][data-bar="open"] header .brand { align-self: center; display: inline-flex; margin: 0 2px 0 6px; order: 0; }
                    html[data-phone="1"][data-session][data-bar="open"] header .mobile-tab-menu { order: 2; }
                    html[data-phone="1"][data-session][data-bar="open"] header .shell-burger { order: 3; }
                    html[data-phone="1"][data-session][data-bar="open"] header .phone-bar-fold { order: 4; }
                    html[data-phone="1"][data-session][data-bar="open"] header .shell-merge-slot { border-top: 1px solid var(--bar-line); flex: 0 0 100%; margin-top: 4px; order: 5; padding-top: 4px; }
                    html[data-phone="1"][data-session][data-bar="open"][data-bar-at="beside"] header .shell-merge-slot { border-top-color: var(--line); }
                    html[data-phone="1"][data-session][data-bar="open"] header #connection-tab-actions#connection-tab-actions:not(:empty) {
                        display: grid;
                        flex: 1 1 auto;
                        grid-template-columns: repeat(auto-fill, minmax(48px, 1fr));
                        justify-items: center;
                        max-width: none;
                        row-gap: 4px;
                    }
                    html[data-phone="1"][data-session][data-bar="open"] header #connection-tab-actions#connection-tab-actions > [data-action="disconnect"] { background: var(--danger); color: #fff; }
                    @media (prefers-reduced-motion: reduce) { .phone-bar-fold .icon { transition: none; } }
        """;
}
