using Matgate.Models;

namespace Matgate.Web;

// The bar of a wide screen (from 901 px on): the one bar MatGate has there, the same on every page and in a session
// (owner 24.12.2026: "the bar at the left is too much, put it into the top bar"). From left to right: the logo, the three
// places (Home, the connections, the files), the open tabs with their "+" and what the session in front can do
// (.shell-page-row, HtmlViews.cs), the search, the account. Everything else - settings, credentials, tools, the
// administration, how MatGate looks - is behind the account. The tree of connections stands at the left only for who
// switches it on there. The administration and the settings have their areas as a row on their own page.
// Styles: Assets/matgate.css, "The frame of a wide screen".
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

    internal static string HeaderNavRow(HttpContext context, MatgateUser user, IReadOnlyList<HeaderEntry> entries, string requestPath, bool shellPage = false)
    {
        var de = Language(context) == "de";
        var all = de ? "Verbindungen" : "Connections";
        var search = de ? "Suchen" : "Search";
        var key = de ? "Strg K" : "Ctrl K";
        // The search opens the same field as the "+" of the tabs: only where there are tabs.
        var searchButton = shellPage
            ? $"""<button type="button" class="shell-nav-search" data-nav-search aria-haspopup="dialog" aria-expanded="false" title="{A(search)} ({key})">{Icon("search")}<span>{search}</span><kbd>{key}</kbd></button>"""
            : "";
        return $$"""
            <div class="shell-nav-row"{{(shellPage ? " data-shell-page" : "")}}>
                <div class="shell-nav-links">
                    <nav class="mat-nav__list shell-tabs" aria-label="MatGate">
                        <a class="mat-nav__item" href="/" data-nav-home title="Home">{{Icon("home")}}<span>Home</span></a>
                        <a class="mat-nav__item" href="/#connections" data-nav-list title="{{A(all)}}">{{Icon("server")}}<span>{{E(all)}}</span></a>
                        {{MenuItems(context, entries.Where(entry => entry.Key == "files"), "mat-nav__item", requestPath)}}
                    </nav>
                </div>
                <div class="shell-nav-end">
                    {{searchButton}}
                    {{HeaderAccountMenu(context, user, entries, requestPath, shellPage)}}
                </div>
            </div>
            """;
    }

    // The account menu: who is signed in, the pages that are no place of their own in the bar, how MatGate looks, the way out.
    internal static string HeaderAccountMenu(HttpContext context, MatgateUser user, IReadOnlyList<HeaderEntry> entries, string requestPath, bool shellPage)
    {
        var de = Language(context) == "de";
        var name = string.IsNullOrWhiteSpace(user.DisplayName) ? user.UserName : user.DisplayName.Trim();
        var menuTitle = de ? "Konto" : "Account";
        var view = de ? "Ansicht" : "View";
        var initials = E(Initials(user.DisplayName, user.UserName));
        string Items(params string[] keys) => MenuItems(context, keys.SelectMany(key => entries.Where(entry => entry.Key == key)), "mat-menu__item", requestPath, "menuitem");
        string View(string mode, string label) => $"""<button type="button" role="menuitemradio" aria-checked="false" data-view-set="{mode}">{E(label)}</button>""";
        // The tree is part of the page with the tabs.
        var tree = shellPage
            ? $"""<button type="button" role="menuitemcheckbox" aria-checked="false" class="mat-menu__item nav-tree-entry" data-view-tree data-menu-keep><span>{(de ? "Verbindungsbaum links" : "Connection tree at the left")}</span><i class="nav-switch" aria-hidden="true"></i></button>"""
            : "";
        return $$"""
            <div class="toolbar-menu account-menu">
                <button type="button" class="mat-user account-trigger" data-menu-toggle aria-haspopup="menu" aria-expanded="false" aria-controls="hm-account-items" aria-label="{{A((de ? "Konto: " : "Account: ") + name)}}" title="{{A(user.UserName)}}">
                    <span class="mat-avatar" aria-hidden="true">{{initials}}</span>
                </button>
                <div class="toolbar-menu-panel account-menu-panel hm-panel mat-menu nav-popup" data-menu-title="{{A(menuTitle)}}" hidden>
                    <div class="nav-who"><span class="mat-avatar" aria-hidden="true">{{initials}}</span><span class="mat-user__text"><span class="mat-user__name account-name">{{E(name)}}</span><span class="mat-user__role">{{E(RoleLabel(de, user))}}</span></span></div>
                    <div class="mat-menu__sep" role="separator"></div>
                    <div id="hm-account-items" role="menu" aria-label="{{A(menuTitle)}}">
                        {{Items("settings", "credentials", "tools", "admin")}}
                        <div class="mat-menu__sep" role="separator"></div>
                        <div class="hm-theme nav-view" role="group" aria-label="{{A(view)}}" data-menu-keep>
                            <span class="hm-theme-label" aria-hidden="true">{{E(view)}}</span>
                            <span class="ui-seg">{{View("normal", "Normal")}}{{View("minimal", de ? "Kompakt" : "Compact")}}</span>
                        </div>
                        {{ThemeSwitch(context, user, withText: false)}}
                        {{tree}}
                        <div class="mat-menu__sep" role="separator"></div>
                        <form method="post" action="/logout" class="mat-menu__form account-menu-logout">{{Csrf(context)}}<button type="submit" role="menuitem" class="mat-menu__item mat-menu__item--danger shell-menu-logout">{{Icon("logout")}}<span>{{(de ? "Abmelden" : "Sign out")}}</span></button></form>
                    </div>
                    {{HeaderFoot(context, "nav-foot")}}
                </div>
            </div>
            """;
    }

    // The script of the bar, right behind it. It knows nothing but the markup: which place is in front, and how to get to one.
    private static string NavScript() => """
                <script>
                (() => {
                    const root = document.documentElement;
                    const shell = !!document.querySelector('.shell-nav-row[data-shell-page]');
                    const items = Array.from(document.querySelectorAll('.shell-nav-links .mat-nav__item'));
                    if (!items.length) {
                        return;
                    }

                    // ---- What is in front
                    const mark = (item, on) => {
                        item.classList.toggle('is-active', on);
                        if (on) {
                            item.setAttribute('aria-current', 'page');
                        }
                        else {
                            item.removeAttribute('aria-current');
                        }
                    };
                    const sync = () => {
                        const tab = shell ? document.querySelector('.session-tab.active') : null;
                        const atHome = shell && (!tab || tab.dataset.tabKind === 'add');
                        // The start page is two pages: Home and the list of the connections (HtmlViews.Home.cs).
                        const start = document.querySelector('[data-home2-view]');
                        const listed = !!start && start.dataset.home2View === 'list';
                        items.forEach(item => mark(item, item.hasAttribute('data-nav-home') ? atHome && !listed
                            : item.hasAttribute('data-nav-list') ? atHome && listed
                            : !!tab && !!item.dataset.serverId && tab.dataset.tabServer === item.dataset.serverId));
                    };
                    window.MatgateNavSync = sync;
                    sync();
                    window.addEventListener('DOMContentLoaded', sync);

                    // ---- How MatGate looks, as the account menu shows it: said by the page itself, whoever changed it.
                    const showView = () => {
                        const compact = root.hasAttribute('data-compact');
                        document.querySelectorAll('[data-view-set]').forEach(choice => choice.setAttribute('aria-checked', (choice.dataset.viewSet === 'minimal') === compact ? 'true' : 'false'));
                        document.querySelectorAll('[data-view-tree]').forEach(choice => choice.setAttribute('aria-checked', root.hasAttribute('data-server-manager') ? 'true' : 'false'));
                    };
                    new MutationObserver(showView).observe(root, { attributes: true, attributeFilter: ['data-compact', 'data-server-manager'] });
                    showView();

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
                        const home = target.closest('[data-nav-home], .phone-bar-back, [data-nav-list]' + (shell && !root.hasAttribute('data-viewer') ? ', body > header .brand' : ''));
                        if (home) {
                            if (goHome(home.hasAttribute('data-nav-list') ? 'list' : 'home')) {
                                event.preventDefault();
                                document.dispatchEvent(new CustomEvent('matgate:home-all'));
                            }
                            return;
                        }

                        const view = target.closest('[data-view-set]');
                        if (view) {
                            window.MatgateChooseMode(view.dataset.viewSet);
                        }
                        else if (target.closest('[data-view-tree]') && window.MatgateSidePanel) {
                            window.MatgateSidePanel.set(!window.MatgateSidePanel.isOpen());
                        }
                    });
                })();
                </script>
        """;
}
