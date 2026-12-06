using System.Globalization;
using System.Windows;
using System.Windows.Controls;
namespace Ekrano_valdymas;

// Title, value and right-aligned interval share one cap-to-baseline bottom,
// through the same layout as dual Network. Interval growth stays above it.
internal sealed class SensorHeaderGrid:Grid
{
    internal OpticallyCenteredText? Title,Value,Duration,Hardware;
    internal bool Graph,AutoFit=true;
    private OpticallyCenteredText? temperature;
    internal bool CpuGraph {get;private set;}
    internal void SetProcessorReadings(bool enabled,double? degrees)
    {
        if(!enabled&&!CpuGraph)return;
        if(temperature==null)
        {
            OpticallyCenteredText Add(string text)
            {
                var item=new OpticallyCenteredText{Text=text,ClipToBounds=true,CenterCapToBaseline=true};
                item.SetResourceReference(OpticallyCenteredText.TextBrushProperty,"ModuleTitleBrush");
                Children.Add(item);return item;
            }
            temperature=Add("");temperature.TextFontFamily=Value!.TextFontFamily;temperature.TextFontWeight=Value.TextFontWeight;temperature.Tag="CpuGraphTemperature";
        }
        CpuGraph=enabled;
        temperature.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
        if(enabled)temperature.Text=degrees is {} t && double.IsFinite(t)?$"{t:0}°C":"—";
    }
    internal double TitleSize=14,ValueSize=16,DurationSize=10;
    internal double HardwareInset;
    private readonly GraphHeaderLayout layout=new();
    protected override Size MeasureOverride(Size available)
    {
        if(!Graph&&Value?.Parent==this&&ColumnDefinitions.Count>2)ColumnDefinitions[2].Width=new GridLength(Value.Visibility!=Visibility.Collapsed?Value.GetNaturalMetrics(Value.TextFontSize).Width+8:0);
        if(!Graph||Title==null||Value?.Parent!=this||Duration==null)return base.MeasureOverride(available);
        if(CpuGraph && Hardware!=null)
            return layout.Measure(available,[Title,Hardware,Value,temperature!],
                [TitleSize,TitleSize*.73,ValueSize,ValueSize],Duration,DurationSize,AutoFit,cpuPlotInset:HardwareInset);
        return layout.Measure(available,[Title,Value],[TitleSize,ValueSize],Duration,DurationSize,AutoFit,Hardware,HardwareInset);
    }
    protected override Size ArrangeOverride(Size size)
    {
        if(!Graph||Value?.Parent!=this)return base.ArrangeOverride(size);
        return layout.Arrange(size);
    }
}
