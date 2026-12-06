using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static Ekrano_valdymas.SystemMonitorWidget;
namespace Ekrano_valdymas;

internal sealed class FrameGenerationView : Grid
{
    private readonly OpticallyCenteredText title=new(){Text="FRAME GENERATION"};
    private readonly OpticallyCenteredText[] numbers=new OpticallyCenteredText[3];
    private readonly Grid bar=new(){Height=5,Margin=new Thickness(3,1,3,1)};
    private readonly Brush[] colors=[Brushes.DeepSkyBlue,Brushes.MediumPurple,Brushes.LimeGreen];
    internal FrameGenerationView()
    {
        for(int i=0;i<3;i++)ColumnDefinitions.Add(new());
        for(int i=0;i<4;i++)RowDefinitions.Add(new(){Height=i==3?GridLength.Auto:new GridLength(1,GridUnitType.Star)});
        Children.Add(title);SetColumnSpan(title,3);title.SetResourceReference(OpticallyCenteredText.TextBrushProperty,"ModuleTitleBrush");
        string[] labels=["Game","Generated","Displayed"];
        for(int i=0;i<3;i++)
        {
            var label=new OpticallyCenteredText{Text=UiLanguage.Caption("Frame source: "+labels[i]),TextFontSize=12,FitToBox=true};
            label.SetResourceReference(OpticallyCenteredText.TextBrushProperty,"ModuleTitleBrush");
            Children.Add(label);SetColumn(label,i);SetRow(label,1);
            numbers[i]=new(){TextBrush=colors[i],FitToBox=true};
            Children.Add(numbers[i]);SetColumn(numbers[i],i);SetRow(numbers[i],2);
        }
        for(int i=0;i<2;i++){
            bar.ColumnDefinitions.Add(new());var part=new Border{Background=colors[i]};bar.Children.Add(part);SetColumn(part,i);
        }
        Children.Add(bar);SetColumnSpan(bar,3);SetRow(bar,3);
    }
    internal void Update(IReadOnlyDictionary<MetricKind,double?> values,MetricPresentation appearance)
    {
        var app=values.GetValueOrDefault(MetricKind.FrameApp);
        var output=values.GetValueOrDefault(MetricKind.FrameDisplayed);
        var ratio=values.GetValueOrDefault(MetricKind.FrameGeneration);
        title.Text=ratio.HasValue?$"FRAME GENERATION · {ratio:0.##}×":"FRAME GENERATION";
        title.Visibility=appearance.HideTitle?Visibility.Collapsed:Visibility.Visible;
        title.TextFontSize=appearance.TitleSize;title.FitToBox=true;
        var generated=ratio>=1?output-output/ratio:null;
        double?[] rates=[app,generated,output];
        for(int i=0;i<3;i++){
            numbers[i].Text=rates[i] is {} rate?$"{rate:0} FPS":"—";
            numbers[i].TextFontSize=appearance.ValueSize;
        }
        bar.Visibility=ratio>=1?Visibility.Visible:Visibility.Hidden;
        if(ratio is >=1){
            bar.ColumnDefinitions[0].Width=new GridLength(1/ratio.Value,GridUnitType.Star);
            bar.ColumnDefinitions[1].Width=new GridLength(1-1/ratio.Value,GridUnitType.Star);
        }
    }
}
