using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MatDesktop;

namespace Matgate.Agent.Ui;

// The two permissions a Mac's screen needs, on the setup's last page: which are there, and for each that is missing a button
// that opens its place in System Settings. It follows along - switched on there, it is ticked here.
internal sealed class MacPermissionCard : Border
{
    private const string Settings = "x-apple.systempreferences:com.apple.preference.security?";

    private readonly StackPanel _rows = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private (bool Screen, bool Input)? _shown;

    // ask: what the agent has now, null when it is not known yet.
    public MacPermissionCard(Func<(bool Screen, bool Input)?> ask)
    {
        this.Themed("MatCard");
        Padding = new Thickness(16, 0);
        Margin = new Thickness(0, 0, 0, 8);
        Child = _rows;
        Show((false, false));
        void Look()
        {
            if (ask() is { } now)
            {
                Show(now);
                if (now is { Screen: true, Input: true })
                {
                    _timer.Stop();
                }
            }
        }

        Look();
        _timer.Tick += (_, _) => Look();
        AttachedToVisualTree += (_, _) => _timer.Start();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }

    private void Show((bool Screen, bool Input) now)
    {
        if (_shown == now)
        {
            return;
        }

        _shown = now;
        _rows.Children.Clear();
        _rows.Children.Add(Row("Bildschirm zeigen", "„matgate-agent“ unter Bildschirm- & Systemaudioaufnahme einschalten", now.Screen, "Privacy_ScreenCapture", last: false));
        _rows.Children.Add(Row("Maus und Tastatur", "„matgate-agent“ unter Bedienungshilfen einschalten", now.Input, "Privacy_Accessibility", last: true));
    }

    private static MatSettingRow Row(string title, string how, bool allowed, string pane, bool last)
    {
        Control right;
        if (allowed)
        {
            right = new MatIcon { Icon = "check-circle", Size = 20 }.Use(MatIcon.ForegroundProperty, "Mat.SuccessText");
            AutomationProperties.SetName(right, title + ": erlaubt");
        }
        else
        {
            var open = new Button { Content = "Erlauben …" };
            AutomationProperties.SetName(open, title + " erlauben");
            open.Click += (_, _) => Open(pane);
            right = open;
        }

        return new MatSettingRow
        {
            Title = title,
            Description = allowed ? "Erlaubt" : how,
            Content = right,
            BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1),
        };
    }

    private static void Open(string pane)
    {
        try
        {
            Process.Start(new ProcessStartInfo("/usr/bin/open", [Settings + pane]) { UseShellExecute = false })?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No System Settings to open: the row says where it is.
        }
    }
}
