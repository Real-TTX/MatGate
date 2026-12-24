namespace Matgate.Web;

// The phone's one bar (owner 21.12.2026: no bar at the bottom; in a session one bar at the top, folded to three
// buttons, half transparent, over the picture or beside it - the same as in the MatGate app).
//
// <html data-phone="1"> says that the shell is on a phone (or an iPad held upright): always the compact view, no
// status bar and nothing at the bottom. Without a session the header is that bar: logo, files, open tabs, menu.
// With one in front (<html data-session="screen|terminal">, set by the shell's script) the same header is the
// session's bar, built as the MatGate app's (docs/MATGATE.md there, "The look of the bar") - the same places, symbols,
// sizes and colours in both, light and dark (owner 24.12.2026: "die Leisten mehr angleichen, PWA und App"):
//   folded              the arrow, keyboard, paste - a half transparent capsule over the picture, or a line beside it
//                       with the state's dot and the latency
//   data-bar="open"     a card: back, the session's name over its state and numbers, the open tabs (when there are more
//                       than one); below them the actions, one line, the end of the session last and red
//   data-bar-at         "over" (the default) or "beside", kept per device, chosen in the display dialog; a terminal's bar
//                       is always beside it, because its first line is text one wants to read
//   data-bar-side       held across, beside the picture, where the island leaves a strip free anyway: the line is a
//                       column in that strip and takes nothing from the picture's height
// The buttons are the session toolbar's own (#connection-tab-actions): folding only hides the others. What the app has in
// its panels is in the dialogs here as well, line by line (HtmlViews.PhoneCards.cs).
//   data-safe-area="0"  the picture has the whole screen, below the island and the round corners as well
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
        var back = de ? "Zu den Verbindungen" : "To the connections";
        return $$"""
            <button type="button" class="phone-bar-back" aria-label="{{A(back)}}" title="{{A(back)}}">{{Icon("chevron-left")}}</button>
            <button id="phone-bar-fold" type="button" class="phone-bar-fold" aria-expanded="false" aria-label="{{A(open)}}" title="{{A(open)}}" data-label-open="{{A(open)}}" data-label-close="{{A(close)}}">{{Icon("chevron-down")}}</button>
            {{MenuItems(context, entries.Where(entry => entry.Key == place), "phone-bar-place", requestPath)}}
            """;
    }

    private static string PhoneBarStyles() => """
                    /* ==== The phone's one bar (HtmlViews.PhoneBar.cs) ==== */
                    .phone-bar-back, .phone-bar-fold, .phone-bar-place { display: none; }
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
                    html[data-phone="1"][data-session] {
                        --bar-surface: var(--surface);
                        --bar-quiet: color-mix(in srgb, var(--text) 58%, transparent);
                        --bar-press: color-mix(in srgb, var(--text) 14%, transparent);
                        --bar-end: #d92d4a;
                        --bar-top: env(safe-area-inset-top);
                    }
                    html[data-phone="1"][data-session] body {
                        background: #000;
                        padding: env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom) env(safe-area-inset-left);
                    }
                    html[data-phone="1"][data-session][data-bar-at="beside"] body { background: var(--bar-surface); padding-top: calc(44px + var(--bar-top)); }
                    /* The whole screen: the strips of the device belong to the picture, but for the one the bar stands in. */
                    html[data-phone="1"][data-session="screen"][data-safe-area="0"] body { padding-bottom: 0; padding-right: 0; }
                    html[data-phone="1"][data-session="screen"][data-safe-area="0"]:not([data-bar-side]) body { padding-left: 0; }
                    html[data-phone="1"][data-session="screen"][data-safe-area="0"]:not([data-bar-at="beside"]) body { padding-top: 0; }
                    html[data-phone="1"][data-session] body > header {
                        background: none;
                        border: 0;
                        border-radius: 999px;
                        box-shadow: none;
                        color: var(--text);
                        flex-wrap: nowrap;
                        gap: 0;
                        justify-content: center;
                        left: 0;
                        margin: 0 auto;
                        min-height: 0;
                        padding: 1px 6px;
                        position: fixed;
                        right: 0;
                        top: calc(6px + env(safe-area-inset-top));
                        width: fit-content;
                        z-index: 20;
                    }
                    /* The glass is a layer of its own: on the header itself the blur would make it the frame of
                       every fixed panel inside it (the menu's sheet, the numbers). */
                    html[data-phone="1"][data-session] body > header::before {
                        -webkit-backdrop-filter: blur(16px) saturate(1.4);
                        backdrop-filter: blur(16px) saturate(1.4);
                        background: color-mix(in srgb, var(--bar-surface) 72%, transparent);
                        border: 1px solid color-mix(in srgb, var(--text) 12%, transparent);
                        border-radius: inherit;
                        content: '';
                        inset: 0;
                        pointer-events: none;
                        position: absolute;
                        z-index: -1;
                    }
                    html[data-phone="1"][data-session] header :is(.brand, .phone-bar-place, .shell-burger, .phone-bar-back) { display: none; }
                    /* The open sessions, always one touch away: beside the arrow while the bar is folded. */
                    html[data-phone="1"][data-session] header .mobile-tab-menu { display: flex; order: 2; }
                    html[data-phone="1"][data-session] header .phone-bar-fold { display: inline-flex; order: 1; }
                    html[data-phone="1"][data-session] header .shell-merge-slot { flex: 0 0 auto; order: 6; }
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
                    /* A button: 44 points to hit, its symbol, and under it a round spot while it is pressed or switched on. */
                    html[data-phone="1"][data-session] header :is(.phone-bar-back, .phone-bar-fold, .mobile-tab-menu-trigger, #connection-tab-actions#connection-tab-actions > .tab-action-button) {
                        align-items: center;
                        background: transparent;
                        border: 0;
                        border-radius: 0;
                        box-shadow: none;
                        color: inherit;
                        cursor: pointer;
                        flex: 0 0 auto;
                        height: 44px;
                        justify-content: center;
                        margin: 0;
                        min-height: 44px;
                        min-width: 44px;
                        padding: 0;
                        width: 44px;
                    }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > .tab-action-button { display: inline-flex; }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > .tab-action-button > span { display: none; }
                    html[data-phone="1"][data-session] header :is(.phone-bar-back, .phone-bar-fold, #connection-tab-actions#connection-tab-actions > .tab-action-button) .icon { height: 24px; stroke-width: 2; width: 24px; }
                    html[data-phone="1"][data-session] header :is(.phone-bar-back, .phone-bar-fold) .icon { height: 28px; stroke-width: 2.1; width: 28px; }
                    html[data-phone="1"][data-session] header :is(.phone-bar-back, .phone-bar-fold, .mobile-tab-menu-trigger, #connection-tab-actions#connection-tab-actions > .tab-action-button):active { background: radial-gradient(circle, var(--bar-press) 18.7px, transparent 19.3px); }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > .tab-action-button.active { background: radial-gradient(circle, var(--accent) 18.7px, transparent 19.3px); color: var(--on-accent, #fff); }
                    /* These two say what they are by their symbol, and by the dialog they open. */
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > :is([data-action="pointer"], [data-action="resolution"]).active { background: transparent; color: inherit; }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > :disabled { opacity: .35; }
                    html[data-phone="1"][data-session] header #connection-tab-actions#connection-tab-actions > [data-action="disconnect"] { background: radial-gradient(circle, var(--bar-end) 18.7px, transparent 19.3px); color: #fff; }
                    html[data-phone="1"][data-session] header .mobile-tab-menu-trigger > :not(.mobile-tab-count) { display: none; }
                    html[data-phone="1"][data-session] header .mobile-tab-menu-trigger .mobile-tab-count {
                        align-items: center;
                        background: none;
                        border: 1.8px solid currentColor;
                        border-radius: 6px;
                        color: inherit;
                        display: inline-flex;
                        font-size: 12px;
                        font-variant-numeric: tabular-nums;
                        font-weight: 700;
                        height: 21px;
                        justify-content: center;
                        line-height: 1;
                        min-width: 21px;
                        padding: 0 3px;
                        position: static;
                    }
                    .phone-bar-fold .icon { transition: transform .2s ease; }
                    html[data-bar="open"] .phone-bar-fold .icon { transform: rotate(180deg); }

                    /* The state: folded beside the picture the dot and the latency, unfolded the session's name over the dot
                       and every number that is measured. A press shows the details. */
                    html[data-phone="1"][data-session]:is([data-bar="open"], [data-bar-at="beside"]) header > .session-statusbar {
                        align-items: flex-start;
                        background: none;
                        border: 0;
                        color: inherit;
                        display: flex;
                        flex: 1 1 0;
                        flex-direction: column;
                        gap: 0;
                        justify-content: center;
                        min-height: 44px;
                        min-width: 0;
                        order: 3;
                        padding: 0 4px;
                    }
                    html[data-phone="1"] header .session-statusbar :is(.status-actions, #status-target, .status-spark, .status-message) { display: none; }
                    html[data-phone="1"] header .session-statusbar :is(.status-primary, .status-secondary) { margin: 0; max-width: 100%; min-width: 0; }
                    html[data-phone="1"]:not([data-bar="open"]) header .session-statusbar :is(.status-primary, .status-state, .status-chip:not(:first-child)) { display: none; }
                    html[data-phone="1"] header .session-statusbar #status-title { color: inherit; font-size: 15px; font-weight: 600; line-height: 19px; }
                    html[data-phone="1"] header .session-statusbar .status-metrics { background: none; border: 0; box-shadow: none; color: var(--bar-quiet); flex: 0 1 auto; gap: 5px; height: 16px; max-width: 100%; min-width: 0; overflow: visible; padding: 0; position: relative; }
                    html[data-phone="1"] header .session-statusbar .status-metrics::after { content: ''; inset: -22px -10px -6px; position: absolute; }
                    html[data-phone="1"]:not([data-bar="open"]) header .session-statusbar .status-metrics::after { inset: -14px -10px; }
                    html[data-phone="1"] header .session-statusbar .status-chips { gap: 0; min-width: 0; overflow: hidden; }
                    html[data-phone="1"] header .session-statusbar .status-metrics :is(.status-chip, .status-state) { background: none; border: 0; color: inherit; display: inline; font-size: 12px; font-variant-numeric: tabular-nums; font-weight: 400; line-height: 16px; padding: 0; }
                    html[data-phone="1"]:not([data-bar="open"]) header .session-statusbar .status-metrics .status-chip { font-size: 13px; font-weight: 500; }
                    html[data-phone="1"] header .session-statusbar .status-metrics:has(.status-chip) .status-state { display: none; }
                    html[data-phone="1"] header .session-statusbar .status-chip + .status-chip::before { content: ' \00b7  '; white-space: pre; }
                    html[data-phone="1"] header .session-statusbar .status-dot { box-shadow: none; }
                    html[data-phone="1"] header .session-statusbar .status-dot[data-tone="ok"] { background: #30c85e; }
                    html[data-phone="1"] header .session-statusbar .status-metrics:has(.status-chip[data-tone="warn"]) .status-dot[data-tone="ok"] { background: #f0a020; }
                    html[data-phone="1"] header .session-statusbar .status-metrics:has(.status-chip[data-tone="bad"]) .status-dot[data-tone="ok"] { background: #e5484d; }
                    html[data-phone="1"] header .session-statusbar .status-metrics-panel {
                        bottom: auto;
                        color: var(--text);
                        left: 8px;
                        max-height: calc(100dvh - 120px);
                        overflow-y: auto;
                        right: 8px;
                        top: calc(58px + env(safe-area-inset-top));
                        width: auto;
                    }
                    html[data-phone="1"][data-session][data-bar-at="beside"]:not([data-bar-side]) header .session-statusbar .status-metrics-panel { top: calc(94px + env(safe-area-inset-top)); }
                    html[data-phone="1"][data-session] header .toolbar-menu-panel { color: var(--text); }

                    /* ---- beside the picture: a line on the page's own surface */
                    html[data-phone="1"][data-session][data-bar-at="beside"] body > header {
                        background: var(--bar-surface);
                        border-radius: 0;
                        justify-content: flex-start;
                        margin: 0;
                        max-width: none;
                        padding: var(--bar-top) calc(8px + env(safe-area-inset-right)) 0 calc(8px + env(safe-area-inset-left));
                        top: 0;
                        width: auto;
                    }
                    html[data-phone="1"][data-session][data-bar-at="beside"] body > header::before { content: none; }

                    html[data-phone="1"][data-session][data-bar-at="beside"]:not([data-bar="open"]) header .shell-merge-slot { margin-left: auto; }

                    /* ---- unfolded: one card with everything, laid over the picture in both places - the picture keeps its size */
                    html[data-phone="1"][data-session][data-bar="open"] body > header {
                        background: var(--bar-surface);
                        border-radius: 24px;
                        box-shadow: 0 6px 32px rgb(0 0 0 / .28);
                        flex-wrap: wrap;
                        justify-content: flex-start;
                        padding: 6px 8px;
                        width: min(calc(100% - 16px), 520px);
                    }
                    html[data-phone="1"][data-session][data-bar="open"] body > header::before { content: none; }
                    html[data-phone="1"][data-session][data-bar="open"] header .phone-bar-back { display: inline-flex; order: 2; }
                    html[data-phone="1"][data-session][data-bar="open"] header .mobile-tab-menu { order: 4; }
                    html[data-phone="1"][data-session][data-bar="open"] header .shell-merge-slot { flex: 0 0 100%; margin-top: 2px; }
                    html[data-phone="1"][data-session][data-bar="open"] header #connection-tab-actions#connection-tab-actions:not(:empty) { flex: 1 1 auto; flex-wrap: wrap; max-width: none; row-gap: 2px; }
                    html[data-phone="1"][data-session][data-bar="open"] header #connection-tab-actions#connection-tab-actions > .tab-action-button { flex: 1 1 0; width: auto; }
                    /* More than one line of them: as wide as the ones above, not stretched. */
                    html[data-phone="1"][data-session][data-bar="open"] header #connection-tab-actions#connection-tab-actions:has(> :nth-child(11)) > .tab-action-button { flex: 0 0 14.285%; }
                    /* The keyboard and paste keep their place at the end of the first line. */
                    html[data-phone="1"][data-session][data-bar="open"] header #connection-tab-actions#connection-tab-actions > :is([data-action="keyboard"], [data-action="paste"]) { flex: none; position: absolute; right: 52px; top: 6px; width: 44px; }
                    html[data-phone="1"][data-session][data-bar="open"] header #connection-tab-actions#connection-tab-actions > [data-action="keyboard"] { right: 96px; }
                    html[data-phone="1"][data-session][data-bar="open"][data-bar-at="over"] header .phone-bar-fold { order: 5; }
                    /* Their room, over the picture and beside it: nothing of the first line reaches under them. */
                    html[data-phone="1"][data-session][data-bar="open"]:not([data-bar-side]) header .mobile-tab-menu { margin-right: 88px; }
                    html[data-phone="1"][data-session][data-bar="open"][data-bar-at="beside"] body > header {
                        border-radius: 0 0 24px 24px;
                        max-width: none;
                        padding: var(--bar-top) calc(8px + env(safe-area-inset-right)) 8px calc(8px + env(safe-area-inset-left));
                        width: auto;
                    }
                    html[data-phone="1"][data-session][data-bar="open"][data-bar-at="beside"] header #connection-tab-actions#connection-tab-actions > [data-action="paste"] { right: calc(8px + env(safe-area-inset-right)); top: var(--bar-top); }
                    html[data-phone="1"][data-session][data-bar="open"][data-bar-at="beside"] header #connection-tab-actions#connection-tab-actions > [data-action="keyboard"] { right: calc(52px + env(safe-area-inset-right)); top: var(--bar-top); }

                    /* ---- held across beside the island: a column in the strip that is free anyway */
                    html[data-phone="1"][data-session][data-bar-side="1"] body { padding-top: 0; }
                    html[data-phone="1"][data-session][data-bar-side="1"] body > header {
                        align-items: center;
                        bottom: 0;
                        flex-direction: column;
                        flex-wrap: nowrap;
                        justify-content: flex-start;
                        padding: 14px 0;
                        right: auto;
                        width: env(safe-area-inset-left);
                    }
                    html[data-phone="1"][data-session][data-bar-side="1"]:not([data-bar="open"]) header > .session-statusbar { align-items: center; flex: 0 0 auto; min-height: 0; padding: 6px 0 0; }
                    html[data-phone="1"][data-session][data-bar-side="1"]:not([data-bar="open"]) header .status-chips { display: none; }
                    html[data-phone="1"][data-session][data-bar-side="1"]:not([data-bar="open"]) header .shell-merge-slot { margin: auto 0 0; }
                    html[data-phone="1"][data-session][data-bar-side="1"]:not([data-bar="open"]) header #connection-tab-actions#connection-tab-actions:not(:empty) { flex-direction: column; }
                    html[data-phone="1"][data-session][data-bar-side="1"][data-bar="open"] body > header {
                        align-items: center;
                        border-radius: 0 0 24px 0;
                        bottom: auto;
                        flex-direction: row;
                        flex-wrap: wrap;
                        padding: 6px 8px 6px env(safe-area-inset-left);
                        width: min(100%, calc(520px + env(safe-area-inset-left)));
                    }
                    /* The strip itself stays as it is beside the card. */
                    html[data-phone="1"][data-session][data-bar-side="1"][data-bar="open"] body > header::before {
                        -webkit-backdrop-filter: none;
                        backdrop-filter: none;
                        background: var(--bar-surface);
                        border: 0;
                        border-radius: 0;
                        content: '';
                        inset: 0 auto 0 0;
                        position: fixed;
                        width: env(safe-area-inset-left);
                    }
                    html[data-phone="1"][data-session][data-bar-side="1"][data-bar="open"] header .phone-bar-fold { left: calc((env(safe-area-inset-left) - 44px) / 2); margin: 0; position: absolute; top: 14px; }
                    /* The number of what is open stays where it is on the folded strip. */
                    html[data-phone="1"][data-session][data-bar-side="1"][data-bar="open"] header .mobile-tab-menu { left: calc((env(safe-area-inset-left) - 44px) / 2); margin: 0; position: absolute; top: 58px; }
                    html[data-phone="1"][data-session][data-bar-side="1"][data-bar="open"] header #connection-tab-actions#connection-tab-actions > :is([data-action="keyboard"], [data-action="paste"]) { bottom: 14px; left: calc((env(safe-area-inset-left) - 44px) / 2); position: fixed; right: auto; top: auto; }
                    html[data-phone="1"][data-session][data-bar-side="1"][data-bar="open"] header #connection-tab-actions#connection-tab-actions > [data-action="keyboard"] { bottom: 58px; }
                    /* The device's keyboard covers the lower half: all three go above the island, as in the app. */
                    html[data-phone="1"][data-session][data-bar-side="1"]:not([data-bar="open"]) header:has([data-action="keyboard"].active) .shell-merge-slot { margin-top: 0; }
                    html[data-phone="1"][data-session][data-bar-side="1"]:not([data-bar="open"]) header:has([data-action="keyboard"].active) > :is(.session-statusbar, .mobile-tab-menu) { display: none; }
                    @media (prefers-reduced-motion: reduce) { .phone-bar-fold .icon { transition: none; } }
        """;
}
