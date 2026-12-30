using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ekrano_valdymas;

internal sealed class RamInformationView : StackPanel
{
    private static readonly Brush Muted=new SolidColorBrush(Color.FromRgb(180,180,180));
    private static TextBlock Label(string text,double size=14, bool strong=false)=>new()
    {
        Text=text,FontSize=size,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
        Foreground=Brushes.WhiteSmoke,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,1,8,1)
    };
    private StackPanel Section(string heading)
    {
        var panel=new StackPanel();panel.Children.Add(Label(heading,17,true));
        Children.Add(new Border{Child=panel,Padding=new Thickness(9,6,9,6),Margin=new Thickness(0,0,0,7),
            BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromRgb(75,73,69)),CornerRadius=new CornerRadius(6)});
        return panel;
    }
    private static void Table(Panel parent,IEnumerable<string[]> rows,int columns)
    {
        var grid=new Grid();
        for(int c=0;c<columns;c++)grid.ColumnDefinitions.Add(new(){Width=new GridLength(c==0?1.25:1,GridUnitType.Star)});
        int r=0;
        foreach(var row in rows)
        {
            grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var background=new Border{Background=r%2==0?new SolidColorBrush(Color.FromArgb(12,255,255,255)):Brushes.Transparent};
            Grid.SetRow(background,r);Grid.SetColumnSpan(background,columns);grid.Children.Add(background);
            for(int c=0;c<Math.Min(columns,row.Length);c++)
            {
                var text=Label(row[c],14,c>0);text.Margin=new Thickness(5,1,5,1);
                if(c==0)text.Foreground=Muted;
                Grid.SetRow(text,r);Grid.SetColumn(text,c);grid.Children.Add(text);
            }
            r++;
        }
        parent.Children.Add(grid);
    }
    private static string[] Lines(string text)=>text.Replace("\r","").Split('\n',StringSplitOptions.RemoveEmptyEntries);
    private static string[] Pair(string text)
    {
        int split=text.IndexOf(": ",StringComparison.Ordinal);
        return split<0?[text,""]:[text[..split],text[(split+2)..]];
    }
    internal void Present(PcSpecificationDevice device,RamInformationSnapshot? snapshot)
    {
        Children.Clear();
        var module=Section("Module · Windows / firmware");Table(module,Lines(device.Text).Select(Pair),2);
        if(snapshot==null){Children.Add(Label("Reading RAM information…"));return;}
        var stamp=Label("Snapshot: "+snapshot.SampledAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),13);stamp.Foreground=Muted;Children.Add(stamp);
        var controller=Lines(snapshot.Controller);
        var clocks=Section("Clocks & voltages · shared controller");
        var clockLines=controller.Where(l=>l.StartsWith("MCLK:")||l.StartsWith("UCLK:")||l.StartsWith("FCLK:")||l.StartsWith("SoC voltage:")||l.StartsWith("CLDO VDDP")||l.StartsWith("RAM VDD / VDDQ:")).ToArray();
        Table(clocks,clockLines.Select(Pair),2);
        if(clockLines.Length==0)clocks.Children.Add(Label("N/A — no controller sensor snapshot."));
        var timings=Section("Active timings · clock cycles");
        var channels=new List<(string Name,Dictionary<string,string> Values)>();
        foreach(string line in controller)
        {
            if(line.StartsWith("UMC ")&&line.Contains("·"))channels.Add((line.Split('·')[0].Trim(),new()));
            else if(channels.Count>0 && (line.StartsWith("t")||line.StartsWith("CS ")||line.StartsWith("Command rate:")||line.StartsWith("Gear Down Mode:")))
                foreach(string item in line.Split(" · ")){var pair=Pair(item);channels[^1].Values[pair[0]]=pair[1];}
        }
        if(channels.Count>0)
        {
            var rows=new List<string[]>{new[]{"Parameter"}.Concat(channels.Select(c=>c.Name)).ToArray()};
            foreach(string key in channels.SelectMany(c=>c.Values.Keys).Distinct())rows.Add(new[]{key}.Concat(channels.Select(c=>c.Values.GetValueOrDefault(key,"N/A"))).ToArray());
            Table(timings,rows,channels.Count+1);
        }
        else foreach(string line in controller.Where(l=>l.Contains("N/A")))timings.Children.Add(Label(line));
        var matches=snapshot.Modules?.Where(m=>device.MemorySerial.Length==8 && m.Serial.Equals(device.MemorySerial,StringComparison.OrdinalIgnoreCase)).ToArray()??[];
        var profiles=Section("Stored profiles · selected module");
        profiles.Children.Add(Label("Profile settings are separate from the active controller settings.",13));
        if(matches.Length!=1)
        {
            profiles.Children.Add(Label("Module mapping unavailable. Detected SPD devices:"));profiles.Children.Add(Label(snapshot.Profiles));
        }
        else
        {
            var entries=new List<(string Name,Dictionary<string,string> Values)>();
            Dictionary<string,string>? values=null;var notes=new List<string>();
            foreach(string line in Lines(matches[0].Text))
            {
                if((line.StartsWith("JEDEC")||line.StartsWith("XMP ")||line.StartsWith("EXPO "))&&line.Contains(" · "))
                {
                    var pieces=line.Split(" · ");values=new();entries.Add((pieces[0],values));
                    foreach(string p in pieces.Skip(1)){int space=p.IndexOf(' ');values[p[..space]=="nominal"?"Data rate":p[..space]]=p[(space+1)..];}
                }
                else if(values!=null && (line.StartsWith("t")||line.StartsWith("Profile VDD")))
                    foreach(string p in line.Replace("Profile ","").Split(" · ")){int space=p.IndexOf(' ');if(space>0)values[p[..space]]=p[(space+1)..];}
                else if(line.Contains("N/A")||line.StartsWith("EXPO:")||line.StartsWith("XMP:")){values=null;notes.Add(line);}
            }
            foreach(var batch in entries.Chunk(2))
            {
                var rows=new List<string[]>{new[]{"Parameter"}.Concat(batch.Select(p=>p.Name)).ToArray()};
                foreach(string key in batch.SelectMany(p=>p.Values.Keys).Distinct())rows.Add(new[]{key}.Concat(batch.Select(p=>p.Values.GetValueOrDefault(key,"—"))).ToArray());
                Table(profiles,rows,batch.Length+1);
            }
            profiles.Children.Add(Label("— = not supplied in this profile",13));
            foreach(string note in notes)profiles.Children.Add(Label(note,13));
        }
        var sources=new TextBlock{Text=snapshot.TextFor(device.MemorySerial),TextWrapping=TextWrapping.Wrap,Foreground=Muted,FontSize=13};
        Children.Add(new Expander{Header="Sources & full snapshot",Content=sources,Foreground=Brushes.WhiteSmoke,
            Style=AirthingsEditorVisuals.DisclosureStyle(),FontSize=14,Margin=new Thickness(0,4,0,8)});
    }
}
