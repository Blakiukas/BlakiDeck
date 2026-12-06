using System.Windows;
using System.Windows.Controls;
using static Ekrano_valdymas.SystemMonitorWidget;
namespace Ekrano_valdymas;

internal sealed class FrameAnalysisView : Grid
{
    private static readonly MetricKind[] Metrics=[MetricKind.FrameApp,MetricKind.FrameLow1,MetricKind.FrameLow01,MetricKind.FrameAnalysis];
    private readonly PerformanceTableType headings=new(), values=new();
    private readonly OpticallyCenteredText[] labels=new OpticallyCenteredText[4], readings=new OpticallyCenteredText[4];

    internal FrameAnalysisView()
    {
        Margin=new Thickness(4);
        string[] captions=["FPS","1% Low","0.1% Low","Avg. frame time"];
        RowDefinitions.Add(new());
        RowDefinitions.Add(new());
        for(int i=0;i<Metrics.Length;i++)
        {
            double weight=i switch {0=>.75,1=>1,2=>1.15,_=>1.8};
            ColumnDefinitions.Add(new(){Width=new GridLength(weight,GridUnitType.Star)});
            if(i>0)
            {
                var divider=new Border{Width=1,Margin=new Thickness(0,2,0,2),HorizontalAlignment=HorizontalAlignment.Left,SnapsToDevicePixels=true,IsHitTestVisible=false};
                divider.SetResourceReference(Border.BackgroundProperty,"PanelDividerBrush");
                SetColumn(divider,i);SetRowSpan(divider,2);Children.Add(divider);
            }
            var label=labels[i]=Cell(0,i);
            label.Text=UiLanguage.Caption(captions[i]);
            headings.Register(label,label.Text);
            var value=readings[i]=Cell(1,i);
            value.ReserveMilliseconds=i==3;
            value.CenterSymbolsOnCapReference=true;
            values.Register(value,i==3?OpticallyCenteredText.MillisecondSample:"8888");
            values.MarkReading(value);
        }
    }
    private OpticallyCenteredText Cell(int row,int column)
    {
        var text=new OpticallyCenteredText{InkAlignment=HorizontalAlignment.Center,InkVerticalAlignment=VerticalAlignment.Center,
            TextFontWeight=FontWeights.SemiBold,Margin=new Thickness(2,0,2,0)};
        Children.Add(text);SetRow(text,row);SetColumn(text,column);
        return text;
    }
    internal void Update(IReadOnlyDictionary<MetricKind,double?> data,MetricPresentation appearance)
    {
        headings.Configure(appearance.TitleSize,true);
        values.Configure(appearance.ValueSize,true);
        headings.ApplyColors(labels[0],appearance.TitleColor,appearance.Color);
        values.ApplyColors(readings[0],appearance.TitleColor,appearance.Color);
        double gap=Math.Clamp(appearance.TableRowSpacing,0,32)/2;
        RowDefinitions[0].Height=appearance.HideTitle?new GridLength(0):new GridLength(1,GridUnitType.Star);
        for(int i=0;i<Metrics.Length;i++)
        {
            labels[i].Visibility=appearance.HideTitle?Visibility.Collapsed:Visibility.Visible;
            labels[i].InkVerticalAlignment=VerticalAlignment.Center;
            labels[i].Margin=new Thickness(2,0,2,gap);
            readings[i].InkVerticalAlignment=VerticalAlignment.Center;
            readings[i].Margin=new Thickness(2,appearance.HideTitle?0:gap,2,0);
            readings[i].Text=data.GetValueOrDefault(Metrics[i]) is double n ? (i==3?$"{n:0.00} ms":$"{n:0}") : "—";
        }
    }
}
