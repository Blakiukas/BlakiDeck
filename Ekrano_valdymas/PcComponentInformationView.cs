using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ekrano_valdymas;

// Presentation only: static values come from the opening snapshot; sensors use
// the existing telemetry owner. No hardware polling belongs in this view.
internal sealed class PcComponentInformationView : StackPanel
{
    private static readonly Brush Accent=new SolidColorBrush(Color.FromRgb(100,165,245));
    private readonly Dictionary<string,TextBlock> liveValues=[];
    private StackPanel livePanel=new();
    private string liveSignature="";
    private static TextBlock Label(string text,double size=14,Brush? brush=null)=>new(){Text=text,FontSize=size,Foreground=brush??Brushes.WhiteSmoke,TextWrapping=TextWrapping.Wrap};
    private StackPanel Card(string heading)
    {
        var body=new StackPanel();var title=Label(heading,16,Accent);title.FontWeight=FontWeights.SemiBold;title.Margin=new Thickness(0,0,0,4);body.Children.Add(title);
        Children.Add(new Border{Child=body,Padding=new Thickness(9,6,9,6),Margin=new Thickness(0,0,0,7),CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromArgb(55,255,255,255)),Background=new SolidColorBrush(Color.FromArgb(9,255,255,255))});return body;
    }
    private static TextBlock Row(StackPanel body,string name,string value)
    {
        var grid=new Grid{Margin=new Thickness(0,1,0,1)};grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=new GridLength(1.25,GridUnitType.Star)});
        var key=Label(name,13,new SolidColorBrush(Color.FromRgb(180,180,180)));key.Margin=new Thickness(0,0,12,0);grid.Children.Add(key);
        var text=Label(value);Grid.SetColumn(text,1);grid.Children.Add(text);body.Children.Add(grid);return text;
    }
    internal void Present(PcSpecificationDevice device)
    {
        Children.Clear();liveValues.Clear();liveSignature="";
        var fields=device.Text.Replace("\r\n","\n").Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>{int colon=line.IndexOf(": ",StringComparison.Ordinal);return colon<0?(Key:"Information",Value:line):(Key:line[..colon],Value:line[(colon+2)..]);}).ToArray();
        string[] highlights=device.Category switch
        {
            "CPU"=>["Cores","Logical processors","L3 cache"],"Graphics"=>["Dedicated VRAM (driver reported)","Reported refresh rate (Hz)"],
            "Storage"=>fields.Any(f=>f.Key=="Volume")?["Capacity","Free"]:["Capacity","Storage bus","Partition style"],
            "Audio"=>["Direction","Shared-mode sample rate"],"Network"=>["Link status","Reported link rate"],
            "USB display adapters"=>["Reported refresh rate (Hz)"],"Displays"=>["Active signal resolution","Refresh rate"],"Board & BIOS"=>["BIOS version","Release date"],"System"=>["RAM available to Windows","OS architecture"],_=>[]
        };
        var summary=new Grid{Margin=new Thickness(0,0,0,7)};
        var chosen=highlights.Select(k=>fields.FirstOrDefault(f=>f.Key==k)).Where(f=>f.Key!=null).ToArray();
        for(int i=0;i<chosen.Length;i++)
        {
            summary.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var tile=new StackPanel();var value=Label(chosen[i].Value.StartsWith("Not reported")?"Not reported":chosen[i].Value,20,Accent);value.ToolTip=chosen[i].Value;value.FontWeight=FontWeights.SemiBold;tile.Children.Add(value);tile.Children.Add(Label(chosen[i].Key,12));
            var border=new Border{Child=tile,Padding=new Thickness(9,6,9,6),Margin=new Thickness(i==0?0:6,0,0,0),CornerRadius=new CornerRadius(6),Background=new SolidColorBrush(Color.FromArgb(24,100,165,245))};Grid.SetColumn(border,i);summary.Children.Add(border);
        }
        if(chosen.Length>0)Children.Add(summary);
        if(double.TryParse(fields.FirstOrDefault(f=>f.Key=="Used (%)").Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double percent))
        {
            var usage=Card("Space usage");usage.Children.Add(Label($"{percent:0.0}% used"));usage.Children.Add(new ProgressBar{Minimum=0,Maximum=100,Value=percent,Height=8,Margin=new Thickness(0,8,0,0),Foreground=Accent,Background=new SolidColorBrush(Color.FromArgb(35,255,255,255))});
        }
        foreach(var group in fields.Where(f=>!highlights.Contains(f.Key)&&f.Key!="Used (%)").GroupBy(f=>Group(device.Category,f.Key)))
        {
            var body=Card(group.Key);foreach(var field in group)Row(body,field.Key,field.Value);
        }
        if(device.Category=="Storage"&&fields.Any(f=>f.Key=="Windows health"))
            Children.Add(Label("Windows health is a reported device status, not a speed test or a complete SMART diagnosis.",12,new SolidColorBrush(Color.FromRgb(180,180,180))));
        livePanel=new StackPanel();Children.Add(livePanel);
    }
    private static string Group(string category,string key)=>category switch
    {
        "CPU"=>key.Contains("cache")||key.Contains("core",StringComparison.OrdinalIgnoreCase)||key=="Logical processors"?"Topology & cache":key.Contains("clock")||key.Contains("virtualization")?"Clock & firmware":"Processor identity",
        "Graphics" or "USB display adapters"=>key.StartsWith("Driver")?"Driver":key.Contains("display")||key.Contains("refresh")?"Windows-reported display mode":category=="Graphics"?"Graphics hardware":"USB display adapter",
        "Board & BIOS"=>key.Contains("BIOS")||key=="Release date"?"BIOS & firmware":"Motherboard",
        "Storage"=>key is "Free" or "Used" or "File system" or "Label" or "Volume"?"Volume":key.Contains("sector",StringComparison.OrdinalIgnoreCase)||key.Contains("partition",StringComparison.OrdinalIgnoreCase)||key is "Partitions" or "Storage bus" or "Windows-reported interface"?"Connection & layout":key is "Windows health" or "Read-only" or "Offline" or "Windows boot volume on disk"?"Windows status":"Drive identity",
        "Network"=>key.Contains("address",StringComparison.OrdinalIgnoreCase)||key is "Gateways" or "DNS servers" or "IPv4 MTU" or "DHCP enabled" or "IP configuration"?"Network configuration":key is "Connection" or "Enabled" or "Link status" or "Reported link rate"?"Connection":"Adapter identity",
        "Audio"=>key.Contains("mode")||key=="Channels"?"Windows shared audio format":"Endpoint & role",
        "Displays"=>key.StartsWith("Manufactur")?"Display identity (EDID)":"Active display & desktop",
        "System"=>key is "Windows" or "Version" or "Build" or "OS architecture" or "Last boot" or "Power plan"?"Windows & session":"Computer platform",
        _=>"Details"
    };
    internal void UpdateLive(HardwareReading[] readings,bool supported)
    {
        livePanel.Visibility=supported?Visibility.Visible:Visibility.Collapsed;if(!supported)return;
        string signature=string.Join("|",readings.Select(r=>r.Id+":"+r.Unit));
        if(signature!=liveSignature||livePanel.Children.Count==0)
        {
            liveSignature=signature;livePanel.Children.Clear();liveValues.Clear();
            var heading=Label("Current sensor readings",16,Accent);heading.Margin=new Thickness(0,15,0,8);livePanel.Children.Add(heading);
            if(readings.Length==0)livePanel.Children.Add(Label("Current readings are not available for this device.",13));
            foreach(var group in readings.GroupBy(r=>r.Unit switch{"MHz"=>"Clocks","W" or "V"=>"Power & voltage","°C"=>"Temperatures","RPM"=>"Cooling","MB"=>"Memory",_=>"Utilization"}))
            {
                var panel=new StackPanel{Margin=new Thickness(0,8,0,4)};panel.Children.Add(Label(group.Key,14,Accent));livePanel.Children.Add(panel);
                foreach(var r in group)liveValues[r.Id]=Row(panel,r.Name,"");
            }
        }
        foreach(var r in readings)if(liveValues.TryGetValue(r.Id,out var value))value.Text=r.Unit=="MB"?r.DisplayIn("GB"):r.Display;
    }
}
