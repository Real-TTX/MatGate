using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Matgate.Agent.Unix.Screen;

namespace Matgate.Agent;

// The installed agent as an app on a Mac: a copy of the program in "MatGateAgent.app" beside it, which the screen's helper runs as (Mat.Agent's MacScreenApp says why). In the
// lists of System Settings it stands as "MatGate Agent", with its icon.
//
// The service and the icon in the menu bar stay the program itself: nothing about installing and updating them changes. The app is made by the setup and by the service when it
// starts - so also after an update, which an older version brings without knowing of the app. No space in the folder's name: macOS reads the path as a URL.
internal static class MacApp
{
    public const string Identifier = "com.matgate.agent.screen";
    public const string Name = "MatGate Agent";

    public static string Folder => Path.Combine(UnixInstaller.ProgramFolder, "MatGateAgent.app");

    public static string Program => ProgramIn(Folder);

    private static string ProgramIn(string app) => Path.Combine(app, "Contents", "MacOS", "matgate-agent");

    // First thing in the program: the installed one and the one in the app know each other, anything else (a download, a build) stays by itself.
    public static void Begin(string[] args)
    {
        if (OperatingSystem.IsMacOS() && Environment.ProcessPath is { } program && (program == UnixInstaller.InstalledProgram || program == Program))
        {
            MacScreenApp.Program = Program;
            if (args.FirstOrDefault() is "session-host" or "mac-permissions" or "screen-probe")
            {
                MacScreenApp.OwnItself(args);
            }
        }
    }

    // Opened by hand in Finder: that is the agent's window, not a second program.
    public static bool OpenInstalled()
    {
        if (!OperatingSystem.IsMacOS() || Environment.ProcessPath != Program || !File.Exists(UnixInstaller.InstalledProgram))
        {
            return false;
        }

        Process.Start(new ProcessStartInfo(UnixInstaller.InstalledProgram) { UseShellExecute = false })?.Dispose();
        return true;
    }

    // Makes the app from the installed program unless the one that is there came from it. Without an app the screen works as it did before.
    public static void Ensure(Action<string> log)
    {
        if (!OperatingSystem.IsMacOS() || !UnixInstaller.IsRoot || !File.Exists(UnixInstaller.InstalledProgram))
        {
            return;
        }

        var making = Path.Combine(UnixInstaller.ProgramFolder, "making");
        var old = Path.Combine(UnixInstaller.ProgramFolder, "old");
        try
        {
            var source = new FileInfo(UnixInstaller.InstalledProgram);
            var stamp = $"{source.Length}-{source.LastWriteTimeUtc.Ticks}";
            var information = Path.Combine(Folder, "Contents", "Info.plist");
            if (File.Exists(Program) && File.Exists(information) && File.ReadAllText(information).Contains(">" + stamp + "<", StringComparison.Ordinal))
            {
                return;
            }

            Delete(making);
            Delete(old);
            var app = Path.Combine(making, Path.GetFileName(Folder));
            foreach (var folder in new[] { making, app, Path.Combine(app, "Contents"), Path.Combine(app, "Contents", "MacOS"), Path.Combine(app, "Contents", "Resources") })
            {
                Directory.CreateDirectory(folder);
                File.SetUnixFileMode(folder, Everybody);
            }

            File.Copy(source.FullName, ProgramIn(app));
            File.SetUnixFileMode(ProgramIn(app), Everybody);
            Write(Path.Combine(app, "Contents", "Info.plist"), System.Text.Encoding.UTF8.GetBytes(Information(typeof(MacApp).Assembly.GetName().Version?.ToString() ?? "0", stamp)));
            if (Icon() is { } icon)
            {
                Write(Path.Combine(app, "Contents", "Resources", "matgate-agent.icns"), icon);
            }

            if (!MacSigning.SignApp(app, ProgramIn(app), Identifier, log))
            {
                return;
            }

            // A helper that runs keeps its file.
            if (Directory.Exists(Folder))
            {
                Directory.Move(Folder, old);
            }

            Directory.Move(app, Folder);
            log("The app \"" + Name + "\" is in place: macOS remembers for it that the screen may be recorded.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log("The app \"" + Name + "\" was not made, macOS asks about the screen each time: " + exception.Message);
        }
        finally
        {
            Delete(making);
            Delete(old);
        }
    }

    private const UnixFileMode Readable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode Everybody = Readable | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    private static void Write(string file, byte[] content)
    {
        File.WriteAllBytes(file, content);
        File.SetUnixFileMode(file, Readable);
    }

    private static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static string Information(string version, string stamp) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>CFBundleName</key><string>{Name}</string>
            <key>CFBundleDisplayName</key><string>{Name}</string>
            <key>CFBundleIdentifier</key><string>{Identifier}</string>
            <key>CFBundleExecutable</key><string>matgate-agent</string>
            <key>CFBundleIconFile</key><string>matgate-agent</string>
            <key>CFBundlePackageType</key><string>APPL</string>
            <key>CFBundleShortVersionString</key><string>{SecurityElement.Escape(version)}</string>
            <key>CFBundleVersion</key><string>{SecurityElement.Escape(version)}</string>
            <key>LSMinimumSystemVersion</key><string>12.0</string>
            <key>LSUIElement</key><true/>
            <key>NSHighResolutionCapable</key><true/>
            <key>MatgateAgentSource</key><string>{SecurityElement.Escape(stamp)}</string>
        </dict>
        </plist>

        """;

    private static byte[]? Icon()
    {
        using var stream = typeof(MacApp).Assembly.GetManifestResourceStream("matgate-agent-mac.png");
        if (stream is null)
        {
            return null;
        }

        using var picture = new MemoryStream();
        stream.CopyTo(picture);
        return IconFile(picture.ToArray());
    }

    // An .icns with one picture of 1024x1024 ("ic10"), which macOS makes smaller itself: a name and a length (big-endian, both included) around the file, the same around the picture.
    internal static byte[] IconFile(byte[] png)
    {
        var file = new byte[16 + png.Length];
        "icns"u8.CopyTo(file);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(4), file.Length);
        "ic10"u8.CopyTo(file.AsSpan(8));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(12), 8 + png.Length);
        png.CopyTo(file, 16);
        return file;
    }
}
