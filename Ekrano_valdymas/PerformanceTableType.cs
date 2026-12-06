using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ekrano_valdymas;

// A single fitted type size for all body cells. Numeric samples reserve space as readings change.
internal sealed class PerformanceTableType
{
    private readonly List<(OpticallyCenteredText Text, string[] Samples)> cells = [];
    private (string? Title, string? Data,string? Footer)? palette;
    private readonly HashSet<OpticallyCenteredText> readings = new();
    internal void MarkReading(OpticallyCenteredText text) => readings.Add(text);
    internal void ApplyColors(OpticallyCenteredText title, string? heading, string? data, string? footer = null)
    {
        if (palette == (heading, data, footer)) return;
        palette = (heading, data, footer);
        void Paint(OpticallyCenteredText text, string? color, string resource)
        {
            if (color != null && new BrushConverter().ConvertFromInvariantString(color) is Brush brush)
            {
                brush.Freeze();
                text.TextBrush = brush;
            }
            else text.SetResourceReference(OpticallyCenteredText.TextBrushProperty, resource);
        }
        Paint(title, heading, "ModuleTitleBrush");
        foreach (var (text, _) in cells) Paint(text, readings.Contains(text) ? data : heading, readings.Contains(text) ? "PanelTextBrush" : "ModuleTitleBrush");
        foreach(var label in SectionHeaders) Paint(label, heading, "ModuleTitleBrush");
        if (Footer != null) Paint(Footer, footer, "ModuleTitleBrush");
    }
    internal List<OpticallyCenteredText> SectionHeaders {get;} = [];
    internal OpticallyCenteredText? Footer {get;set;}
    internal double EffectiveSize {get;private set;} = 16;
    internal double WidthLimitedSize {get;private set;} = 16;
    private double requested = 16;
    private bool autoFit = true;
    internal void Register(OpticallyCenteredText text, params string[] samples)
    {
        text.FitToBox = false;
        text.ClipToBounds = true;
        cells.Add((text, samples.Length == 0 ? [text.Text] : samples));
        text.SizeChanged += (_, _) => Apply();
    }
    internal void Configure(double size, bool fit)
    {
        if (size == requested && fit == autoFit) return;
        requested = size;
        autoFit = fit;
        Apply();
    }
    private void Apply()
    {
        double widthScale = 1, heightScale = 1;
        if (autoFit)
        {
            foreach (var (text, samples) in cells)
            {
                if (text.ActualWidth <= 0 || text.ActualHeight <= 0) continue;
                foreach (string sample in samples)
                {
                    var metrics = text.GetValueRowMetrics(requested, sample);
                    widthScale = Math.Min(widthScale, Math.Max(1, text.ActualWidth - 4) / Math.Max(1,metrics.Width));
                    heightScale = Math.Min(heightScale, Math.Max(1, text.ActualHeight - 4) / Math.Max(1,metrics.Reference + 2*metrics.BottomOverflow + (metrics.LineCount - 1)*requested*1.2));
                }
            }
        }
        WidthLimitedSize = requested * widthScale;
        double effective = EffectiveSize = requested * Math.Min(widthScale,heightScale);
        foreach (var (text, _) in cells) { text.TextFontSize = effective; text.LineAdvance = effective * 1.2; }
        foreach(var label in SectionHeaders) label.TextFontSize = effective * .7;
        if (Footer != null) Footer.TextFontSize = effective * .8;
    }
}
