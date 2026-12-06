using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static Ekrano_valdymas.SystemMonitorWidget;

namespace Ekrano_valdymas;

internal sealed class GameCoreView : Grid
{
    private readonly OpticallyCenteredText heading = Caption("CPU CORES GAME");
    private readonly OpticallyCenteredText total=Caption(""), busiest=Caption("");
    private readonly OpticallyCenteredText status = Caption("");
    private readonly UniformGrid lines = new() { Columns=1 };
    private readonly List<(OpticallyCenteredText Label, Border Fill, ScaleTransform Scale, Border Shadow, ScaleTransform SystemScale, OpticallyCenteredText Value)> rows=[];
    private static OpticallyCenteredText Caption(string text) => new()
    {
        Text=text, FitToBox=true, InkAlignment=HorizontalAlignment.Left
    };

    internal GameCoreView()
    {
        Margin=new Thickness(5,2,5,2);
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new());
        Children.Add(total);SetRow(total,1);
        Children.Add(busiest);SetRow(busiest,2);
        Children.Add(heading);
        Children.Add(status);SetRow(status,3);
        Children.Add(lines);SetRow(lines,3);
    }

    private void SetRows(int count)
    {
        if(rows.Count==count)return;
        rows.Clear();lines.Children.Clear();
        for(int i=0;i<count;i++)
        {
            var row=new Grid{Margin=new Thickness(0,0,0,1)};
            row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(3,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(1.4,GridUnitType.Star)});
            var label=Caption($"LP {i}");label.FitToBox=false;
            var track=new Border{BorderThickness=new Thickness(1)};
            track.SetResourceReference(Border.BorderBrushProperty,"PanelDividerBrush");
            var scale=new ScaleTransform(0,1);
            var fill=new Border{RenderTransform=scale};
            var shadowScale=new ScaleTransform(0,1);
            var shadow=new Border{RenderTransform=shadowScale,Opacity=.38};
            var layers=new Grid();layers.Children.Add(shadow);layers.Children.Add(fill);track.Child=layers;
            var value=Caption("");value.FitToBox=false;value.InkAlignment=HorizontalAlignment.Right;
            row.Children.Add(label);row.Children.Add(track);SetColumn(track,1);
            row.Children.Add(value);SetColumn(value,2);
            lines.Children.Add(row);rows.Add((label,fill,scale,shadow,shadowScale,value));
        }
    }

    internal void Update(GameCoreReading? reading, MetricPresentation appearance, Brush accent, Brush foreground)
    {
        heading.TextBrush=status.TextBrush=foreground;
        heading.TextFontSize=appearance.TitleSize;
        heading.Height=Math.Min(appearance.TitleSize*1.4,Math.Max(18,ActualHeight*.25));
        heading.Visibility=appearance.HideTitle?Visibility.Collapsed:Visibility.Visible;
        var percentages=reading?.Percent;
        if(reading!=null && Environment.TickCount64-reading.At>5000)percentages=null;
        total.TextBrush=busiest.TextBrush=foreground;
        string gameLabel=UiLanguage.Caption("Game CPU"),systemLabel=UiLanguage.Caption("System CPU"),threadLabel=UiLanguage.Caption("Busiest thread");
        double reference=appearance.ValueSize;
        double widest=Math.Max(total.GetValueRowMetrics(reference,gameLabel+"   100%   ·   "+systemLabel+" 100%").Width,
            busiest.GetValueRowMetrics(reference,threadLabel+"   100%").Width);
        total.TextFontSize=busiest.TextFontSize=Math.Min(reference,reference*Math.Max(1,ActualWidth-2)/Math.Max(1,widest));
        total.Height=busiest.Height=Math.Min(appearance.ValueSize*1.4,Math.Max(8,ActualHeight*.12));
        string system=reading?.SystemPercent is {Length:>0} systemLoads && percentages!=null?$"{systemLoads.Average():0}%":"—";
        total.Text=gameLabel+"   "+(percentages!=null?$"{reading!.Total:0}%":"—")+"   ·   "+systemLabel+" "+system;
        busiest.Text=threadLabel+"   "+(percentages!=null && reading!.BusiestThread is {} top?$"{top:0}%":"—");
        lines.Visibility=percentages==null?Visibility.Collapsed:Visibility.Visible;
        status.Visibility=percentages==null?Visibility.Visible:Visibility.Collapsed;
        status.Text=reading?.Pid==0?UiLanguage.Caption("Waiting for game frames"):"—";
        status.TextFontSize=appearance.ValueSize;
        if(percentages==null)return;
        SetRows(percentages.Length);
        double rowHeight=(ActualHeight-total.Height-busiest.Height-(appearance.HideTitle?0:heading.Height))/Math.Max(1,rows.Count)-1;
        double labelWidth=ActualWidth/5.4;
        double fixedWidth=rows.Count==0?1:rows[0].Label.GetValueRowMetrics(16,$"LP {rows.Count-1}").Width;
        double font=Math.Max(1,Math.Min(appearance.ValueSize,Math.Min(rowHeight,16*(labelWidth-2)/Math.Max(1,fixedWidth))));
        for(int i=0;i<rows.Count;i++)
        {
            var row=rows[i];
            row.Label.TextFontSize=row.Value.TextFontSize=font;
            row.Label.TextBrush=row.Value.TextBrush=foreground;
            row.Fill.Background=accent;
            row.Shadow.Background=foreground;
            row.SystemScale.ScaleX=reading!.SystemPercent is {} all && i<all.Length?all[i]/100:0;
            double load=percentages[i];
            row.Scale.ScaleX=load/100;
            row.Value.Text=load is >0 and <0.5?"<1%":$"{load:0}%";
        }
    }
}
