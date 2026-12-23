using Matgate.Models;

namespace Matgate.Web;

// The menu column of a wide screen (from 901 px on, not in the compact view): MatUi's menu. The logo at the top, the main
// action, the entries, the tree of connections (the shell's side panel) and at the foot the switcher, the user, the theme and
// the version. There are three menus and one is shown: the connections, the administration and the settings. Which one
// follows what is in front - the shell asks its front tab, a page of its own its address (html[data-menu]) - so the
// administration and the settings have their areas here instead of in a second column beside this one.
// Styles: Assets/matgate.css, "The menu column".
public sealed partial class HtmlViews
{
    // An area of the administration: what its entry in the menu says. The page itself (AdminHome) goes by the same list.
    internal sealed record MenuArea(string Key, string Group, string IconKey, string Label);

    internal static IReadOnlyList<MenuArea> AdminAreas(HttpContext context, MatgateUser user)
    {
        var de = Language(context) == "de";
        var connections = de ? "Verbindungen" : "Connections";
        var areas = new List<MenuArea>
        {
            new("connections", connections, "server", connections),
            new("workspaces", connections, "briefcase", T(context, "Workspaces")),
        };
        if (user.IsAdmin)
        {
            var people = de ? "Personen" : "People";
            var services = de ? "Dienste" : "Services";
            areas.Add(new("users", people, "user", T(context, "Users")));
            areas.Add(new("groups", people, "users", de ? "Gruppen" : "Groups"));
            areas.Add(new("sso", people, "login", de ? "Anmeldung" : "Sign-in"));
            areas.Add(new("browser", services, "globe", de ? "Browser-Farm" : "Browser farm"));
            areas.Add(new("desk", services, "desktop", de ? "Fernwartung" : "Remote maintenance"));
        }

        return areas;
    }

    // Which of the three menus belongs to a page of this address.
    internal static string MenuOf(string requestPath) =>
        requestPath.StartsWith("/admin", StringComparison.OrdinalIgnoreCase) ? "admin"
        : requestPath.StartsWith("/account", StringComparison.OrdinalIgnoreCase) ? "settings"
        : "main";

    internal static string HeaderNavRow(HttpContext context, MatgateUser user, IReadOnlyList<HeaderEntry> entries, string requestPath, bool shellPage = false)
    {
        var de = Language(context) == "de";
        var menu = MenuOf(requestPath);
        string Items(params string[] keys) => MenuItems(context, keys.SelectMany(key => entries.Where(entry => entry.Key == key)), "mat-nav__item", requestPath);
        string Hidden(string key) => key == menu ? "" : " hidden";
        // An area of the administration or of the settings. A link that also works on its own; the script goes to the open
        // tab, or switches on the page itself.
        string Area(string area, string key, string iconKey, string label) =>
            $"""<a class="mat-nav__item" href="/{(area == "admin" ? "admin" : "account")}?tab={A(key)}" data-nav-area="{area}" data-nav-key="{A(key)}">{Icon(iconKey)}<span>{E(label)}</span><span class="mat-nav__badge mat-nav__badge--plain" data-nav-count hidden></span>{(area == "admin" ? "" : $"""<span class="mat-nav__badge mat-nav__badge--dot mat-nav__badge--warn" data-nav-dirty hidden><span class="mat-sr-only">{E(de ? "nicht gespeichert" : "not saved")}</span></span>""")}</a>""";

        var adminAreas = entries.Any(entry => entry.Key == "admin") ? AdminAreas(context, user) : [];
        var administration = string.Join("", adminAreas.GroupBy(area => area.Group).Select(group =>
            $"""<p class="mat-nav__group" role="presentation">{E(group.Key)}</p>""" + string.Join("", group.Select(area => Area("admin", area.Key, area.IconKey, area.Label)))));
        var settings = string.Join("", SettingsSections(context, user, 0).Select(section => Area("settings", section.Key, section.IconKey, section.Label)));
        var settingsLabel = de ? "Einstellungen" : "Settings";
        var all = de ? "Verbindungen" : "Connections";

        return $$"""
            <div class="shell-nav-row"{{(shellPage ? " data-shell-page" : "")}}>
                <div class="shell-nav-links">
                    <nav class="mat-nav__list shell-tabs" data-nav-menu="main" aria-label="{{A(de ? "Verbindungen" : "Connections")}}"{{Hidden("main")}}>
                        {{NavMainAction(user, de, shellPage)}}
                        <a class="mat-nav__item" href="/" data-nav-home title="Home">{{Icon("home")}}<span>Home</span></a>
                        <a class="mat-nav__item" href="/#connections" data-nav-list title="{{A(all)}}">{{Icon("server")}}<span>{{E(all)}}</span><span class="mat-nav__badge mat-nav__badge--plain" data-nav-count hidden></span></a>
                        {{Items("files", "credentials", "tools")}}
                    </nav>
                    {{(administration.Length == 0 ? "" : $"""<nav class="mat-nav__list" data-nav-menu="admin" aria-label="Administration"{Hidden("admin")}>{administration}</nav>""")}}
                    <nav class="mat-nav__list" data-nav-menu="settings" aria-label="{{A(settingsLabel)}}"{{Hidden("settings")}}><p class="mat-nav__group" role="presentation">{{E(settingsLabel)}}</p>{{settings}}</nav>
                </div>
                <div class="mat-nav__foot shell-nav-foot">
                    {{NavSwitcher(entries, de, menu)}}
                    <div class="mat-nav__account">
                        {{HeaderAccountMenu(context, user, entries, requestPath)}}
                        {{ThemeButton(user, de)}}
                    </div>
                    <p class="hm-theme-error" role="status" data-theme-problem hidden>{{E(ThemeProblem(de))}}</p>
                    <div class="mat-nav__version"><a href="/about" data-shell-open-tab="1" data-shell-title="{{A(de ? "Über MatGate" : "About MatGate")}}" title="{{A(de ? "Über MatGate" : "About MatGate")}}">{{E(ApplicationVersion())}}</a></div>
                </div>
            </div>
            """;
    }

    // The one thing the menu starts with: a new connection for whoever may create one, else a quick one that is not saved.
    private static string NavMainAction(MatgateUser user, bool de, bool shellPage)
    {
        if (user.IsAdmin || user.CanManageServers || user.CanCreateServers)
        {
            var label = de ? "Neue Verbindung" : "New connection";
            return $"""<a class="mat-nav__item mat-nav__item--primary" href="/admin/servers/new?return=home" data-shell-open-tab="1" data-shell-title="{A(label)}" title="{A(label)}">{Icon("plus")}<span>{E(label)}</span></a>""";
        }

        if (user.CanQuickConnect && shellPage)
        {
            var label = de ? "Schnell verbinden" : "Quick connect";
            return $"""<button type="button" class="mat-nav__item mat-nav__item--primary" data-nav-quick title="{A(label)}">{Icon("play")}<span>{E(label)}</span></button>""";
        }

        return "";
    }

    // Which menu the column shows, and the way to the others: MatUi's switcher at the foot (SHELL-15).
    private static string NavSwitcher(IReadOnlyList<HeaderEntry> entries, bool de, string menu)
    {
        var menus = new List<(string Key, string IconKey, string Label, string Href)> { ("main", "server", de ? "Verbindungen" : "Connections", "/") };
        if (entries.Any(entry => entry.Key == "admin"))
        {
            menus.Add(("admin", "shield", "Administration", "/admin"));
        }

        menus.Add(("settings", "settings", de ? "Einstellungen" : "Settings", "/account"));
        var current = menus.FirstOrDefault(entry => entry.Key == menu, menus[0]);
        var items = string.Join("", menus.Select(entry =>
            $"""<a class="mat-menu__item" role="menuitemradio" aria-checked="{(entry.Key == current.Key ? "true" : "false")}" href="{entry.Href}" data-nav-switch="{entry.Key}" data-shell-title="{A(entry.Label)}">{Icon(entry.IconKey)}<span>{E(entry.Label)}</span><span class="mat-menu__check">{Icon("check")}</span></a>"""));
        var title = de ? "Menü" : "Menu";
        return $$"""
            <div class="mat-nav__switch mat-nav__switch--foot toolbar-menu">
                <button type="button" class="mat-switcher" data-menu-toggle aria-haspopup="menu" aria-expanded="false" title="{{A(de ? "Menü wechseln" : "Switch the menu")}}">
                    <span class="mat-switcher__icon" data-nav-menu-icon>{{Icon(current.IconKey)}}</span>
                    <span class="mat-switcher__text"><small>{{E(title)}}</small><span class="mat-switcher__name" data-nav-menu-name>{{E(current.Label)}}</span></span>
                    <span class="mat-switcher__chev">{{Icon("chevron-up")}}</span>
                </button>
                <div class="toolbar-menu-panel hm-panel mat-menu nav-popup" role="menu" data-menu-title="{{A(title)}}" aria-label="{{A(title)}}" hidden>{{items}}</div>
            </div>
            """;
    }

    // The account menu: who is signed in on its button, behind it the settings, the view and the way out.
    internal static string HeaderAccountMenu(HttpContext context, MatgateUser user, IReadOnlyList<HeaderEntry> entries, string requestPath)
    {
        var de = Language(context) == "de";
        var name = string.IsNullOrWhiteSpace(user.DisplayName) ? user.UserName : user.DisplayName.Trim();
        var menuTitle = de ? "Konto" : "Account";
        string Items(params string[] keys) => MenuItems(context, keys.SelectMany(key => entries.Where(entry => entry.Key == key)), "mat-menu__item", requestPath, "menuitem");
        return $$"""
            <div class="toolbar-menu account-menu">
                <button type="button" class="mat-user account-trigger" data-menu-toggle aria-haspopup="menu" aria-expanded="false" aria-controls="hm-account-items" aria-label="{{A((de ? "Konto: " : "Account: ") + name)}}" title="{{A(user.UserName)}}">
                    <span class="mat-avatar" aria-hidden="true">{{E(Initials(user.DisplayName, user.UserName))}}</span>
                    <span class="mat-user__text"><span class="mat-user__name account-name">{{E(name)}}</span><span class="mat-user__role">{{E(RoleLabel(de, user))}}</span></span>
                    <span class="mat-user__chev">{{Icon("chevron-up")}}</span>
                </button>
                <div class="toolbar-menu-panel account-menu-panel hm-panel mat-menu nav-popup" data-menu-title="{{A(menuTitle)}}" hidden>
                    <div id="hm-account-items" role="menu" aria-label="{{A(menuTitle)}}">
                        {{Items("settings", "view")}}
                        <div class="mat-menu__sep" role="separator"></div>
                        <form method="post" action="/logout" class="mat-menu__form account-menu-logout">{{Csrf(context)}}<button type="submit" role="menuitem" class="mat-menu__item mat-menu__item--danger shell-menu-logout">{{Icon("logout")}}<span>{{(de ? "Abmelden" : "Sign out")}}</span></button></form>
                    </div>
                </div>
            </div>
            """;
    }

    // MatUi's theme button: one press goes on from the device's setting to light to dark. It shows the state it is in.
    private static string ThemeButton(MatgateUser user, bool de)
    {
        var title = de ? "Darstellung: System, hell oder dunkel" : "Appearance: system, light or dark";
        return $"""<button type="button" class="mat-theme" data-theme-cycle data-theme-state="{A(NormalizeThemeCode(user.PreferredTheme))}" title="{A(title)}" aria-label="{A(title)}"><span data-theme-icon="system">{Icon("monitor")}</span><span data-theme-icon="light">{Icon("sun")}</span><span data-theme-icon="dark">{Icon("moon")}</span></button>""";
    }

    private static string ThemeProblem(bool de) => de ? "Nicht gespeichert – bitte noch einmal." : "Not saved – please try again.";

    // The script of the column, right behind it. It knows nothing but the markup: the tabs of the shell and the pages in them.
    private static string NavScript() => """
                <script>
                (() => {
                    const root = document.documentElement;
                    const menus = Array.from(document.querySelectorAll('[data-nav-menu]'));
                    const wide = window.matchMedia('(min-width: 901px)');
                    const shell = !!document.querySelector('.shell-nav-row[data-shell-page]');
                    const railKey = 'matgate.nav.rail';

                    // ---- The rail: the column as icons, by the button in the header bar. It stays that way on this device.
                    // A session at a desk has the whole window anyway: there the button only opens the column for the moment.
                    try {
                        if (localStorage.getItem(railKey) === '1') {
                            root.dataset.nav = 'rail';
                        }
                    }
                    catch {
                        // No storage: the column is open.
                    }
                    document.addEventListener('click', event => {
                        const toggle = event.target instanceof Element ? event.target.closest('[data-shell-nav-toggle]') : null;
                        if (!toggle) {
                            return;
                        }

                        if (root.dataset.desk === '1') {
                            if (root.dataset.nav === 'open') {
                                delete root.dataset.nav;
                            }
                            else {
                                root.dataset.nav = 'open';
                            }
                        }
                        else {
                            const rail = root.dataset.nav !== 'rail';
                            root.dataset.nav = rail ? 'rail' : 'open';
                            try {
                                localStorage.setItem(railKey, rail ? '1' : '0');
                            }
                            catch {
                                // No storage: until the page is loaded again.
                            }
                        }
                        window.requestAnimationFrame(() => window.dispatchEvent(new Event('resize')));
                    });
                    if (!menus.length) {
                        return;
                    }

                    // ---- What is in front, and the menu that belongs to it
                    const areaItem = '.adm-nav-item[data-tab-target], .set-nav-item';
                    const frontTab = () => shell ? document.querySelector('.session-tab.active') : null;
                    const frameOf = tab => tab ? document.querySelector('.shell-page-panel[data-shell-panel-id="' + CSS.escape(tab.dataset.tabId || '') + '"] iframe') : null;
                    const pageOf = frame => {
                        try {
                            return frame ? frame.contentDocument : null;
                        }
                        catch {
                            return null;
                        }
                    };
                    const keyOfItem = item => item.dataset.tabTarget || (item.getAttribute('href') || '').split('tab=')[1] || '';
                    const keyOfPage = page => {
                        if (!page || !page.location) {
                            return '';
                        }

                        const active = page.querySelector('.adm-nav-item.active, .set-nav-item.active');
                        if (active) {
                            return keyOfItem(active);
                        }

                        // A page below an area (the form of one user) belongs to that area.
                        const below = /^\/admin\/([a-z]+)/.exec(page.location.pathname);
                        const part = below ? below[1] : '';
                        return document.querySelector('[data-nav-area="admin"][data-nav-key="' + part + '"]') ? part
                            : part === 'sso' || part === 'saml' || part === 'oidc' ? 'sso' : 'connections';
                    };
                    const mark = (item, on) => {
                        item.classList.toggle('is-active', on);
                        if (on) {
                            item.setAttribute('aria-current', 'page');
                        }
                        else {
                            item.removeAttribute('aria-current');
                        }
                    };
                    // Is the front tab the page (or the place) this entry leads to?
                    const isFront = (item, tab) => {
                        const target = item.getAttribute('href') || '';
                        if (!tab) {
                            return !shell && target.length > 1 && location.pathname.startsWith(target);
                        }

                        const id = item.dataset.serverId || '';
                        return id ? tab.dataset.tabServer === id : target.length > 1 && (tab.dataset.tabUrl || '').startsWith(target);
                    };
                    const sync = () => {
                        const tab = frontTab();
                        const frame = frameOf(tab);
                        const page = shell ? pageOf(frame) : document;
                        const wanted = shell ? ((tab && tab.dataset.tabMenu) || 'main') : (root.dataset.menu || 'main');
                        const menu = menus.some(entry => entry.dataset.navMenu === wanted) ? wanted : 'main';
                        root.dataset.menu = menu;
                        menus.forEach(entry => { entry.hidden = entry.dataset.navMenu !== menu; });
                        // The pages in the tabs leave out their own list of areas while it stands here.
                        const here = wide.matches && root.dataset.viewMode !== 'minimal' && !root.hasAttribute('data-viewer');
                        if (shell) {
                            document.querySelectorAll('.shell-page-panel iframe').forEach(other => {
                                const inside = pageOf(other);
                                if (inside && inside.documentElement) {
                                    inside.documentElement.toggleAttribute('data-menu-outside', here);
                                }
                            });
                        }
                        else {
                            root.toggleAttribute('data-menu-outside', here);
                        }

                        if (menu === 'main') {
                            const atHome = shell && (!tab || tab.dataset.tabKind === 'add');
                            // The start page is two pages: Home and the list of the connections (HtmlViews.Home.cs).
                            const start = document.querySelector('[data-home2-view]');
                            const listed = !!start && start.dataset.home2View === 'list';
                            const [home, list] = ['home', 'list'].map(name => document.querySelector('.mat-nav__item[data-nav-' + name + ']'));
                            if (home && list) {
                                mark(home, atHome && !listed);
                                mark(list, atHome && listed);
                            }
                            document.querySelectorAll('[data-nav-menu="main"] .mat-nav__item:not([data-nav-home], [data-nav-list]):not(.mat-nav__item--primary)').forEach(item => mark(item, !atHome && isFront(item, tab)));
                        }
                        else {
                            const key = keyOfPage(page);
                            document.querySelectorAll('[data-nav-area="' + menu + '"]').forEach(item => {
                                mark(item, item.dataset.navKey === key);
                                // Unsaved changes in an area of the settings: its dot, here as in the page's own list.
                                const dirty = item.querySelector('[data-nav-dirty]');
                                if (dirty) {
                                    dirty.hidden = !page || !page.querySelector('.set-nav-item.is-dirty[data-tab-target="' + item.dataset.navKey + '"]');
                                }
                                const own = page ? page.querySelector('.adm-nav-item[data-tab-target="' + item.dataset.navKey + '"] .adm-nav-count') : null;
                                const badge = item.querySelector('[data-nav-count]');
                                if (badge && own) {
                                    badge.textContent = own.textContent.trim();
                                    badge.hidden = !badge.textContent;
                                }
                            });
                        }
                        document.querySelectorAll('[data-nav-switch]').forEach(entry => {
                            const on = entry.dataset.navSwitch === menu;
                            entry.setAttribute('aria-checked', on ? 'true' : 'false');
                            if (on) {
                                const name = document.querySelector('[data-nav-menu-name]');
                                const icon = document.querySelector('[data-nav-menu-icon]');
                                if (name && name.textContent !== entry.dataset.shellTitle) {
                                    name.textContent = entry.dataset.shellTitle;
                                    icon.innerHTML = entry.querySelector('.icon').outerHTML;
                                }
                            }
                        });
                    };
                    window.MatgateNavSync = sync;
                    sync();
                    window.addEventListener('DOMContentLoaded', sync);
                    wide.addEventListener('change', sync);

                    // ---- Choosing
                    const goHome = view => {
                        const add = document.querySelector('#new-connection-tab .session-tab-main');
                        if (add) {
                            add.click();
                            document.dispatchEvent(new CustomEvent('matgate:home-view', { detail: view }));
                        }
                        return !!add;
                    };
                    document.addEventListener('click', event => {
                        const target = event.target instanceof Element ? event.target : null;
                        if (!target || event.ctrlKey || event.metaKey || event.shiftKey) {
                            return;
                        }

                        // (The logo leads home as well - by its link where there are no tabs, and in a focused view.)
                        const home = target.closest('[data-nav-home], [data-nav-switch="main"], [data-nav-list]' + (shell && !root.hasAttribute('data-viewer') ? ', body > header .brand' : ''));
                        if (home) {
                            if (goHome(home.hasAttribute('data-nav-list') ? 'list' : 'home')) {
                                event.preventDefault();
                                document.dispatchEvent(new CustomEvent('matgate:home-all'));
                            }
                            return;
                        }

                        if (target.closest('[data-nav-quick]')) {
                            goHome('home');
                            document.dispatchEvent(new CustomEvent('matgate:quick-connect'));
                            return;
                        }

                        const other = target.closest('[data-nav-switch], [data-nav-area]');
                        if (!other) {
                            return;
                        }

                        const area = other.dataset.navSwitch || other.dataset.navArea;
                        const key = other.dataset.navKey || '';
                        const itemIn = page => key && page
                            ? Array.from(page.querySelectorAll(areaItem)).find(item => item.dataset.tabTarget === key && item.closest('[data-tabs]')) || null
                            : null;
                        if (!shell) {
                            // A page of its own: its own areas switch in place, everything else is a link.
                            const own = itemIn(document);
                            if (own) {
                                event.preventDefault();
                                own.click();
                                sync();
                            }
                            return;
                        }

                        event.preventDefault();
                        const tab = document.querySelector('.session-tab[data-tab-menu="' + area + '"]');
                        if (!tab) {
                            const named = document.querySelector('[data-nav-switch="' + area + '"]');
                            window.MatgateOpenShellTab(other.getAttribute('href'), named ? named.dataset.shellTitle : other.textContent.trim());
                            return;
                        }

                        if (!tab.classList.contains('active')) {
                            tab.querySelector('.session-tab-main').click();
                        }
                        if (key) {
                            const frame = frameOf(tab);
                            const own = itemIn(pageOf(frame));
                            if (own) {
                                own.click();
                            }
                            else if (frame) {
                                frame.contentWindow.location.href = other.getAttribute('href') + '&embed=1';
                            }
                        }
                        sync();
                    });
                })();
                </script>
        """;
}
