using Matgate.Models;

namespace Matgate.Web;

// Home, the first page of MatGate on every width: a greeting, one field that searches the connections and takes an address,
// the kinds for a quick connection, the sessions that are open (with their pictures), the favourites and what was used last.
// The full list of connections is a page of its own beside it ("Connections" in the menu). Both live in the panel of the
// start page, <section data-home2 data-home2-view="home|list">; the script at the end of this file switches between them.
// A focused view (/view/ssh) has no Home: there the panel is the list, as before.
//
// A connection is drawn with the card every list of the start page uses (ConnectionChoiceCard), so its menu, its star and
// what opens it are the same everywhere. How it looks is decided by the grid around it: .conn-cards in a section with
// data-as="tiles", "list" or "recent" (Assets/matgate.css).
public sealed partial class HtmlViews
{
    // How many connections Home shows as long as nobody has a favourite.
    private const int HomeStarterCount = 6;

    private const int HomeRecentCount = 5;

    private static string HomePage(
        MatgateUser user,
        IReadOnlyList<ServerEndpoint> connections,
        Func<ServerEndpoint, string> card,
        IReadOnlyDictionary<string, string> extra,
        string nothingSaved,
        bool canQuick,
        bool de)
    {
        var order = HomeLayout.Order(user.HomeSections);
        var hidden = HomeLayout.Hidden(user.HomeSections, user.HiddenHomeSections);
        var shown = order.Where(key => !hidden.Contains(key)).ToList();
        var favouriteIds = user.FavoriteServerIds?.ToHashSet() ?? [];
        var favourites = connections.Where(server => favouriteIds.Contains(server.Id)).ToList();
        // Without a favourite the first connections stand there, so that Home is of use from the first day.
        var starters = favourites.Count > 0 ? favourites : connections.Take(HomeStarterCount).ToList();
        var besides = shown.Contains("favorites", StringComparer.Ordinal) ? starters.Select(server => server.Id).ToHashSet() : [];
        var byId = connections.ToDictionary(server => server.Id);
        var recent = (user.RecentConnections ?? [])
            .Select(entry => entry.ServerId)
            .Distinct()
            .Where(id => byId.ContainsKey(id) && !besides.Contains(id))
            .Take(HomeRecentCount)
            .Select(id => byId[id])
            .ToList();

        // The way to all connections stands with the recent ones - or here, where there are none beside the favourites.
        var toAll = $"""<button type="button" class="home-all" data-nav-list>{(de ? "Alle" : "All")}</button>""";
        var allHere = (recent.Count == 0 || !shown.Contains("recent", StringComparer.Ordinal)) && connections.Count > starters.Count;
        var favouritesSection = connections.Count == 0
            ? nothingSaved
            : HomeSectionOf("home-favorites", favourites.Count > 0 ? (de ? "Favoriten" : "Favorites") : (de ? "Verbindungen" : "Connections"),
                (allHere ? toAll : "") + ConnectionsAsSwitch(de), "tiles", string.Join("", starters.Select(card)), " data-as-of=\"home\"");
        var recentSection = recent.Count == 0
            ? ""
            : HomeSectionOf("home-recent", de ? "Zuletzt" : "Recent", toAll, "recent", string.Join("", recent.Select(card)));

        var parts = new Dictionary<string, string>(extra, StringComparer.Ordinal)
        {
            ["search"] = HomeAsk(canQuick, connections.Count > 0, de),
            ["open"] = $"""<section class="home-open" data-home-open hidden><div class="home-head"><h2>{(de ? "Offen" : "Open")}</h2></div><div class="home-lives" data-home-lives></div></section>""",
            ["favorites"] = favouritesSection,
            ["recent"] = recentSection,
        };

        // The favourites and what was used last stand beside each other where they follow each other.
        var column = new System.Text.StringBuilder();
        for (var index = 0; index < shown.Count; index++)
        {
            var next = index + 1 < shown.Count ? shown[index + 1] : "";
            var pair = (shown[index], next) is ("favorites", "recent") or ("recent", "favorites");
            if (pair && parts[shown[index]].Length > 0 && parts[next].Length > 0)
            {
                column.Append($"""<div class="home-cols home-cols--{shown[index]}">{parts[shown[index]]}{parts[next]}</div>""");
                index++;
                continue;
            }

            column.Append(parts.GetValueOrDefault(shown[index], ""));
        }

        var name = HomeName(user);
        return $$"""
            <div class="home" data-home data-today="{{(de ? "Heute" : "Today")}}" data-yesterday="{{(de ? "Gestern" : "Yesterday")}}" data-since="{{A(de ? "seit {0}" : "since {0}")}}">
                <h1 class="home-hello"><span data-home-hello data-morning="{{(de ? "Guten Morgen" : "Good morning")}}" data-day="{{(de ? "Guten Tag" : "Good afternoon")}}" data-evening="{{(de ? "Guten Abend" : "Good evening")}}">{{(de ? "Hallo" : "Hello")}}</span>{{(name.Length == 0 ? "" : ", " + E(name))}}</h1>
                {{column}}
            </div>
            """;
    }

    // One field for both: the saved connections that match, and an address to connect to right away.
    private static string HomeAsk(bool canQuick, bool anySaved, bool de)
    {
        if (!canQuick && !anySaved)
        {
            return "";
        }

        var placeholder = canQuick
            ? (de ? "Verbindung suchen oder Adresse eingeben" : "Search connections or enter an address")
            : (de ? "Verbindung suchen" : "Search connections");
        var shortPlaceholder = canQuick ? (de ? "Suchen oder Adresse eingeben" : "Search or enter an address") : placeholder;
        var button = canQuick ? (de ? "Verbinden" : "Connect") : (de ? "Öffnen" : "Open");
        return $$"""
            <form class="home-ask" data-home-ask role="search" autocomplete="off">
                <span class="home-ask-icon" aria-hidden="true">{{Icon("search")}}</span>
                <input type="search" data-home-ask-input name="home-ask" autocomplete="off" autocapitalize="off" autocorrect="off" spellcheck="false" enterkeyhint="go" role="combobox" aria-expanded="false" aria-autocomplete="list" aria-controls="home-hits" placeholder="{{A(placeholder)}}" data-short="{{A(shortPlaceholder)}}" aria-label="{{A(placeholder)}}">
                <button type="submit" class="home-go"{{(canQuick ? " data-home2-more" : "")}} aria-label="{{A(button)}}" title="{{A(button)}}"><span>{{button}}</span>{{Icon("arrow-right")}}</button>
                <div id="home-hits" class="home-hits" role="listbox" aria-label="{{A(de ? "Treffer" : "Matches")}}" data-connect="{{A(de ? "Mit {0} verbinden" : "Connect with {0}")}}" data-none="{{A(de ? "Keine Treffer" : "No matches")}}" hidden></div>
            </form>
            """;
    }

    // What the "+" of the bar and its search open (a wide screen): the field of Home over whatever is in front, with the kinds of
    // a quick connection, the favourites and what was used last. The rows are filled in by the script (openBarAsk).
    private static string BarAsk(HttpContext context, MatgateUser user)
    {
        var de = Language(context) == "de";
        var canCreate = user.IsAdmin || user.CanManageServers || user.CanCreateServers;
        var canQuick = user.IsAdmin || user.CanQuickConnect;
        var title = T(context, "New connection");
        var placeholder = canQuick
            ? (de ? "Verbindung suchen oder Adresse eingeben" : "Search connections or enter an address")
            : (de ? "Verbindung suchen" : "Search connections");
        var button = canQuick ? (de ? "Verbinden" : "Connect") : (de ? "Öffnen" : "Open");
        var create = canCreate
            ? $"""<a class="bar-ask-end" href="/admin/servers/new?return=home" data-shell-open-tab="1" data-shell-title="{A(title)}">{Icon("plus")}<span>{(de ? "Verbindung anlegen" : "Add a connection")}</span></a>"""
            : "";
        return $$"""
            <div id="bar-ask" class="bar-ask" role="dialog" aria-label="{{A(title)}}" hidden>
                <form class="home-ask" role="search" autocomplete="off">
                    <span class="home-ask-icon" aria-hidden="true">{{Icon("search")}}</span>
                    <input type="search" data-bar-ask-input name="bar-ask" autocomplete="off" autocapitalize="off" autocorrect="off" spellcheck="false" enterkeyhint="go" role="combobox" aria-expanded="true" aria-autocomplete="list" aria-controls="bar-ask-rows" aria-label="{{A(placeholder)}}" placeholder="{{A(placeholder)}}">
                    <button type="submit" class="home-go" title="{{A(button)}}"><span>{{button}}</span></button>
                </form>
                <div class="bar-ask-kinds" data-bar-ask-kinds role="group" aria-label="{{A(de ? "Schnell verbinden" : "Quick connect")}}"></div>
                <div id="bar-ask-rows" class="bar-ask-rows" role="listbox" aria-label="{{A(de ? "Verbindungen" : "Connections")}}" data-connect="{{A(de ? "Mit {0} verbinden" : "Connect with {0}")}}" data-none="{{A(de ? "Keine Treffer" : "No matches")}}" data-favorites="{{A(de ? "Favoriten" : "Favorites")}}" data-recent="{{A(de ? "Zuletzt" : "Recent")}}" data-all="{{A(de ? "Verbindungen" : "Connections")}}" data-open="{{A(de ? "offen" : "open")}}"></div>
                <div class="bar-ask-foot">{{create}}<button type="button" class="bar-ask-end" data-nav-list>{{Icon("server")}}<span>{{(de ? "Alle Verbindungen" : "All connections")}}</span></button></div>
            </div>
            """;
    }

    private static string HomeSectionOf(string cssClass, string title, string end, string look, string cards, string attributes = "") => $$"""
        <section class="{{cssClass}}" data-as="{{look}}"{{attributes}}>
            <div class="home-head"><h2>{{E(title)}}</h2>{{end}}</div>
            <div class="conn-cards">{{cards}}</div>
        </section>
        """;

    // Every list of connections is a list or tiles, as its user likes it (remembered on this device).
    private static string ConnectionsAsSwitch(bool de)
    {
        var list = de ? "Als Liste" : "As a list";
        var tiles = de ? "Als Kacheln" : "As tiles";
        return $"""<span class="conn-as" role="group" aria-label="{A(de ? "Ansicht" : "View")}"><button type="button" data-conn-as="list" aria-pressed="false" title="{A(list)}" aria-label="{A(list)}">{Icon("list")}</button><button type="button" data-conn-as="tiles" aria-pressed="false" title="{A(tiles)}" aria-label="{A(tiles)}">{Icon("grid")}</button></span>""";
    }

    // The name one is greeted by: the first name of "Matthias Schmoldt" and of "Schmoldt, Matthias".
    internal static string HomeName(MatgateUser user)
    {
        var name = string.IsNullOrWhiteSpace(user.DisplayName) ? user.UserName : user.DisplayName;
        var comma = name.IndexOf(',', StringComparison.Ordinal);
        if (comma >= 0 && comma < name.Length - 1)
        {
            name = name[(comma + 1)..];
        }

        name = name.Trim();
        var end = name.IndexOf(' ', StringComparison.Ordinal);
        return end > 0 ? name[..end] : name;
    }

    // "RDP · workstation.lan": what a connection is and where it leads, without the port nobody reads.
    private static string ConnectionWhere(ServerEndpoint server)
    {
        var kind = server.Protocol == ServerProtocol.Website ? "Website" : ServerProtocolLabel(server.Protocol);
        var host = ServerEndpoint.IsWebsiteProtocol(server.Protocol) && Uri.TryCreate(server.WebsiteUrl, UriKind.Absolute, out var address)
            ? address.Host
            : (server.Host ?? "").Trim();
        return host.Length == 0 ? kind : $"{kind} · {host}";
    }

    // Part of the script of the shell (it uses its tabs, openServer, the quick connect ...), before the wiring of the start page.
    private static string HomeScript() => """
                // ---- Home and the list of connections: two pages in the panel of the start page (HtmlViews.Home.cs)
                const startViewKey = 'matgate.home.view';
                const homeAsKey = 'matgate.connections.as.';
                const homeSinceKey = 'matgate.tabs.since.v1';
                let startView = 'home';
                try {
                    // The page one was on comes back with a reload, not with the next visit.
                    startView = window.location.hash === '#connections' || sessionStorage.getItem(startViewKey) === 'list' ? 'list' : 'home';
                }
                catch {
                    // No storage: Home.
                }
                function setStartView(view) {
                    startView = view === 'list' ? 'list' : 'home';
                    try {
                        sessionStorage.setItem(startViewKey, startView);
                    }
                    catch {
                        // No storage: until the page is loaded again.
                    }
                    showStartView();
                    newConnectionPanel.scrollTop = 0;
                }
                function showStartView() {
                    const root = document.querySelector('[data-home2-view]');
                    if (!root) {
                        return;
                    }

                    root.dataset.home2View = startView;
                    renderHomeOpen();
                    if (typeof window.MatgateNavSync === 'function') {
                        window.MatgateNavSync();
                    }
                }
                document.addEventListener('matgate:home-view', event => setStartView(event.detail));

                // "Today, 10:14", "Yesterday", "Monday", "12 Dec" - in the language of the page and the time of this device.
                function homeWhen(time, home) {
                    const then = new Date(time);
                    const midnight = new Date();
                    midnight.setHours(0, 0, 0, 0);
                    const language = document.documentElement.lang || undefined;
                    const days = Math.ceil((midnight - then) / 86400000);
                    return days <= 0 ? home.dataset.today + ', ' + then.toLocaleTimeString(language, { hour: 'numeric', minute: '2-digit' })
                        : days === 1 ? home.dataset.yesterday
                        : days < 7 ? then.toLocaleDateString(language, { weekday: 'long' })
                        : then.toLocaleDateString(language, { day: 'numeric', month: 'short' });
                }

                // ---- The sessions that are open, each with the picture it shows. The pictures are made here, from the tab itself,
                // and kept nowhere but in this page. A tab behind another one often draws nothing (a terminal has no size there): its
                // picture is taken when it leaves the front.
                const homeShots = new Map();
                const homeSince = new Map();
                try {
                    Object.entries(JSON.parse(localStorage.getItem(homeSinceKey) || '{}')).forEach(([id, time]) => homeSince.set(id, Number(time)));
                }
                catch {
                    // No storage: since now.
                }
                function openSessionTabs() {
                    return tabsRoot ? Array.from(tabsRoot.querySelectorAll('.session-tab:is([data-tab-kind="connection"], [data-tab-session="1"])')) : [];
                }
                function homeShot(id) {
                    const source = window.MatgateTabCanvas(id);
                    if (source && source.width && source.height) {
                        const small = homeShots.get(id) || document.createElement('canvas');
                        // Of a terminal the last lines, large enough to read; of a screen all of it.
                        const text = Number(source.dataset.textEnd) || 0;
                        const cutWidth = text ? Math.min(source.width, 1160) : source.width;
                        const cutHeight = text ? Math.min(source.height, Math.round(cutWidth * 0.475)) : source.height;
                        const cutTop = text ? Math.max(0, Math.min(text + 16, source.height) - cutHeight) : 0;
                        const width = Math.min(720, cutWidth);
                        const height = Math.max(1, Math.round(cutHeight * width / cutWidth));
                        if (small.width !== width || small.height !== height) {
                            small.width = width;
                            small.height = height;
                        }
                        try {
                            small.getContext('2d').drawImage(source, 0, cutTop, cutWidth, cutHeight, 0, 0, width, height);
                            homeShots.set(id, small);
                        }
                        catch {
                            // A picture that cannot be read: the one from before, or none.
                        }
                    }
                    return homeShots.get(id) || null;
                }
                // Called before another tab comes to the front.
                function keepTabShot() {
                    const id = activeTabId || activeShellTabId;
                    if (id && openSessionTabs().some(button => button.dataset.tabId === id)) {
                        homeShot(id);
                        window.MatgateKeepPreview?.(id);
                    }
                }
                function serverOfTab(button) {
                    const id = button.dataset.tabServer || (/\/([0-9a-fA-F-]{36})(\/|$|\?)/.exec(button.dataset.tabUrl || '') || [])[1] || '';
                    return { id, server: availableServers.find(entry => entry.id === id) || null };
                }
                function homeColourOf(id, server) {
                    const card = Array.from(document.querySelectorAll('[data-home2-card][data-card-server]')).find(entry => entry.dataset.cardServer === id);
                    const chip = !card && server ? document.querySelector('[data-home2-qc="' + String(server.protocol || '').toLowerCase() + '"]') : null;
                    return (card || chip) ? (card || chip).style.getPropertyValue('--proto') : '';
                }
                function renderHomeOpen() {
                    const section = document.querySelector('[data-home-open]');
                    const sessions = openSessionTabs();
                    const ids = new Set(sessions.map(button => button.dataset.tabId));
                    let changed = false;
                    sessions.forEach(button => {
                        if (!homeSince.has(button.dataset.tabId)) {
                            homeSince.set(button.dataset.tabId, Date.now());
                            changed = true;
                        }
                    });
                    // While the tabs of the last visit come back, those not there yet keep their time.
                    if (!restoringTabs) {
                        Array.from(homeShots.keys()).filter(id => !ids.has(id)).forEach(id => homeShots.delete(id));
                        Array.from(homeSince.keys()).filter(id => !ids.has(id)).forEach(id => {
                            homeSince.delete(id);
                            changed = true;
                        });
                    }
                    if (changed) {
                        try {
                            localStorage.setItem(homeSinceKey, JSON.stringify(Object.fromEntries(homeSince)));
                        }
                        catch {
                            // No storage: since this page was loaded.
                        }
                    }
                    if (!section) {
                        return;
                    }

                    section.hidden = !sessions.length;
                    if (startView !== 'home' || newConnectionPanel.classList.contains('hidden')) {
                        return;
                    }

                    const home = section.closest('[data-home]');
                    const list = section.querySelector('[data-home-lives]');
                    const before = new Map(Array.from(list.children).map(item => [item.dataset.homeLive, item]));
                    sessions.forEach((button, index) => {
                        const id = button.dataset.tabId;
                        let item = before.get(id);
                        before.delete(id);
                        if (!item) {
                            const { id: serverId, server } = serverOfTab(button);
                            item = document.createElement('button');
                            item.type = 'button';
                            item.className = 'home-live';
                            item.dataset.homeLive = id;
                            item.innerHTML = '<span class="home-live-shot"></span><span class="home-live-foot"><span class="home-sign"></span><span class="home-live-text"><strong></strong><small></small></span><span class="home-dot"></span></span>';
                            const icon = button.querySelector('.session-tab-title .icon, .session-tab-title svg');
                            const sign = icon ? icon.outerHTML : (server && server.iconHtml) || '';
                            item.querySelector('.home-sign').innerHTML = sign;
                            item.querySelector('.home-live-shot').innerHTML = sign;
                            const colour = homeColourOf(serverId, server);
                            if (colour) {
                                item.style.setProperty('--proto', colour);
                            }
                            item.addEventListener('click', () => {
                                const tab = openSessionTabs().find(entry => entry.dataset.tabId === id);
                                if (tab) {
                                    tab.querySelector('.session-tab-main').click();
                                }
                            });
                        }
                        const name = ((button.querySelector('.session-tab-title > span:last-child') || {}).textContent || '').trim();
                        const since = home.dataset.since.replace('{0}', homeWhen(homeSince.get(id), home).replace(home.dataset.today + ', ', ''));
                        const [title, note] = [item.querySelector('strong'), item.querySelector('small')];
                        if (title.textContent !== name || note.textContent !== since) {
                            title.textContent = name;
                            note.textContent = since;
                        }
                        item.dataset.tone = button.dataset.tone || '';
                        const shot = homeShot(id);
                        const frame = item.querySelector('.home-live-shot');
                        if (shot && shot.parentElement !== frame) {
                            frame.replaceChildren(shot);
                        }
                        if (list.children[index] !== item) {
                            list.insertBefore(item, list.children[index] || null);
                        }
                    });
                    before.forEach(item => item.remove());
                }
                window.setInterval(() => {
                    if (startView === 'home' && !document.hidden && !newConnectionPanel.classList.contains('hidden') && openSessionTabs().length) {
                        renderHomeOpen();
                    }
                }, 4000);

                // ---- A list or tiles
                function connectionsAs(of) {
                    try {
                        const chosen = localStorage.getItem(homeAsKey + of);
                        if (chosen === 'list' || chosen === 'tiles') {
                            return chosen;
                        }
                    }
                    catch {
                        // No storage: as it comes.
                    }
                    return of === 'home' ? 'tiles' : 'list';
                }
                function showConnectionsAs(section) {
                    const as = connectionsAs(section.dataset.asOf);
                    section.dataset.as = as;
                    // The full list is MatGate's own table (rows with a grip); as tiles it is the grid Home has.
                    if (section.dataset.asOf === 'list') {
                        const grid = section.querySelector('.home2-card-grid, .conn-cards');
                        grid.classList.toggle('home2-card-grid', as === 'list');
                        grid.classList.toggle('conn-cards', as !== 'list');
                    }
                    document.querySelectorAll('[data-as-switch="' + section.dataset.asOf + '"] [data-conn-as], [data-as-of="' + section.dataset.asOf + '"] [data-conn-as]')
                        .forEach(button => button.setAttribute('aria-pressed', button.dataset.connAs === as ? 'true' : 'false'));
                }

                // ---- An address as people type it: "ts01", "rdp://ts01:3390", "ssh root@web01", "10.0.0.5:22", "https://nas/"
                const homeKinds = { http: 'website', https: 'website', dav: 'webdav', davs: 'webdav', postgresql: 'postgres', sqlserver: 'mssql', cifs: 'smb' };
                const homePorts = { 21: 'ftp', 22: 'ssh', 80: 'website', 443: 'website', 445: 'smb', 1433: 'mssql', 3306: 'mysql', 3389: 'rdp', 5432: 'postgres', 5900: 'vnc', 5901: 'vnc', 8080: 'website', 8443: 'website' };
                function readAddress(text) {
                    const typed = text.trim();
                    const named = /^([a-z]+)(?::\/\/|\s+)(\S+)$/i.exec(typed);
                    const kind = named ? homeKinds[named[1].toLowerCase()] || named[1].toLowerCase() : '';
                    if (kind === 'website') {
                        return { kind, host: typed.replace(/\s+/, '://') };
                    }

                    let host = named ? named[2] : typed;
                    let user = '';
                    let port = '';
                    if (host.startsWith('\\\\')) {
                        return { kind: 'smb', host: host.slice(2).split('\\')[0] };
                    }
                    const at = host.lastIndexOf('@');
                    if (at > 0) {
                        user = host.slice(0, at);
                        host = host.slice(at + 1);
                    }
                    if (kind !== 'webdav') {
                        host = host.replace(/\/.*$/, '');
                        const ported = /^([^:]+|\[[^\]]+\]):(\d{1,5})$/.exec(host);
                        if (ported) {
                            host = ported[1];
                            port = ported[2];
                        }
                    }
                    return { kind: kind || homePorts[port] || (user ? 'ssh' : ''), host, port, user };
                }
                const looksLikeAddress = text => /^[a-z]+:\/\/\S+$/i.test(text) || (/^\S+$/.test(text) && /[.:@\\]/.test(text)) || /^(rdp|ssh|vnc|sftp|ftp|smb)\s+\S+$/i.test(text);

                // What stands in the field of Home, for a kind picked below it.
                const homeTyped = () => ((document.querySelector('[data-home-ask-input]') || {}).value || '').trim();

                // connect(kind, address): the quick connect of the start page (null without the right to it).
                function wireHome(root, connect) {
                    const home = root.querySelector('[data-home]');
                    barAskFrom = { root, connect };
                    root.querySelectorAll('[data-as-of]').forEach(showConnectionsAs);
                    root.querySelectorAll('[data-conn-as]').forEach(button => button.addEventListener('click', () => {
                        const of = (button.closest('[data-as-switch]') || {}).dataset?.asSwitch || button.closest('[data-as-of]').dataset.asOf;
                        try {
                            localStorage.setItem(homeAsKey + of, button.dataset.connAs);
                        }
                        catch {
                            // No storage: it stays as it is.
                        }
                        root.querySelectorAll('[data-as-of="' + of + '"]').forEach(showConnectionsAs);
                    }));
                    if (!home) {
                        return;
                    }

                    const hello = home.querySelector('[data-home-hello]');
                    const hour = new Date().getHours();
                    hello.textContent = hour >= 4 && hour < 11 ? hello.dataset.morning : hour >= 11 && hour < 18 ? hello.dataset.day : hello.dataset.evening;
                    home.querySelectorAll('[data-used]').forEach(entry => {
                        entry.textContent = homeWhen(Number(entry.dataset.used) * 1000, home);
                    });

                    const form = home.querySelector('[data-home-ask]');
                    if (form) {
                        wireHomeAsk(root, form, connect);
                    }
                    showStartView();
                }

                // Everything the list of connections has: the connections, the places, the shares.
                const homeCards = root => Array.from(root.querySelectorAll('[data-home2-card]')).filter(card => !card.closest('[data-home]'));
                const homeCardName = card => card.querySelector('h3').textContent.trim();
                function homeCardEntry(card, note) {
                    const sign = card.querySelector('.server-icon');
                    return {
                        sign: ((sign && sign.querySelector('.icon')) || { outerHTML: '' }).outerHTML,
                        colour: (sign && sign.style.getPropertyValue('--proto')) || card.style.getPropertyValue('--proto'),
                        name: homeCardName(card),
                        note: note || ((card.querySelector('.connection-choice-where') || card.querySelector('.badge') || {}).textContent || '').trim(),
                        run: () => card.querySelector('.connection-choice-actions button, .connection-choice-actions a').click()
                    };
                }

                // What was typed into a field, as rows to choose from: each with what it does.
                function homeMatches(root, typed, connect, connectText) {
                    const words = typed.toLowerCase().split(/\s+/).filter(Boolean);
                    const rank = card => {
                        const name = homeCardName(card).toLowerCase();
                        return name === typed.toLowerCase() ? 0 : name.startsWith(words[0]) ? 1 : name.includes(words[0]) ? 2 : 3;
                    };
                    const found = homeCards(root).filter(card => words.every(word => (card.dataset.search || '').includes(word)))
                        .sort((a, b) => rank(a) - rank(b) || Number(b.dataset.cardUsed || 0) - Number(a.dataset.cardUsed || 0))
                        .slice(0, 6);
                    const act = found.map(card => homeCardEntry(card));
                    // An address one can connect to: with the kind it names or its port stands for, or else with the kinds of the
                    // user's quick connect. One of them comes first where nothing saved is at exactly this address: Enter on
                    // "10.0.0.5" must not open the "10.0.0.50" that is on the list.
                    if (connect && (looksLikeAddress(typed) || !found.length)) {
                        const address = readAddress(typed);
                        const all = Array.from(root.querySelectorAll('[data-home2-qc-proto]'));
                        const pills = Array.from(root.querySelectorAll('.home-quick [data-home2-qc]'));
                        const named = all.filter(option => option.dataset.home2QcProto === address.kind);
                        const kinds = named.length ? named : (pills.length ? pills : all).slice(0, 5);
                        const entries = kinds.map(option => ({
                            sign: option.querySelector('.icon').outerHTML,
                            colour: homeKindColour(option),
                            name: connectText.replace('{0}', option.querySelector('.kind-name, .home2-proto-chip-name').textContent.trim()),
                            note: typed,
                            run: () => connect(option.dataset.home2Qc || option.dataset.home2QcProto, address)
                        }));
                        const known = found.some(card => homeCardName(card).toLowerCase() === typed.toLowerCase()
                            || (card.querySelector('.connection-choice-where')?.textContent || '').toLowerCase().endsWith(' ' + address.host.toLowerCase()));
                        if (!known) {
                            act.unshift(...entries.splice(0, 1));
                        }
                        act.push(...entries);
                    }
                    return act;
                }
                const homeKindColour = option => option.style.getPropertyValue('--proto') || (option.querySelector('[style*="--proto"]') || option).style.getPropertyValue('--proto');

                function homeRow(id, entry, act) {
                    const row = document.createElement('div');
                    row.id = id;
                    row.className = 'home-hit';
                    row.setAttribute('role', 'option');
                    if (entry.colour) {
                        row.style.setProperty('--proto', entry.colour);
                    }
                    row.innerHTML = '<span class="home-sign">' + entry.sign + '</span><span class="home-hit-text"><strong></strong><small></small></span>';
                    row.querySelector('strong').textContent = entry.name;
                    row.querySelector('small').textContent = entry.note;
                    // Before the field loses the focus, and with it the list goes.
                    row.addEventListener('pointerdown', event => event.preventDefault());
                    row.addEventListener('click', act);
                    return row;
                }

                function wireHomeAsk(root, form, connect) {
                    const input = form.querySelector('[data-home-ask-input]');
                    const box = form.querySelector('.home-hits');
                    if (window.matchMedia('(max-width: 720px)').matches) {
                        input.placeholder = input.dataset.short;
                    }
                    let picked = 0;
                    const rows = () => Array.from(box.querySelectorAll('[role="option"]'));
                    const pick = index => {
                        const all = rows();
                        picked = all.length ? (index + all.length) % all.length : 0;
                        all.forEach((row, place) => row.setAttribute('aria-selected', place === picked ? 'true' : 'false'));
                        if (all[picked]) {
                            input.setAttribute('aria-activedescendant', all[picked].id);
                        }
                    };
                    const show = open => {
                        box.hidden = !open;
                        input.setAttribute('aria-expanded', open ? 'true' : 'false');
                        if (!open) {
                            input.removeAttribute('aria-activedescendant');
                        }
                    };
                    const clear = () => {
                        input.value = '';
                        show(false);
                    };
                    const search = () => {
                        const typed = input.value.trim();
                        if (!typed) {
                            show(false);
                            return;
                        }

                        const act = homeMatches(root, typed, connect, box.dataset.connect);
                        box.replaceChildren(...act.map((entry, index) => homeRow('home-hit-' + index, entry, () => {
                            clear();
                            entry.run();
                        })));
                        if (!act.length) {
                            const none = document.createElement('p');
                            none.textContent = box.dataset.none;
                            box.append(none);
                        }
                        show(true);
                        pick(0);
                    };
                    input.addEventListener('input', search);
                    input.addEventListener('focus', () => input.value.trim() && search());
                    input.addEventListener('blur', () => show(false));
                    input.addEventListener('keydown', event => {
                        if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                            if (!box.hidden) {
                                event.preventDefault();
                                pick(picked + (event.key === 'ArrowDown' ? 1 : -1));
                            }
                        }
                        else if (event.key === 'Escape') {
                            event.preventDefault();
                            clear();
                        }
                    });
                    form.addEventListener('submit', event => {
                        event.preventDefault();
                        if (!input.value.trim()) {
                            // Nothing typed: the dialog of the quick connect, or the cursor in the field.
                            if (connect) {
                                connect();
                            }
                            else {
                                input.focus();
                            }
                            return;
                        }

                        // The list is open with what the arrows chose; it is only made again where it was closed.
                        if (box.hidden) {
                            search();
                        }
                        const row = rows()[picked];
                        if (row) {
                            row.click();
                        }
                    });
                }

                // ---- The field of the bar (a wide screen): what Home offers, over whatever is in front. Nothing around it moves.
                let barAskFrom = null;  // the start page it takes from, as it is now
                let barAskButton = null; // what opened it: the "+", the search, or the capsule of the max view
                let barAskPicked = 0;
                function openBarAsk(button) {
                    const box = document.getElementById('bar-ask');
                    if (!box || !barAskFrom) {
                        activateNewConnectionTab();
                        return;
                    }

                    closeBarAsk();
                    window.MatgateCloseMenus();
                    barAskButton = button;
                    button.setAttribute('aria-expanded', 'true');
                    const at = button.getBoundingClientRect();
                    box.hidden = false;
                    box.style.left = Math.round(Math.max(12, Math.min(at.left - 40, window.innerWidth - box.offsetWidth - 12))) + 'px';
                    box.style.top = Math.round(at.bottom + 14) + 'px';
                    const { root, connect } = barAskFrom;
                    const pills = Array.from(root.querySelectorAll('.home-quick [data-home2-qc]'));
                    const kinds = pills.length ? pills : Array.from(root.querySelectorAll('[data-home2-qc-proto]'));
                    const row = box.querySelector('[data-bar-ask-kinds]');
                    row.hidden = !connect || !kinds.length;
                    row.replaceChildren(...(connect ? kinds : []).map(kind => {
                        const chip = document.createElement('button');
                        chip.type = 'button';
                        chip.className = 'bar-ask-kind';
                        chip.dataset.barAskKind = kind.dataset.home2Qc || kind.dataset.home2QcProto;
                        chip.style.setProperty('--proto', homeKindColour(kind));
                        chip.innerHTML = kind.querySelector('.icon').outerHTML + '<span></span>';
                        chip.lastElementChild.textContent = kind.querySelector('.kind-name, .home2-proto-chip-name').textContent.trim();
                        chip.addEventListener('click', () => {
                            const typed = box.querySelector('input').value.trim();
                            closeBarAsk();
                            connect(chip.dataset.barAskKind, typed ? readAddress(typed) : null);
                        });
                        return chip;
                    }));
                    const input = box.querySelector('input');
                    input.value = '';
                    fillBarAsk();
                    input.focus({ preventScroll: true });
                }
                // back: the keyboard goes back to where it was - the session in front, else the button.
                function closeBarAsk(back) {
                    const box = document.getElementById('bar-ask');
                    if (!box || box.hidden) {
                        return;
                    }

                    box.hidden = true;
                    const button = barAskButton;
                    barAskButton = null;
                    button?.setAttribute('aria-expanded', 'false');
                    if (back) {
                        const target = deskOn() ? clipTarget() : null;
                        (target || button)?.focus();
                    }
                }
                function pickBarAsk(index) {
                    const box = document.getElementById('bar-ask');
                    const rows = Array.from(box.querySelectorAll('[role="option"]'));
                    barAskPicked = rows.length ? (index + rows.length) % rows.length : 0;
                    rows.forEach((row, place) => row.setAttribute('aria-selected', place === barAskPicked ? 'true' : 'false'));
                    const input = box.querySelector('input');
                    if (rows[barAskPicked]) {
                        input.setAttribute('aria-activedescendant', rows[barAskPicked].id);
                        rows[barAskPicked].scrollIntoView({ block: 'nearest' });
                    }
                    else {
                        input.removeAttribute('aria-activedescendant');
                    }
                }
                function fillBarAsk() {
                    const box = document.getElementById('bar-ask');
                    const list = document.getElementById('bar-ask-rows');
                    const { root, connect } = barAskFrom;
                    const typed = box.querySelector('input').value.trim();
                    let count = 0;
                    const rowsOf = entries => entries.map(entry => homeRow('bar-ask-row-' + count++, entry, () => {
                        closeBarAsk();
                        entry.run();
                    }));
                    list.classList.toggle('bar-ask-rows--found', !!typed);
                    if (typed) {
                        const rows = rowsOf(homeMatches(root, typed, connect, list.dataset.connect));
                        const none = document.createElement('p');
                        none.textContent = list.dataset.none;
                        list.replaceChildren(...(rows.length ? rows : [none]));
                        pickBarAsk(0);
                        return;
                    }

                    // The favourites (without one: the first connections), in the order Home has them, and what was used last beside them.
                    const cards = homeCards(root).filter(card => card.dataset.cardServer);
                    const starred = cards.filter(card => (sidebarData.favorites || []).includes(card.dataset.cardServer));
                    const first = (starred.length ? starred : cards).slice(0, 6);
                    const recent = cards.filter(card => Number(card.dataset.cardUsed || 0) > 0 && first.indexOf(card) < 0)
                        .sort((a, b) => Number(b.dataset.cardUsed) - Number(a.dataset.cardUsed)).slice(0, 6);
                    const home = root.querySelector('[data-home]');
                    const part = (title, entries) => {
                        const group = document.createElement('div');
                        group.setAttribute('role', 'group');
                        group.setAttribute('aria-label', title);
                        const head = document.createElement('p');
                        head.className = 'bar-ask-title';
                        head.textContent = title;
                        group.append(head, ...rowsOf(entries));
                        return group;
                    };
                    const kindOf = card => card.hasAttribute('data-card-open') ? list.dataset.open : ((card.querySelector('.badge') || {}).textContent || '').trim();
                    const parts = [];
                    if (first.length) {
                        parts.push(part(starred.length ? list.dataset.favorites : list.dataset.all, first.map(card => homeCardEntry(card, kindOf(card)))));
                    }
                    if (recent.length) {
                        parts.push(part(list.dataset.recent, recent.map(card => homeCardEntry(card, home ? homeWhen(Number(card.dataset.cardUsed) * 1000, home) : kindOf(card)))));
                    }
                    list.replaceChildren(...parts);
                    pickBarAsk(0);
                }
                (() => {
                    const box = document.getElementById('bar-ask');
                    if (!box) {
                        return;
                    }

                    // Over the whole page, and above the picture of a session.
                    document.body.appendChild(box);
                    const input = box.querySelector('input');
                    input.addEventListener('input', fillBarAsk);
                    input.addEventListener('keydown', event => {
                        if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                            event.preventDefault();
                            pickBarAsk(barAskPicked + (event.key === 'ArrowDown' ? 1 : -1));
                        }
                    });
                    box.addEventListener('keydown', event => {
                        if (event.key === 'Escape') {
                            event.preventDefault();
                            event.stopPropagation();
                            closeBarAsk(true);
                        }
                    });
                    box.querySelector('form').addEventListener('submit', event => {
                        event.preventDefault();
                        box.querySelectorAll('[role="option"]')[barAskPicked]?.click();
                    });
                    box.querySelectorAll('.bar-ask-end').forEach(end => end.addEventListener('click', () => closeBarAsk()));
                    // Beside it - also into the page of a session, whose presses never reach this document.
                    document.addEventListener('pointerdown', event => {
                        if (event.target instanceof Element && !box.contains(event.target)) {
                            closeBarAsk();
                        }
                    }, true);
                    window.addEventListener('blur', () => window.setTimeout(() => {
                        if (document.activeElement instanceof HTMLIFrameElement) {
                            closeBarAsk();
                        }
                    }, 0));
                    window.addEventListener('resize', () => closeBarAsk());
                })();

        """;
}
