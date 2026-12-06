using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static Ekrano_valdymas.SystemMonitorWidget;

namespace Ekrano_valdymas;

internal sealed class FrameDetailsView : Grid
{
    private readonly List<(Grid Fill,MetricKind Busy,MetricKind Wait)> timingBars=[];
    private sealed class FrameHeader(OpticallyCenteredText title, OpticallyCenteredText legend) : Grid
    {
        protected override Size ArrangeOverride(Size size)
        {
            var result=base.ArrangeOverride(size);
            if(!title.IsVisible)return result;
            var titleInk=title.GetCenteringReferenceBounds();
            var legendInk=legend.GetCenteringReferenceBounds();
            if(titleInk.IsEmpty || legendInk.IsEmpty)return result;
            double baseline=title.TransformToAncestor(this).TransformBounds(titleInk).Bottom;
            double offset=baseline-legend.TransformToAncestor(this).TransformBounds(legendInk).Bottom;
            var slot=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(legend);
            slot.Offset(0,offset);
            legend.Arrange(slot);
            return result;
        }
    }

    private OpticallyCenteredText? frameLegend;
    private (string? Cpu,string? Gpu,string? CpuGap,string? GpuGap) palette;
    private Brush cpuBrush=Brushes.Orange,gpuBrush=Brushes.LawnGreen,cpuGapBrush=Brushes.Yellow,gpuGapBrush=Brushes.Yellow;
    private readonly Button? info;
    private static readonly MetricKind[] Hardware = [MetricKind.CpuLoad, MetricKind.GpuLoad, MetricKind.MemoryUsed,
        MetricKind.VramUsed, MetricKind.DiskRead, MetricKind.DiskWrite];
    private readonly Dictionary<MetricKind, OpticallyCenteredText> values = new();
    private readonly Dictionary<MetricKind, ScaleTransform> bars = new();
    private readonly OpticallyCenteredText title;
    private readonly Dictionary<MetricKind,OpticallyCenteredText> diskLabels = new();
    private readonly PerformanceTableType typography = new();
    private OpticallyCenteredText frameLabel=null!;
    private readonly List<ColumnDefinition> frameLabelColumns=[];
    private string frameCaption="",wrappedFrameCaption="";

    private void FitFrameCaption()
    {
        if(frameLabel.ActualWidth<=0)return;
        double width=frameLabel.GetValueRowMetrics(frameLabel.TextFontSize,frameCaption).Width;
        frameLabel.Text=width+4<=frameLabel.ActualWidth?frameCaption:wrappedFrameCaption;
    }

    internal MetricKind Kind { get; }
    internal FrameDetailsView() : this(MetricKind.FrameDetails) { }
    internal FrameDetailsView(MetricKind kind)
    {
        Kind=kind;
        bool combined=kind==MetricKind.FrameDetails;
        Margin = new Thickness(7, 3, 7, 3);
        ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        if(combined){ColumnDefinitions.Add(new(){Width=new GridLength(16)});ColumnDefinitions.Add(new());}
        for (int i = 0; i < 8; i++) RowDefinitions.Add(new());
        string titleKey=kind switch {MetricKind.GameFrames=>"Game frames",MetricKind.SystemReadings=>"System readings",_=>"Performance details"};
        title = Text(UiLanguage.Caption(titleKey));
        title.TextFontWeight = FontWeights.SemiBold;
        var header=new Grid{HorizontalAlignment=HorizontalAlignment.Left};
        header.ColumnDefinitions.Add(new());
        header.Children.Add(title);
        if(kind!=MetricKind.SystemReadings)
        {
            header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            info=InformationButton(this,titleKey,combined?"Frame details help":"Game frames help");
            if(kind==MetricKind.GameFrames)
            {
                info.BorderThickness=new Thickness(0);
                ((OpticallyCenteredText)info.Content).SetBinding(OpticallyCenteredText.TextBrushProperty,
                    new System.Windows.Data.Binding(nameof(title.TextBrush)){Source=title});
            }
            header.Children.Add(info);SetColumn(info,1);
        }
        Children.Add(header);SetColumnSpan(header,ColumnDefinitions.Count);
        if(combined){
        var divider=new Border{Width=1,Margin=new Thickness(0,4,0,4)};
        divider.SetResourceReference(Border.BackgroundProperty,"PanelDividerBrush");
        Children.Add(divider);SetRow(divider,1);SetRowSpan(divider,7);SetColumn(divider,1);
        }
        if(kind!=MetricKind.SystemReadings)BuildFrames(header);
        if(kind!=MetricKind.GameFrames)BuildSection(combined?2:0, "System readings", Hardware, ["CPU", "GPU", "RAM", "VRAM", "Read", "Write"]);
    }

    internal static Button InformationButton(FrameworkElement owner,string titleKey,string helpKey)
    {
        var symbol=new OpticallyCenteredText{Text="\uE946",TextFontFamily=new FontFamily("Segoe MDL2 Assets"),TextFontSize=22,
            TextFontWeight=FontWeights.Normal,Width=24,Height=24,CenterCapToBaseline=false,InkAlignment=HorizontalAlignment.Center,IsHitTestVisible=false};
        symbol.SetResourceReference(OpticallyCenteredText.TextBrushProperty,"PanelTextBrush");
        var caption=UiLanguage.Caption(titleKey);
        var button=new Button{Content=symbol,Width=30,Height=30,Padding=new Thickness(0),Margin=new Thickness(3,0,3,0),
            Tag="NoWindowDrag",VerticalAlignment=VerticalAlignment.Center,ToolTip=caption};
        button.SetResourceReference(StyleProperty,"ModuleOptionsButtonStyle");
        System.Windows.Automation.AutomationProperties.SetName(button,caption);
        button.Click+=(_,e)=>{e.Handled=true;AppMessage.Show(Window.GetWindow(owner),UiLanguage.Caption(helpKey),caption);};
        return button;
    }

    private static OpticallyCenteredText Text(string text)
    {
        var item = new OpticallyCenteredText { Text = text, TextFontSize = 13, FitToBox = true,
            InkAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 0, 3, 0) };
        item.SetResourceReference(OpticallyCenteredText.TextBrushProperty, "PanelTextBrush");
        return item;
    }

    private void BuildFrames(Grid header)
    {
        var heading=Text(Kind==MetricKind.FrameDetails?UiLanguage.Caption("Game frames")+" · "+UiLanguage.Caption("Busy / Wait"):UiLanguage.Caption("Busy / Wait"));
        heading.TextFontWeight=FontWeights.Bold;
        if(Kind!=MetricKind.GameFrames)typography.SectionHeaders.Add(heading);
        if(Kind==MetricKind.GameFrames){
            frameLegend=heading;
            heading.SetBinding(OpticallyCenteredText.TextBrushProperty,new System.Windows.Data.Binding(nameof(title.TextBrush)){Source=title});
            var band=new FrameHeader(title,heading){Margin=new Thickness(0,0,6,0)};
            var captionColumn=new ColumnDefinition{Width=new GridLength(.8,GridUnitType.Star)};
            band.ColumnDefinitions.Add(captionColumn);frameLabelColumns.Add(captionColumn);
            band.ColumnDefinitions.Add(new(){Width=new GridLength(2,GridUnitType.Star)});
            heading.InkAlignment=HorizontalAlignment.Center;heading.HorizontalAlignment=HorizontalAlignment.Center;
            heading.VerticalAlignment=VerticalAlignment.Center;band.Children.Add(heading);SetColumn(heading,1);
            Children.Remove(header);band.Children.Add(header);SetColumnSpan(header,2);Children.Add(band);
            void FitHeader()=>header.MaxWidth=Math.Max(0,captionColumn.ActualWidth+(band.ColumnDefinitions[1].ActualWidth-heading.ActualWidth)/2-4);
            band.SizeChanged+=(_,_)=>FitHeader();heading.SizeChanged+=(_,_)=>FitHeader();
            RowDefinitions[1].Height=new GridLength(0);
        }
        else {Children.Add(heading);SetRow(heading,1);}
        Add("Avg. frame time",2,MetricKind.FrameAnalysis,MetricKind.FrameApp,Brushes.Transparent);
        Add("CPU",4,MetricKind.FrameCpuBusy,MetricKind.FrameCpuWait,Brushes.Orange);
        Add("GPU",6,MetricKind.FrameGpuBusy,MetricKind.FrameGpuWait,Brushes.LawnGreen);
        void Add(string label,int row,MetricKind first,MetricKind second,Brush color)
        {
            var line=new Grid{Margin=new Thickness(0,0,6,0)};
            line.ColumnDefinitions.Add(new(){Width=new GridLength(.8,GridUnitType.Star)});
            frameLabelColumns.Add(line.ColumnDefinitions[0]);
            line.ColumnDefinitions.Add(new());line.ColumnDefinitions.Add(new());
            string caption=UiLanguage.Caption(label);
            var name=Text(caption);
            if(first==MetricKind.FrameAnalysis){
                frameLabel=name;frameCaption=wrappedFrameCaption=caption;
                if(caption.Contains(' ')){
                    int split=Enumerable.Range(0,caption.Length).Where(i=>caption[i]==' ').MinBy(i=>Math.Abs(caption.Length/2-i));
                    wrappedFrameCaption=caption[..split]+"\n"+caption[(split+1)..];
                }
                typography.Register(name,wrappedFrameCaption);
                name.SizeChanged+=(_,_)=>FitFrameCaption();
            }
            else typography.Register(name);
            line.Children.Add(name);
            var fill=new Grid();var track=new Border{Margin=new Thickness(3,3,3,3),Child=fill,BorderThickness=new Thickness(1)};
            track.SetResourceReference(Border.BorderBrushProperty,"PanelDividerBrush");
            line.Children.Add(track);SetColumn(track,1);SetColumnSpan(track,2);
            if(first!=MetricKind.FrameAnalysis){
                for(int i=0;i<3;i++)fill.ColumnDefinitions.Add(new());
                var busy=new Border{Background=color,Opacity=.6};fill.Children.Add(busy);
                var wait=new Border{Background=Brushes.Gray,Opacity=.55};fill.Children.Add(wait);SetColumn(wait,1);
                timingBars.Add((fill,first,second));
            }
            foreach(var (kind,column) in new[]{(first,1),(second,2)}){
                var value=Text("—");value.InkAlignment=HorizontalAlignment.Center;
                typography.Register(value,kind==MetricKind.FrameApp?"888 FPS":"888.88 ms");
                typography.MarkReading(value);values.Add(kind,value);line.Children.Add(value);SetColumn(value,column);
            }
            Children.Add(line);SetRow(line,row);SetRowSpan(line,2);
        }
    }

    private void BuildSection(int column, string heading, MetricKind[] metrics, string[] names)
    {
        if(Kind==MetricKind.SystemReadings)RowDefinitions[1].Height=new GridLength(0);
        else {
        var label = Text(UiLanguage.Caption(heading)); label.TextFontWeight = FontWeights.Bold;
        typography.SectionHeaders.Add(label);
        Children.Add(label); SetRow(label, 1); SetColumn(label, column);
        }
        for (int i = 0; i < metrics.Length; i++)
        {
            var kind = metrics[i];
            var line = new Grid();
            line.ColumnDefinitions.Add(new());
            line.ColumnDefinitions.Add(new() { Width = new GridLength(2.05, GridUnitType.Star) });
            var name = Text(UiLanguage.Caption(names[i]));
            if (kind is MetricKind.DiskRead or MetricKind.DiskWrite)
            {
                diskLabels.Add(kind,name);
                typography.Register(name,"SSD Write","HDD Write","SCM Write","Disk Write");
            }
            else typography.Register(name);
            line.Children.Add(name);
            var value = Text("—"); value.InkAlignment = HorizontalAlignment.Right;
            typography.Register(value, kind switch {
                MetricKind.FrameApp => "888 FPS",
                MetricKind.DiskRead or MetricKind.DiskWrite => "100.0%",
                MetricKind.CpuLoad or MetricKind.GpuLoad or MetricKind.MemoryUsed or MetricKind.VramUsed => "100%",
                _ => "888.88 ms"
            });
            values.Add(kind, value); typography.MarkReading(value);
            if (kind != MetricKind.FrameApp)
            {
                var scale = new ScaleTransform(0, 1);
                bars.Add(kind, scale);
                var fill = new Border { Opacity = .42, RenderTransform = scale };
                fill.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(value.TextBrush)) { Source = value });
                var track = new Border { Margin = new Thickness(3,2,3,2), Child = fill, BorderThickness = new Thickness(1) };
                track.SetResourceReference(Border.BorderBrushProperty, "PanelDividerBrush");
                line.Children.Add(track); SetColumn(track,1);
                value.InkAlignment = HorizontalAlignment.Center;
            }

            line.Children.Add(value); SetColumn(value, 1);
            Children.Add(line); SetColumn(line, column); SetRow(line, i + 2);
        }
    }

    internal void Update(IReadOnlyDictionary<MetricKind,double?> data, double totalRam, MetricPresentation appearance,double? totalVram,StorageInfo? disk,double? diskRead,double? diskWrite)
    {
        title.Visibility = appearance.HideTitle ? Visibility.Collapsed : Visibility.Visible;
        if(info!=null)info.Visibility=title.Visibility;
        RowDefinitions[0].Height = appearance.HideTitle && Kind!=MetricKind.GameFrames ? new GridLength(0) : GridLength.Auto;
        title.TextFontSize = appearance.TitleSize;
        title.FitToBox = appearance.AutoFit;
        title.ClipToBounds = true;
        typography.Configure(appearance.ValueSize,appearance.AutoFit);
        if(frameLegend!=null)
        {
            frameLegend.TextFontSize=appearance.TitleSize*.88;

        }
        double minLabel=appearance.AutoFit||Kind==MetricKind.SystemReadings?0:frameLabel.GetValueRowMetrics(appearance.ValueSize,wrappedFrameCaption).Width+10;
        foreach(var column in frameLabelColumns)column.MinWidth=minLabel;
        if(Kind!=MetricKind.SystemReadings)FitFrameCaption();
        typography.ApplyColors(title,appearance.TitleColor,appearance.Color);
        foreach (var row in RowDefinitions.Skip(1))
            row.MaxHeight = typography.EffectiveSize * 1.2 + Math.Clamp(appearance.TableRowSpacing,0,32) + 4;
        double buttonHeight=info?.Height??0;
        RowDefinitions[0].MinHeight = appearance.HideTitle ? 0 : buttonHeight;
        RowDefinitions[0].MaxHeight = Math.Max(buttonHeight, appearance.TitleSize * 1.5 + 4);
        double frame=data.GetValueOrDefault(MetricKind.FrameAnalysis)??0;
        if(Kind==MetricKind.GameFrames && palette!=(appearance.FrameCpuColor,appearance.FrameGpuColor,appearance.FrameCpuGapColor??appearance.FrameGapColor,appearance.FrameGpuGapColor??appearance.FrameGapColor))
        {
            palette=(appearance.FrameCpuColor,appearance.FrameGpuColor,appearance.FrameCpuGapColor??appearance.FrameGapColor,appearance.FrameGpuGapColor??appearance.FrameGapColor);
            static Brush Resolve(string? color,Brush fallback)
            {
                if(color==null || new BrushConverter().ConvertFromInvariantString(color) is not Brush brush)return fallback;
                brush.Freeze();return brush;
            }
            cpuBrush=Resolve(palette.Cpu,Brushes.Orange);
            gpuBrush=Resolve(palette.Gpu,Brushes.LawnGreen);
            cpuGapBrush=Resolve(palette.CpuGap,Brushes.Yellow);
            gpuGapBrush=Resolve(palette.GpuGap,Brushes.Yellow);
        }
        double? difference=data.GetValueOrDefault(MetricKind.FrameCpuBusy)-data.GetValueOrDefault(MetricKind.FrameGpuBusy);
        foreach(var (fill,busy,wait) in timingBars){
            if(Kind==MetricKind.GameFrames)
            {
                bool cpu=busy==MetricKind.FrameCpuBusy;
                ((Border)fill.Children[0]).Background=cpu?cpuBrush:gpuBrush;
                values[busy].TextBrush=appearance.FrameAdaptive && difference is double gap && (cpu?gap:-gap)>appearance.FrameGapMs
                    ? (cpu?cpuGapBrush:gpuGapBrush) : values[MetricKind.FrameApp].TextBrush;
            }
            double work=Math.Max(0,data.GetValueOrDefault(busy)??0),idle=Math.Max(0,data.GetValueOrDefault(wait)??0);
            fill.ColumnDefinitions[0].Width=new GridLength(work,GridUnitType.Star);
            fill.ColumnDefinitions[1].Width=new GridLength(idle,GridUnitType.Star);
            fill.ColumnDefinitions[2].Width=new GridLength(Math.Max(0,frame-work-idle),GridUnitType.Star);
        }
        foreach(var (kind,label) in diskLabels)
        {
            string type=disk?.MediaType??"Disk";
            label.Text=type+(kind==MetricKind.DiskRead?" Read":" Write");
            label.ToolTip=disk==null?null:disk.Description+" · "+UiLanguage.Caption(disk.Reference?.Source??"Reference unavailable");
        }
        foreach (var (kind, value) in values)
        {
            double? n = kind switch {MetricKind.DiskRead=>diskRead, MetricKind.DiskWrite=>diskWrite,_=>data.GetValueOrDefault(kind)};
            double? limit=kind switch {MetricKind.CpuLoad or MetricKind.GpuLoad=>100,MetricKind.MemoryUsed=>totalRam,MetricKind.VramUsed=>totalVram,
                MetricKind.DiskRead=>disk?.Reference?.ReadMBps*1048576,MetricKind.DiskWrite=>disk?.Reference?.WriteMBps*1048576,_=>frame};
            value.Text = n is not {} v ? "—" : kind switch {
                MetricKind.FrameApp => $"{v:0} FPS",
                MetricKind.CpuLoad or MetricKind.GpuLoad => $"{v:0}%",
                MetricKind.MemoryUsed or MetricKind.VramUsed when limit > 0 => $"{100*v/limit:0}%",
                MetricKind.MemoryUsed or MetricKind.VramUsed => $"{v:0.0} GB",
                MetricKind.DiskRead or MetricKind.DiskWrite when limit > 0 => v>0 && v<limit*.001 ? "<0.1%" : $"{100*v/limit:0.#}%",
                MetricKind.DiskRead or MetricKind.DiskWrite => "—",
                _ => $"{v:0.00} ms" };
            if (bars.TryGetValue(kind, out var bar)) bar.ScaleX = limit > 0 && n.HasValue ? Math.Clamp(n.Value/limit.Value,0,1) : 0;
            if(kind is MetricKind.MemoryUsed or MetricKind.VramUsed && n.HasValue)
                value.ToolTip=limit>0?$"{n:0.0} / {limit:0.0} GB":null;
        }
    }
}
