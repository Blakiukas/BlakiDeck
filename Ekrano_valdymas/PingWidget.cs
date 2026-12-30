using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ekrano_valdymas;

public sealed class PingWidget : UserControl, IDisposable
{
    private readonly Canvas surface = new() { Width = 626, Height = 426 };
    private readonly TextBox server = new() { FontSize = 20, Padding = new Thickness(10, 6, 10, 6), VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 253, Tag = "NoWindowDrag" };
    private readonly Button toggle = new() { Tag = "NoWindowDrag", FontSize = 22, FontWeight = FontWeights.SemiBold };
    private readonly OpticallyCenteredText reading, status;
    private readonly PingMonitor monitor = new();
    private readonly string settingsPath = Path.Combine(DiagnosticState.LocalApplicationData, "Ekrano_valdymas", "ping.json");
    private int generation;
    private bool disposed;
    private Window? owner;
    public PingWidget()
    {
        Background = Brushes.Transparent;
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = surface };
        var backing = new Border { CornerRadius = new(18), BorderThickness = new(1.5), BorderBrush = new SolidColorBrush(Color.FromArgb(53,255,255,255)) };
        backing.SetResourceReference(Border.BackgroundProperty, "PanelMetalBrush");
        CommonMetal.SetSurface(backing, true); Put(backing, 0, 0, 626, 426);
        var heading = Text("PING", 28, 25, 400, 32, 27);
        heading.Tag = "ModuleTitle"; heading.TextFontFamily = (FontFamily)FindResource("TekoFont"); heading.TextFontWeight = FontWeights.Bold;
        heading.SetResourceReference(OpticallyCenteredText.TextBrushProperty, "ModuleTitleBrush");
        var divider = new Border(); divider.SetResourceReference(Border.BackgroundProperty, "PanelDividerBrush"); Put(divider, 28, 68, 570, 1);
        Text("SERVER · IP / HOSTNAME", 28, 86, 570, 26, 16);
        server.SetResourceReference(TextBox.ForegroundProperty, "PanelTextBrush");
        server.Background = new SolidColorBrush(Color.FromArgb(35,128,128,128));
        server.BorderBrush = Brushes.Gray; Put(server, 28, 125, 430, 48);
        System.Windows.Automation.AutomationProperties.SetName(server, "Ping server IP or hostname");
        toggle.SetResourceReference(StyleProperty, "ModuleOptionsButtonStyle");
        toggle.SetResourceReference(ForegroundProperty, "PanelTextBrush");
        toggle.Content = "OFF"; Put(toggle, 478, 125, 120, 48);
        System.Windows.Automation.AutomationProperties.SetName(toggle, "Enable or disable ping");
        toggle.Click += (_, _) => { if (monitor.IsRunning) Stop(); else Start(); };
        reading = Text("—", 28, 194, 570, 100, 68); reading.InkAlignment = HorizontalAlignment.Center;
        status = Text("OFF", 28, 300, 570, 36, 21); status.InkAlignment = HorizontalAlignment.Center;
        Text("ICMP · 1 s between checks · 2 s timeout", 28, 360, 570, 28, 16).InkAlignment = HorizontalAlignment.Center;
        ToolTip = "No reply can mean that the server blocks ICMP ping.";
        try { if (File.Exists(settingsPath)) server.Text = JsonSerializer.Deserialize<string>(File.ReadAllText(settingsPath)) ?? ""; }
        catch (Exception ex) { InteractionDiagnostics.RecordFailure("Ping settings load", ex); }
        server.LostKeyboardFocus += (_, _) => SaveServer();
        Loaded += (_, _) =>
        {
            if (owner != null) return;
            owner = Window.GetWindow(this);
            if (owner != null) owner.Closed += OwnerClosed;
        };
    }
    private void Start()
    {
        if (disposed) return;
        if (!PingMonitor.TryNormalizeHost(server.Text, out string host))
        {
            status.Text = "Enter a server IP or hostname";
            server.Focus(); return;
        }
        server.Text = host; SaveServer();
        int version = ++generation;
        server.IsReadOnly = true; toggle.Content = "ON"; toggle.Foreground = Brushes.LightGreen;
        reading.Text = "—"; status.Text = "Checking…";
        monitor.Start(host, result =>
        {
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (disposed || version != generation || !monitor.IsRunning) return;
                reading.Text = result.Milliseconds is long ms ? (ms == 0 ? "<1 ms" : $"{ms} ms") : "—";
                status.Text = result.Status;
                reading.TextBrush = result.Milliseconds.HasValue ? Brushes.LightGreen : Brushes.Orange;
            }));
        });
    }
    private void Stop()
    {
        ++generation; monitor.Stop(); server.IsReadOnly = false;
        toggle.Content = "OFF"; reading.Text = "—"; status.Text = "OFF";
        toggle.SetResourceReference(ForegroundProperty, "PanelTextBrush");
        reading.SetResourceReference(OpticallyCenteredText.TextBrushProperty, "PanelTextBrush");
    }
    private void SaveServer()
    {
        if (!PingMonitor.TryNormalizeHost(server.Text, out string host)) return;
        try { AtomicJson.Write(settingsPath, host); }
        catch (Exception ex) { InteractionDiagnostics.RecordFailure("Ping settings save", ex); }
    }
    private void OwnerClosed(object? sender, EventArgs args) => Dispose();
    public void Dispose()
    {
        if (disposed) return;
        Stop(); disposed = true;
        if (owner != null) owner.Closed -= OwnerClosed;
    }
    private void Put(FrameworkElement item, double x, double y, double width, double height)
    {
        item.Width = width; item.Height = height; Canvas.SetLeft(item, x); Canvas.SetTop(item, y); surface.Children.Add(item);
    }
    private OpticallyCenteredText Text(string value, double x, double y, double width, double height, double size)
    {
        var text = new OpticallyCenteredText { Text = value, TextFontFamily = new FontFamily("Segoe UI"), TextFontSize = size, InkAlignment = HorizontalAlignment.Left, Ellipsis = true };
        text.SetResourceReference(OpticallyCenteredText.TextBrushProperty, "PanelTextBrush"); Put(text, x, y, width, height); return text;
    }
}
