using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Matgate.Agent.Desk;

// What hangs a USB/IP device into this PC (step 14 B): the virtual host controller connects by itself to a TCP port on 127.0.0.1 - the host's loopback bridge (DeskUsb) - and imports the
// device of that bus id from there. Tests give a fake that plays the controller.
public interface IUsbAttacher
{
    // This system can attach USB/IP devices at all (Windows x64/ARM64 for now).
    bool Platform { get; }

    // The controller (its driver) is installed and can be used now. Asked every time - an installation in between counts.
    bool Available { get; }

    // The controller can be installed by this program (with the person's yes and administrator rights).
    bool CanInstall { get; }

    // Installs the controller; true when it is there afterwards. Only after the person said yes.
    Task<bool> InstallAsync(CancellationToken cancellationToken);

    // Makes the controller import `busId` from 127.0.0.1:`tcpPort`; returns when the device is plugged in, with the handle DetachAsync needs (the controller's port). UsbAttachException when not.
    Task<int> AttachAsync(int tcpPort, string busId, CancellationToken cancellationToken);

    // Unplugs the device (`port` from AttachAsync; null when the attach never finished) and stops every further attempt of the controller to reach 127.0.0.1:`tcpPort` for `busId`. Never throws.
    Task DetachAsync(int? port, int tcpPort, string busId);
}

public sealed class UsbAttachException(string message) : Exception(message);

// One installer of usbip-win2 (https://github.com/vadimgrn/usbip-win2, BSD-2, drivers signed by Microsoft via OSSign): where it lies on GitHub, how large it is and its SHA-256.
public sealed record UsbipWin2Package(string Version, Architecture Architecture, string Url, long Bytes, string Sha256)
{
    public string FileName => Url[(Url.LastIndexOf('/') + 1)..];
}

// usbip-win2 0.9.8.1 - pinned: version, size and SHA-256 of the installers (checked 13.12.2026 against the release and the files themselves). Its Inno Setup installer (userspace/innosetup/setup.iss:
// DefaultDirName={autopf}\USBip, PrivilegesRequired=admin, AlwaysRestart=yes, components main/client fixed, gui/sdk/pdb optional, task vcredist) puts usbip.exe into "%ProgramFiles%\USBip".
// The project calls itself not ready for production (a blue screen is possible): it is installed only when the person asks for it.
public static class UsbipWin2
{
    public const string Version = "0.9.8.1";

    private const string Release = "https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/";

    public static readonly UsbipWin2Package[] Packages =
    [
        new(Version, Architecture.X64, Release + "USBip-0.9.8.1-x64.exe", 26083632, "38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a"),
        new(Version, Architecture.Arm64, Release + "USBip-0.9.8.1-arm64.exe", 19060408, "cab7ff97f79275eeb5c5b8bb2eb3111ff6b6c4eead07d9bec9be5bd1e3a35800"),
    ];

    // Inno Setup without any window and without the restart the installer asks for (AlwaysRestart): only the client (main, client), the Visual C++ runtime usbip.exe needs, no GUI, SDK or symbols.
    public static readonly string[] SilentArguments = ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/COMPONENTS=main,client", "/TASKS=vcredist"];

    // Where the installer puts usbip.exe (the 64-bit Program Files; a 32-bit process would see the x86 one).
    public static string ExePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "USBip", "usbip.exe");

    public static UsbipWin2Package? ForThisSystem => OperatingSystem.IsWindows() ? For(RuntimeInformation.OSArchitecture) : null;

    public static UsbipWin2Package? For(Architecture architecture) => Packages.FirstOrDefault(package => package.Architecture == architecture);

    // The command lines (userspace/usbip/usbip.cpp: --tcp-port is an option of the program, before the command; attach -r/-b with --once = no attempts of its own when it cannot connect,
    // --terse = only the port number; detach -p <port>; attach -r/-b --stop = end the attempts to reach this device).
    public static IReadOnlyList<string> AttachArguments(int tcpPort, string busId) =>
        ["--tcp-port", tcpPort.ToString(CultureInfo.InvariantCulture), "attach", "--remote", "127.0.0.1", "--bus-id", busId, "--once", "--terse"];

    public static IReadOnlyList<string> DetachArguments(int port) => ["detach", "--port", port.ToString(CultureInfo.InvariantCulture)];

    public static IReadOnlyList<string> StopArguments(int tcpPort, string busId) =>
        ["--tcp-port", tcpPort.ToString(CultureInfo.InvariantCulture), "attach", "--remote", "127.0.0.1", "--bus-id", busId, "--stop"];

    // The installer for this machine in `folder`, fetched first when it is not there as pinned. The file stays open (others may read it, nobody may change, rename or delete it) until the
    // returned handle is disposed - so what is run is what was checked, also from a folder somebody else can write to. HttpRequestException, IOException or InvalidDataException when it
    // cannot be had.
    public static async Task<VerifiedFile> FetchAsync(string folder, HttpClient? client = null, CancellationToken cancellationToken = default)
    {
        var package = ForThisSystem ?? throw new PlatformNotSupportedException("usbip-win2 has no installer for this system.");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, package.FileName);
        if (VerifiedFile.Open(path, package.Bytes, package.Sha256) is { } there)
        {
            return there;
        }

        var own = client is null;
        client ??= new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var part = path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            using (var response = await client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is { } announced && announced != package.Bytes)
                {
                    throw new InvalidDataException("The usbip-win2 download is not the size it must be.");
                }

                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var target = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > package.Bytes)
                    {
                        throw new InvalidDataException("The usbip-win2 download is larger than it must be.");
                    }

                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            if (VerifiedFile.Hash(part, package.Bytes) != package.Sha256)
            {
                throw new InvalidDataException("The usbip-win2 download is not the pinned file (SHA-256).");
            }

            File.Move(part, path, overwrite: true);
            return VerifiedFile.Open(path, package.Bytes, package.Sha256) ?? throw new InvalidDataException("The usbip-win2 installer changed after it was checked.");
        }
        finally
        {
            try
            {
                File.Delete(part);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            if (own)
            {
                client.Dispose();
            }
        }
    }

    // Runs the checked installer silently and waits (a process with administrator rights: the agent's service, the setup). For a program without them, `elevate` asks Windows for them (UAC);
    // a declined question is false. True when the installer ended well and usbip.exe is there.
    public static async Task<bool> RunInstallerAsync(VerifiedFile installer, bool elevate, CancellationToken cancellationToken, Action<string>? log = null)
    {
        var start = new ProcessStartInfo(installer.Path) { UseShellExecute = elevate, Verb = elevate ? "runas" : "" };
        if (elevate)
        {
            start.Arguments = string.Join(' ', SilentArguments);
        }
        else
        {
            foreach (var argument in SilentArguments)
            {
                start.ArgumentList.Add(argument);
            }
        }

        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("The installer did not start.");
            await process.WaitForExitAsync(cancellationToken);
            log?.Invoke($"usbip-win2 {Version}: the installer ended with {process.ExitCode}.");
            return process.ExitCode == 0 && File.Exists(ExePath);
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            // 1223: the question for administrator rights was declined.
            log?.Invoke("usbip-win2: the installer could not run: " + exception.Message);
            return false;
        }
    }
}

// A file that was checked (size and SHA-256) and is held open so that it cannot be changed, renamed or deleted while it is used.
public sealed class VerifiedFile : IDisposable
{
    private readonly FileStream _lock;

    private VerifiedFile(string path, FileStream locked)
    {
        Path = path;
        _lock = locked;
    }

    public string Path { get; }

    public static VerifiedFile? Open(string path, long bytes, string sha256)
    {
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length != bytes || Convert.ToHexStringLower(SHA256.HashData(stream)) != sha256)
            {
                stream.Dispose();
                return null;
            }

            return new VerifiedFile(path, stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            stream?.Dispose();
            return null;
        }
    }

    public static string? Hash(string path, long bytes)
    {
        using var stream = File.OpenRead(path);
        return stream.Length == bytes ? Convert.ToHexStringLower(SHA256.HashData(stream)) : null;
    }

    public void Dispose() => _lock.Dispose();
}

// usbip-win2 on Windows: usbip.exe attaches and detaches (no administrator rights needed once the driver is installed - also from the agent's service). Installing the driver is the program's
// (installDriver gets the checked installer; the service runs it itself, QuickDesk and the desktop app with UAC: UsbipWin2.RunInstallerAsync). Without installDriver the host cannot install.
public sealed class UsbipWin2Attacher(Func<VerifiedFile, CancellationToken, Task<bool>>? installDriver = null, string? downloadFolder = null, Action<string>? log = null) : IUsbAttacher
{
    private static readonly TimeSpan CommandTime = TimeSpan.FromSeconds(30);

    public bool Platform => UsbipWin2.ForThisSystem is not null;

    public bool Available => Platform && File.Exists(UsbipWin2.ExePath);

    public bool CanInstall => Platform && installDriver is not null;

    public async Task<bool> InstallAsync(CancellationToken cancellationToken)
    {
        if (!CanInstall)
        {
            return false;
        }

        try
        {
            using var installer = await UsbipWin2.FetchAsync(downloadFolder ?? Path.Combine(Path.GetTempPath(), "matgate-usbip"), cancellationToken: cancellationToken);
            return await installDriver!(installer, cancellationToken) && Available;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException
            && !cancellationToken.IsCancellationRequested)
        {
            log?.Invoke("usbip-win2 could not be installed: " + exception.Message);
            return false;
        }
    }

    public async Task<int> AttachAsync(int tcpPort, string busId, CancellationToken cancellationToken)
    {
        var (code, output) = await RunAsync(UsbipWin2.AttachArguments(tcpPort, busId), cancellationToken);
        if (code == 0 && int.TryParse(output.Trim().Split('\n')[^1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port > 0)
        {
            return port;
        }

        throw new UsbAttachException($"usbip attach ended with {code}: {output.Trim()}");
    }

    public async Task DetachAsync(int? port, int tcpPort, string busId)
    {
        try
        {
            if (port is { } plugged)
            {
                await RunAsync(UsbipWin2.DetachArguments(plugged), CancellationToken.None);
            }

            await RunAsync(UsbipWin2.StopArguments(tcpPort, busId), CancellationToken.None);
        }
        catch (Exception exception) when (exception is UsbAttachException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            log?.Invoke("usbip detach: " + exception.Message);
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(UsbipWin2.ExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CommandTime);
        using var process = Process.Start(start) ?? throw new UsbAttachException("usbip.exe did not start.");
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output + await errors);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
            }

            throw new UsbAttachException("usbip.exe did not answer in time.");
        }
    }
}
