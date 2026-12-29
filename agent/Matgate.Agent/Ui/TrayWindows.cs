using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using Matgate.Agent.Setup;

namespace Matgate.Agent.Ui;

// The end of the agent's log. Linux and macOS: the folder is root's, no file manager of the person's could show it.
internal sealed class LogWindow : MatWindow
{
    public LogWindow(string text)
    {
        Width = 900;
        Height = 600;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = $"{AgentInstall.DisplayName} – Log";
        var lines = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm, Margin = new Thickness(28, 16) }
            .Use(TextBlock.FontFamilyProperty, "Mat.Mono");
        var close = new Button { Content = "Schließen", IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        var where = new TextBlock { Text = System.IO.Path.Combine(InstallFolders.Data, "agent.log"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm }
            .Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        var content = MatDialogChrome.Compose(MatDialogChrome.Header(AgentMark.Picture(96), AgentInstall.DisplayName, "Log"), lines, MatDialogChrome.Footer(where, close));
        Content = content;
        // The newest lines are at the end.
        Opened += (_, _) => content.Children.OfType<ScrollViewer>().First().ScrollToEnd();
    }
}

// A Mac: the two permissions the screen needs, opened from the icon's menu while one is missing. An agent that came as an update, or
// whose setup was closed too early, has no other place that asks.
internal sealed class MacPermissionWindow : MatWindow
{
    public MacPermissionWindow(Func<(bool Screen, bool Input)?> ask)
    {
        Width = 630;
        Height = 430;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = $"{AgentInstall.DisplayName} – Freigaben";
        var body = new StackPanel { Margin = new Thickness(28, 22, 28, 20) };
        body.Children.Add(new TextBlock { Text = "Damit MatGate diesen Mac zeigen und bedienen kann, beides in den Systemeinstellungen einschalten:", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        body.Children.Add(new MacPermissionCard(ask, finder: true));
        var close = new Button { Content = "Schließen", IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        Content = MatDialogChrome.Compose(
            MatDialogChrome.Header(AgentMark.Picture(96), AgentInstall.DisplayName, "Freigaben"),
            new ScrollViewer { Content = body },
            MatDialogChrome.Footer(MatDialogChrome.VersionText(AgentVersion.Number, AgentVersion.Channel), close));
    }
}

// Where the desktop has no way to ask for an administrator (no polkit, a rule that says no): how it goes in a terminal.
internal sealed class TerminalWindow : MatWindow
{
    public TerminalWindow(string command)
    {
        Width = 630;
        Height = 260;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = AgentInstall.DisplayName;
        var body = new StackPanel { Margin = new Thickness(28, 22, 28, 20) };
        body.Children.Add(new TextBlock { Text = "Das ging von hier aus nicht. Im Terminal geht es so:", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        body.Children.Add(new MatCopyField("Befehl", command));
        var close = new Button { Content = "Schließen", IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        Content = MatDialogChrome.Compose(
            MatDialogChrome.Header(AgentMark.Picture(96), AgentInstall.DisplayName, "Administratorrechte"),
            body,
            MatDialogChrome.Footer(MatDialogChrome.VersionText(AgentVersion.Number, AgentVersion.Channel), close));
    }
}
