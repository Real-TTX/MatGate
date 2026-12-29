using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using Matgate.Agent.Setup;

namespace Matgate.Agent.Ui;

// The icon in the notification area, as every tray of the Mat family (TRAY-01 ... TRAY-05): a separate process in the session of
// whoever is signed in (the agent runs as the system's service and can show nothing). It only LOOKS at the agent (the status
// channel, which carries no secret), opens windows and asks - with administrator rights - for the agent to start, stop or
// restart; it never talks to MatGate. Quitting it ends the icon, never the agent (AGENT-04).
internal sealed class AgentTray
{
    // How long a start is given before a silent agent counts as stopped: at sign-in the agent and this icon start together, and a
    // service that was just asked to start needs a moment too.
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(90);

    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    // Step 11 B: the red frame and the bar while somebody looks at a device that an app or a QuickDesk session set up.
    private readonly ViewerOverlay _overlay = new();
    private int _ticks;
    private MatInfoWindow? _info;
    private ConnectionWindow? _connection;
    private AgentStatus.Snapshot? _status;
    private SetupOptions? _installed;
    private MatState _state = MatState.NotSetUp;
    private string _detail = "";
    // What a person sees of it: the state, or on a Mac that a permission is missing.
    private MatState _shownState = MatState.NotSetUp;
    private string _shownDetail = "";
    // A Mac whose screen is set up: what macOS allows the agent; null when it is not known, or does not matter.
    private (bool Screen, bool Input)? _allowed = null;
#if AGENT_UNIX
    private DateTime _askAllowedAt = DateTime.MinValue;
    private MacPermissionWindow? _permissions;
#endif
    private DateTime _waitUntil = DateTime.UtcNow + StartGrace;

    // The program file as it was when this process started: an update puts a new one there, and the icon then starts again from it -
    // otherwise it would show the old version until the next sign-in.
    private readonly (DateTime, long) _startedFrom;

    // Linux and macOS: whether this icon was one that starts at sign-in, and runs from the installed program (EndsItself).
    private readonly bool _startsAtSignIn = StartsAtSignIn;
    private readonly bool _isInstalled = string.Equals(Environment.ProcessPath, AgentInstall.InstalledProgram, StringComparison.Ordinal);

    // A tray never runs as SYSTEM (Run refuses: the screen helper starts it with the person's own token, and an older tray of SYSTEM that restarts after an update ends at once). Should
    // one get this far all the same, it opens nothing - no Explorer, no setup - on the person's desktop.
#if AGENT_WINDOWS
    private static bool AsSystem { get; } = SessionNative.IsLocalSystem;
#else
    private static bool AsSystem => false;
#endif

    // A device that is looked at shows its notice from this icon: ending it while somebody looks is refused (the Info window says why). The helper starts it again if it was ended some other way.
    private void Quit()
    {
        if (_status is { Desk: true, Viewed: true })
        {
            ShowInfo();
            return;
        }

        _lifetime.Shutdown();
    }

    private AgentTray(AgentApp app, IClassicDesktopStyleApplicationLifetime lifetime, (DateTime, long) startedFrom)
    {
        _lifetime = lifetime;
        _startedFrom = startedFrom;
        _menu = new MatTrayMenu(AgentInstall.DisplayName, AgentVersion.Number, quit: Quit)
        {
            // "MatGate Agent öffnen": the agent has no page of its own and does not know the address of the MatGate that connects
            // to it, so it opens Info (TRAY-01: the window, or the web page, or Info).
            Open = ShowInfo,
            Info = ShowInfo,
            SetUp = OpenSetup,
            LogFolder = ShowLog,
        };
        Look();
        Describe();
        _tray = new MatTray(app, _menu, OperatingSystem.IsMacOS() ? AgentMark.MenuBar(128) : AgentMark.Picture(128));
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
#if AGENT_UNIX
        if (OperatingSystem.IsLinux())
        {
            TrayHost.Watch(() =>
            {
                foreach (var icon in Avalonia.Controls.TrayIcon.GetIcons(app) ?? [])
                {
                    icon.IsVisible = false;
                    icon.IsVisible = true;
                }
            });
        }
#endif
    }

    // "Einrichten …": the setup window. On Windows it needs administrator rights to open at all; on Linux and
    // macOS it opens as this person and asks for an administrator's rights when it installs.
    private static void OpenSetup()
    {
        if (AsSystem)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            _ = Task.Run(() => AgentInstall.RunElevated([], wait: false));
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(AgentInstall.Program) { UseShellExecute = false, ArgumentList = { "setup-window" } });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // The program is gone: nothing to set up with.
        }
    }

    // One icon per signed-in person; a second start (the Start menu entry while the icon runs) asks the running one to show Info - one of the screen helper ("tray --ensure") only
    // makes sure it runs. Never as SYSTEM: such a tray on a person's desktop would show the agent's token (Verbindungsdaten), open Explorer and start, stop and restart the service
    // for whoever sits there or steers the PC. Agent 0.20 started it so; that tray restarts itself from the new program after the update - and ends here. The helper then starts
    // the person's own within 20 s (NoticeKeeper).
    public static int Run(string[] args)
    {
        if (AsSystem)
        {
            AgentLog.Write("Tray: not started - it runs as SYSTEM, never on a person's desktop.");
            return 0;
        }

#if AGENT_UNIX
        var screen = TrayPlace.Screen(Environment.GetEnvironmentVariable("DISPLAY"));
#else
        string? screen = null;
#endif
        using var single = new MatSingleInstance(Matgate.Agent.Desk.DeskNoticeKeeper.TrayProduct, screen);
        var ensure = args.Contains(Matgate.Agent.Desk.DeskNoticeKeeper.EnsureArgument);
        var restartService = args.Contains(RestartArgument);
        string[] wish = ensure ? [Matgate.Agent.Desk.DeskNoticeKeeper.Ensure] : [restartService ? RestartWish : "info"];
#if AGENT_UNIX
        if (!AgentApp.HasDisplay)
        {
            Console.WriteLine("The icon needs a desktop. \"matgate-agent status\" shows the state here.");
            return 2;
        }

        if (!TrayPlace.Take(TrayPlace.Folder(), screen, out var place))
        {
            single.Knock(wish, TimeSpan.FromSeconds(5));
            return 0;
        }

        using var held = place;
#endif
        if (!single.TryClaim(wish))
        {
            return 0;
        }

        // Looked at before the wait: a Mac whose display sleeps for days may get an update meanwhile.
        var startedFrom = Stamp();
        // While the display of a Mac sleeps no window can start, and the icon would be missing until the next sign-in. Only the icon waits (one per person, it has claimed its place
        // above), never the agent itself.
        MatDisplay.WaitUntilOn(args);
        var restart = false;
        int code;
        try
        {
            code = AgentApp.Run(Start);
        }
        catch (Exception exception) when (OperatingSystem.IsLinux() && exception.Message.Contains("XOpenDisplay", StringComparison.Ordinal))
        {
            // Avalonia's own words for it: DISPLAY names a screen nobody shows (any more).
            Console.WriteLine($"The icon cannot reach the desktop (DISPLAY={Environment.GetEnvironmentVariable("DISPLAY")}).");
            return 2;
        }

        void Start(AgentApp app, IClassicDesktopStyleApplicationLifetime lifetime)
        {
            var tray = new AgentTray(app, lifetime, startedFrom);
            single.SecondStart += (_, started) =>
            {
                // The helper only asks whether a tray runs: no window for that.
                if (!started.Contains(Matgate.Agent.Desk.DeskNoticeKeeper.Ensure))
                {
                    Dispatcher.UIThread.Post(() => tray.Open(started.Contains(RestartWish)));
                }
            };
            if (restartService || args.Contains(InfoArgument))
            {
                Dispatcher.UIThread.Post(() => tray.Open(restartService));
            }

            tray.RestartRequested += () =>
            {
                restart = true;
                lifetime.Shutdown();
            };
        }

        if (restart)
        {
            single.Dispose();
#if AGENT_UNIX
            held?.Dispose();
            if (UnixInstaller.RestartTrayJob())
            {
                return code;
            }
#endif
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "tray") { UseShellExecute = false });
        }

        return code;
    }

    // The entry in the menu of the applications (Linux): Info even when no icon ran yet, and its "Dienst neu starten ..." - with
    // Info, which shows the state afterwards where the desktop shows no icon.
    private const string InfoArgument = "--info";
    private const string RestartArgument = "--restart";
    private const string RestartWish = "restart";

    private void Open(bool restartService)
    {
        ShowInfo();
        if (restartService)
        {
            Control("restart");
        }
    }

    // Linux and macOS: nobody ends the icons of the signed-in people when the agent is removed, or set up without one. They see it.
    internal static bool EndsItself(bool startedAtSignIn, bool startsAtSignIn, bool programThere) =>
        !programThere || (startedAtSignIn && !startsAtSignIn);

#if AGENT_UNIX
    private static bool StartsAtSignIn => File.Exists(UnixInstaller.TrayAutostartPath);
#else
    private static bool StartsAtSignIn => true;
#endif

    private event Action? RestartRequested;

    // Whether the icon starts again from the program file: an update has replaced it (default: the file could not be read), and a window can start now. While the display of a Mac sleeps the
    // icon that runs stays as it is; it asks again every four seconds, so the new one comes when somebody is back.
    internal static bool StartsAgain((DateTime, long) startedFrom, (DateTime, long) now) =>
        startedFrom != default && now != default && now != startedFrom && MatDisplay.IsOn;

    private static (DateTime, long) Stamp()
    {
        try
        {
            var file = new FileInfo(Environment.ProcessPath!);
            return (file.LastWriteTimeUtc, file.Length);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private void Look()
    {
        _installed = AgentInstall.FindExisting();
        _status = AgentStatus.QueryInstalled();
    }

    private void Refresh()
    {
        Look();
#if AGENT_UNIX
        AskAllowed();
#endif
        // The notice on the PC follows every look at the agent (every two seconds); the rest of the icon is redrawn every fourth second as before.
        _overlay.Update(_status);
        if (++_ticks % 2 != 0)
        {
            return;
        }

        if (!OperatingSystem.IsWindows() && EndsItself(_startsAtSignIn, StartsAtSignIn, !_isInstalled || File.Exists(AgentInstall.InstalledProgram)))
        {
            _lifetime.Shutdown();
            return;
        }

        Describe();
        if (_state.Kind == MatStateKind.Running)
        {
            // Seen running: from now on silence means stopped, not starting.
            _waitUntil = DateTime.MinValue;
            if (StartsAgain(_startedFrom, Stamp()))
            {
                RestartRequested?.Invoke();
                return;
            }
        }

        _tray.Refresh();
        if (_info is { IsVisible: true })
        {
            FillInfo(_info);
        }
    }

    // The state, the one sentence that explains it (TRAY-02, TRAY-05) and what the menu offers for it.
    private void Describe()
    {
        // Linux: systemd is asked only when the agent does not answer, and what it says ends the waiting.
        var asksService = !OperatingSystem.IsLinux() || _status is null;
        var running = asksService ? AgentInstall.ServiceRunning() : null;
        var starting = DateTime.UtcNow < _waitUntil && !(OperatingSystem.IsLinux() && running == false);
        (_state, _detail) = StateOf(_status, _installed, asksService ? AgentInstall.ServiceBusy() : null, running, starting);
        (_shownState, _shownDetail) = WithPermissions(_state, _detail, _allowed);
        _menu.State = _shownState;
        _menu.TooltipText = _status is null ? null : $"Port {_status.Port}";
        _menu.ClearOwn();
        var isSetUp = _installed is not null || File.Exists(AgentInstall.InstalledProgram);
#if AGENT_UNIX
        if (PermissionItem(_allowed) is { } allow)
        {
            _menu.AddOwn(allow, ShowPermissions);
        }

#endif
        if (isSetUp)
        {
            _menu.AddOwn("Verbindungsdaten …", ShowConnectionDetails);
        }

        // Start a stopped agent, stop or restart a running one - with the shield: it takes administrator rights.
        var stopped = _state.Kind == MatStateKind.Stopped;
        var up = _state.Kind is MatStateKind.Running or MatStateKind.Waiting;
        _menu.AddService(MatServiceAction.Start, () => Control("start"), enabled: isSetUp && stopped);
        _menu.AddService(MatServiceAction.Stop, () => Control("stop"), enabled: isSetUp && up);
        _menu.AddService(MatServiceAction.Restart, () => Control("restart"), enabled: isSetUp && up);
    }

    // The item of the menu for what is missing; null when nothing is.
    internal static string? PermissionItem((bool Screen, bool Input)? allowed) => allowed switch
    {
        { Screen: false } => "Bildschirm freigeben …",
        { Input: false } => "Maus und Tastatur freigeben …",
        _ => null,
    };

    // An agent that runs but may not show or steer this Mac needs attention: amber, with where to go. Every other state says more.
    internal static (MatState State, string Detail) WithPermissions(MatState state, string detail, (bool Screen, bool Input)? allowed) =>
        state.Kind != MatStateKind.Running || PermissionItem(allowed) is not { } item
            ? (state, detail)
            : (MatState.Custom("Freigabe fehlt", "--mat-warning", MatStateMark.Ring),
                (allowed is { Screen: false } ? "MatGate kann den Bildschirm noch nicht zeigen." : "MatGate kann Maus und Tastatur noch nicht bedienen.") + $" „{item}“ im Menü.");

#if AGENT_UNIX
    // Asked by a process of its own, in the background: often while something is missing, rarely once all is there. macOS answers for
    // the program responsible for the process, so only an icon that launchd started knows it.
    private void AskAllowed()
    {
        if (!OperatingSystem.IsMacOS() || !UnixInstaller.IsTrayJob || DateTime.UtcNow < _askAllowedAt)
        {
            return;
        }

        if (!UnixInstaller.ScreenIsSetUp)
        {
            _allowed = null;
            return;
        }

        _askAllowedAt = DateTime.MaxValue;
        _ = Task.Run(() =>
        {
            try
            {
                return Matgate.Agent.Unix.Screen.MacPermissions.Parse(Matgate.Agent.Unix.Screen.MacPermissions.Fresh());
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                // The moment an update replaces the program.
                return null;
            }
        }).ContinueWith(done => Dispatcher.UIThread.Post(() =>
        {
            _allowed = done.Result ?? _allowed;
            _askAllowedAt = DateTime.UtcNow + (_allowed is { Screen: true, Input: true } ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(20));
        }));
    }

    private void ShowPermissions()
    {
        if (_permissions is null)
        {
            // It asks macOS for what is missing, which also puts the agent into the lists there.
            var session = new MacSession();
            session.WatchPermissions();
            _permissions = new MacPermissionWindow(session.Permissions);
            _permissions.Closed += (_, _) =>
            {
                _permissions = null;
                session.Dispose();
                // The menu follows at once.
                if (_askAllowedAt != DateTime.MaxValue)
                {
                    _askAllowedAt = DateTime.MinValue;
                }
            };
        }

        _permissions.Show();
        _permissions.BringToFront();
    }
#endif

    // Amber is a start or a stop under way - a service that is starting or stopping, or a start that was asked for a moment ago.
    internal static (MatState State, string Detail) StateOf(AgentStatus.Snapshot? status, SetupOptions? installed, bool? serviceBusy, bool? serviceRunning, bool starting)
    {
        var noun = installed?.Mode == "service" ? "Dienst" : "Agent";
        if (status is not null)
        {
            if (status.Viewed)
            {
                // A machine that is shared must show when somebody looks, even if nobody sits at it to be asked (the desk device of an app: no question at the machine).
                return (MatState.Custom("Bildschirm wird angesehen", "--mat-accent", MatStateMark.Dot), "Jemand sieht gerade den Bildschirm dieses Rechners über MatGate. Wer und von wann bis wann, steht im Protokoll von MatGate.");
            }

            // Whether MatGate is connected right now is left out on purpose: MatGate keeps its connection open while idle, so
            // "connected" said nothing. Who connected when is in the log.
            return (MatState.Running, $"Bereit für MatGate auf Port {status.Port}. Wer sich wann verbunden hat, steht im Log.");
        }

        if (installed is null && !File.Exists(AgentInstall.InstalledProgram) && !Machine.Sample)
        {
            return (MatState.NotSetUp, "Der Agent ist auf diesem Rechner nicht eingerichtet. „Einrichten …“ im Menü richtet ihn ein.");
        }

        var port = installed?.Port ?? 7488;
        if (serviceBusy == true || starting)
        {
            return (MatState.Waiting, $"Der {noun} startet gerade und ist gleich auf Port {port} bereit.");
        }

        return serviceRunning == true
            ? (MatState.Stopped, "Der Dienst läuft, antwortet aber nicht. „Dienst neu starten …“ im Menü, oder das Log ansehen.")
            : (MatState.Stopped, $"Installiert, aber der {noun} läuft nicht. „Dienst starten …“ im Menü, oder das Log ansehen.");
    }

    private void Control(string command)
    {
        // Asked in the background: the question for administrator rights must not hold the icon.
        _ = Task.Run(() => Ask(command)).ContinueWith(done =>
        {
            if (done.Result == Asked.Done && command != "stop")
            {
                _waitUntil = DateTime.UtcNow + StartGrace;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (done.Result == Asked.NotPossible)
                {
                    ShowTerminal(OperatingSystem.IsLinux() ? $"sudo systemctl {command} matgate-agent" : $"sudo {AgentInstall.InstalledProgram} {command}");
                }

                Refresh();
            });
        });

        static Asked Ask(string command)
        {
#if AGENT_UNIX
            if (OperatingSystem.IsLinux())
            {
                return LinuxDesktop.Control(command);
            }
#endif
            return AgentInstall.Ask([command]);
        }
    }

    private static void ShowTerminal(string command)
    {
        var window = new TerminalWindow(command);
        window.Show();
        window.BringToFront();
    }

    // Windows: the folder. Linux and macOS: only root may look into it, so the end of the log is read with an administrator's
    // rights and shown here.
    private static void ShowLog()
    {
        if (AsSystem)
        {
            return;
        }

        if (OperatingSystem.IsWindows() || AgentInstall.IsElevated)
        {
            AgentInstall.OpenFolder(AgentInstall.DataFolder);
            return;
        }

        _ = Task.Run(() =>
        {
            var lines = new List<string>();
            var asked = AgentInstall.Ask(["log"], output: line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            });
            Dispatcher.UIThread.Post(() =>
            {
                if (asked == Asked.Done)
                {
                    var window = new LogWindow(string.Join('\n', lines));
                    window.Show();
                    window.BringToFront();
                }
                else if (asked == Asked.NotPossible)
                {
                    ShowTerminal($"sudo tail -n 200 \"{Path.Combine(AgentInstall.DataFolder, "agent.log")}\"");
                }
            });
        });
    }

    // The facts of Info (TRAY-05): machine, port, mode, started, version, terminals, data folder. Never the token (AGENT-03).
    internal static IReadOnlyList<MatFact> Facts(AgentStatus.Snapshot? status, SetupOptions? installed)
    {
        var facts = new List<MatFact> { new("Rechner", Machine.Name) };
        if (status is not null || installed is not null)
        {
            facts.Add(new("Port", (status?.Port ?? installed?.Port ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        if (installed is not null)
        {
            facts.Add(new("Modus", AgentInstall.ModeText(installed)));
        }

        if (status is not null)
        {
            facts.Add(new("Gestartet", $"{status.Started:dd.MM.yyyy HH:mm} Uhr"));
            // Worth knowing before a restart - it ends them.
            facts.Add(new("Terminals", status.Terminals == 0 ? "keine offen" : $"{status.Terminals} offen"));
            facts.Add(new("Bildschirm", status.Viewed ? "wird gerade angesehen" : "niemand sieht zu"));
            // Step 11 B: a PC that was set up for remote maintenance says by whom (and how to remove it).
            if (status.Desk && ViewerOverlay.DescribeOrigin(status.Supporter, status.ServerName) is { } origin)
            {
                facts.Add(new("Fernwartung", origin + " - entfernen: Windows unter Programme und Features, macOS mit dem Skript im Ordner Programme"));
            }
        }

        facts.Add(new("Datenordner", InstallFolders.Data, IsMono: true));
        return facts;
    }

    internal static MatInfoWindow InfoWindow(MatState state, string detail, AgentStatus.Snapshot? status, SetupOptions? installed, Action? connectionDetails, Action? logFolder)
    {
        var version = status?.Version is { Length: > 0 } running ? AgentVersion.Normalize(running) : AgentVersion.Number;
        var window = new MatInfoWindow(new MatInfo(AgentInstall.DisplayName, version, AgentVersion.ChannelOf(version), state, detail, Facts(status, installed))
        {
            Logo = AgentMark.Picture(96),
            Open = connectionDetails,
            OpenLogFolder = logFolder,
        });
        // The agent has nothing to open but what MatGate needs to reach it.
        window.OpenButton.Content = "Verbindungsdaten";
        if (OperatingSystem.IsLinux())
        {
            // The fonts there are wider: the version stays readable next to the three buttons.
            window.Width = 690;
        }

        return window;
    }

    private void ShowInfo()
    {
        if (_info is null)
        {
            _info = InfoWindow(_shownState, _shownDetail, _status, _installed, ShowConnectionDetails, ShowLog);
            _info.Closed += (_, _) => _info = null;
        }

        FillInfo(_info);
        _info.Show();
        _info.BringToFront();
    }

    // Drawn again every few seconds while Info is open.
    private void FillInfo(MatInfoWindow window)
    {
        window.StateDot.State = _shownState;
        window.Facts.Facts = Facts(_status, _installed);
        if (window.Body.Children.Count > 1 && window.Body.Children[1] is TextBlock sentence)
        {
            sentence.Text = _shownDetail;
        }
    }

    private void ShowConnectionDetails()
    {
        if (_connection is { IsVisible: true })
        {
            _connection.BringToFront();
            return;
        }

        // The settings are for administrators (on Windows in user mode also the user's): where they cannot be read, the same
        // window is opened by a second start with administrator rights.
        var window = ConnectionWindow.TryCreate(out var denied);
        if (window is not null)
        {
            Show(window);
            return;
        }

        if (!denied)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            _ = Task.Run(() => AgentInstall.RunElevated(["connection-info"], wait: false));
            return;
        }

        // Linux and macOS: the values are read with an administrator's rights, the window is this person's.
        _ = Task.Run(() =>
        {
            SetupResult? values = null;
            var asked = AgentInstall.Ask(["connection-json"], wait: true, line =>
            {
                if (line.StartsWith("RESULT ", StringComparison.Ordinal))
                {
                    values = System.Text.Json.JsonSerializer.Deserialize<SetupResult>(line[7..]);
                }
            });
            if (values is { } read)
            {
                Dispatcher.UIThread.Post(() => Show(new ConnectionWindow(read.Token, read.Fingerprint, read.Port)));
            }
            else if (asked == Asked.NotPossible)
            {
                Dispatcher.UIThread.Post(() => ShowTerminal($"sudo {AgentInstall.InstalledProgram} connection-info"));
            }
        });

        void Show(ConnectionWindow shown)
        {
            _connection = shown;
            shown.Closed += (_, _) => _connection = null;
            shown.Show();
            shown.BringToFront();
        }
    }
}

// Host, port, password, fingerprint - what MatGate needs, ready to copy (AGENT-02), with the sentence that the password is the only
// key (AGENT-03).
internal sealed class ConnectionWindow : MatWindow
{
    public ConnectionWindow(string token, string fingerprint, int port)
    {
        Width = 630;
        Height = 470;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = $"{AgentInstall.DisplayName} – Verbindungsdaten";
        var body = new StackPanel { Margin = new Avalonia.Thickness(28, 22, 28, 20) };
        body.Children.Add(new TextBlock
        {
            Text = "In MatGate eine Verbindung vom Typ „Agent“ anlegen, diese Werte eintragen und „Zertifikat ignorieren“ anhaken.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 16),
        });
        foreach (var field in ConnectionDetails.Fields(token, fingerprint, port))
        {
            body.Children.Add(field);
        }

        var close = new Button { Content = "Schließen", IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        Content = MatDialogChrome.Compose(
            MatDialogChrome.Header(AgentMark.Picture(96), AgentInstall.DisplayName, "Verbindungsdaten"),
            new ScrollViewer { Content = body },
            MatDialogChrome.Footer(MatDialogChrome.VersionText(AgentVersion.Number, AgentVersion.Channel), close));
    }

    // The window with the values of this machine; null when the agent is not set up, or (denied) when the settings cannot be read
    // with the rights of this process.
    public static ConnectionWindow? TryCreate(out bool denied)
    {
        denied = false;
        try
        {
            var path = File.Exists(AgentInstall.ConfigPath) ? AgentInstall.ConfigPath : Path.Combine(AppContext.BaseDirectory, "matgate-agent.json");
            if (!File.Exists(path))
            {
                // Not there - or in a folder this user may not even look into.
                denied = !AgentInstall.IsElevated && File.Exists(AgentInstall.InstalledProgram);
                return null;
            }

            var config = AgentConfig.LoadOrCreate(path, out _);
            var certificate = AgentCertificate.LoadOrCreate(config, Path.GetDirectoryName(path)!);
            return new ConnectionWindow(config.Token, certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256), config.Port);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.Cryptography.CryptographicException)
        {
            denied = true;
            return null;
        }
    }
}
