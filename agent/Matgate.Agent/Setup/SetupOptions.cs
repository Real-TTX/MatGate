namespace Matgate.Agent.Setup;

// What the setup decides - in its window or on the command line, on every system. A system reads what
// applies to it: the firewall, the user/service choice and the account are Windows', the user that
// programs run as is Linux' and macOS'.
public sealed class SetupOptions
{
    public int Port { get; set; } = 7488;

    // Windows: a rule in the firewall for the port.
    public bool OpenFirewall { get; set; } = true;

    // Windows: "user" starts at logon as the signed-in user, "service" is a Windows service under Account.
    // Linux and macOS: always the system's service.
    public string Mode { get; set; } = OperatingSystem.IsWindows() ? "user" : "service";

    // Windows, for "service": DOMAIN\name, .\name or LocalSystem. The password goes to Windows, nowhere else.
    public string Account { get; set; } = "";

    public string Password { get; set; } = "";

    // Linux and macOS: the user programs in a terminal run as (the service itself is root). Null: whoever
    // called sudo, else whatever the settings already say.
    public string? RunAs { get; set; }

    public List<AgentRoot> Roots { get; set; } = [];

    public bool Claude { get; set; } = true;

    // Windows: PowerShell as a second program.
    public bool PowerShell { get; set; }

    // Linux and macOS: a login shell as a second program.
    public bool Shell { get; set; }

    // Says what would be done, and does none of it.
    public bool DryRun { get; set; }

    // The icon in the notification area, started when someone signs in.
    public bool Tray { get; set; } = true;

    // MatGate may bring new versions on its own.
    public bool AutoUpdate { get; set; } = true;

    // The screen in MatGate (desktop, sound, clipboard).
    public bool Screen { get; set; } = true;

    // macOS: the setup's window asks for the screen's permissions itself, the service it starts does not (once).
    public bool WindowAsks { get; set; }

    // The tunnel into this machine's network (see AgentConfig.Tunnel).
    public bool Tunnel { get; set; }

    // Matgate's address, for the agent to connect to MatGate itself. Null: whatever is there stays.
    public string? MatgateUrl { get; set; }

    // ---- A device that an app sets up for a desk server (ThixDesk "Unbeaufsichtigter Zugriff", docs/thixdesk-plan.md step 9.3) ----

    // The agent as such a device: the screen of this machine for the desk server and nothing else - no folders, no terminals, no tunnel, no port that anybody
    // but this machine can reach (ListenAddress 127.0.0.1, no firewall rule) - connected to MatgateUrl with the token the server gave (Token). It is marked in the
    // settings (AgentConfig.DeskManaged): an app may uninstall it again (uninstall --desk), and a setup by hand does not silently change it.
    public bool Desk { get; set; }

    // The connection password of the agent, when the server (and not the agent) made it. The command line takes it from a file (--token-file) - a command line can
    // be read by every process on a machine. Null: whatever is there stays (a fresh one on the first installation).
    public string? Token { get; set; }

    // Step 11 B, "Dauerhafter Zugriff aus QuickDesk": the one-time permit (read from --permit-file, the file is deleted) that the elevated setup trades for the device and its token at MatgateUrl
    // (POST /api/desk/permit) - in the elevated process, so that nothing exists on the server unless the installation runs. With a Token (ThixDesk) it is not used.
    public string? Permit { get; set; }

    // Who set the device up and for which server (what the Programs list says: "MatGate Agent – Fernwartung durch <Supporter> (<ServerName>)"), and where it came from (DeviceOrigins).
    // The permit's answer fills them when the server knows better. Null: whatever is there stays.
    public string? Supporter { get; set; }

    public string? ServerName { get; set; }

    public string? Origin { get; set; }

    // --replace: the person at the PC knows that a device of somebody else that is set up here is replaced by this one (QuickDesk's dialog said so, ThixDesk asked). Without it the setup refuses (exit 9).
    public bool ReplaceDesk { get; set; }

    // Step 14 B, --usb with --desk: the device takes the USB devices of a viewer in control (AgentConfig.UsbAllowed), and the setup installs the USB/IP driver (usbip-win2) now. Off: no USB.
    public bool Usb { get; set; }

    // The name MatGate shows. Null: whatever is there stays.
    public string? Name { get; set; }

    // The address the agent listens on. Null: 0.0.0.0 (every network interface), as it always was.
    public string? ListenAddress { get; set; }

    // The picture for this machine's start page in MatGate. A path: that picture is taken (a copy of it).
    // Empty: no logo any more. Null: whatever is there stays.
    public string? Logo { get; set; }

    // What is installed: the logo's file, for the setup to show. Not an instruction.
    public string CurrentLogo { get; set; } = "";

    // Filled from an existing installation only.
    public string Version { get; set; } = "";

    // An update: whatever is set stays as it is (--keep-settings on the command line of the elevated setup).
    public bool KeepSettings { get; set; }

    // What an update of this installation is told: everything as it is. Who asks for the permissions of a Mac is no setting, the
    // window that updates says it.
    public SetupOptions Unchanged(bool windowAsks = false) => new()
    {
        Port = Port, OpenFirewall = OpenFirewall, Mode = Mode, Account = Account, Password = "", RunAs = RunAs,
        Roots = Roots, Claude = Claude, PowerShell = PowerShell, Shell = Shell, Screen = Screen,
        Tunnel = Tunnel, MatgateUrl = null, AutoUpdate = AutoUpdate, Tray = Tray, Logo = null, KeepSettings = true, WindowAsks = windowAsks,
    };
}

// What a finished setup hands back: what MatGate needs to connect, and whether the agent answers.
public sealed record SetupResult(string Token, string Fingerprint, int Port, bool Listening);
