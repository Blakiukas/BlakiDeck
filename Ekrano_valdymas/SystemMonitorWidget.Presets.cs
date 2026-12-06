using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Ekrano_valdymas;
public partial class SystemMonitorWidget
{
    internal static string MetricGroup(MetricKind kind)=>IsFrameMetric(kind)?UiLanguage.Caption("FPS / Performance"):kind.ToString().StartsWith("Cpu")?"CPU":kind.ToString().StartsWith("Gpu")||kind==MetricKind.VramUsed?"GPU":IsDisk(kind)?"Disk":"";
    internal static void AddGroupedSensor(ItemsControl parent,MetricKind kind,MenuItem item)
    {
        string group=MetricGroup(kind);
        if(group.Length==0){parent.Items.Add(item);return;}
        var menu=parent.Items.OfType<MenuItem>().FirstOrDefault(m=>Equals(m.Tag,"sensor-group:"+group));
        if(menu==null){menu=new MenuItem{Header=group,Tag="sensor-group:"+group};parent.Items.Insert(parent.Items.OfType<MenuItem>().Count(m=>m.Tag is string t&&t.StartsWith("sensor-group:")),menu);}
        menu.Items.Add(item);
    }
    private sealed record PresetCell(string? Target,string? Name,string? Appearance,string? Icon,bool Active,MetricPresentation? Sensor);
    private sealed record SavedPreset(MonitorGridLayout Grid,PresetCell[] Cells);
    private sealed record ButtonAppearance(string? Name,string? Icon,string Family="Segoe UI Semibold",double Size=14,bool Bold=false,bool Italic=false,string? Mode=null);
    private sealed record PresetFile(string Selected,Dictionary<string,SavedPreset> Layouts,Dictionary<string,ButtonAppearance>? Buttons=null);
    private Dictionary<string,ButtonAppearance> buttonAppearances=new();
    private readonly Dictionary<string,SavedPreset> savedPresets=new();
    private string selectedPreset="All";
    internal string SelectedPreset=>selectedPreset;
    private string PresetsPath=>settingsFile+".presets.json";
    private static readonly string[] PresetNames=["All","CPU","GPU","Disk"];
    private void InitializePresets()
    {
        try{if(File.Exists(PresetsPath)&&JsonSerializer.Deserialize<PresetFile>(File.ReadAllText(PresetsPath)) is {} file){buttonAppearances=file.Buttons??new();foreach(var pair in file.Layouts.Where(p=>PresetNames.Contains(p.Key)&&p.Value.Grid.Columns==GridColumns&&p.Value.Grid.IsValid(Slots.Count)))savedPresets[pair.Key]=pair.Value;if(PresetNames.Contains(file.Selected))selectedPreset=file.Selected;}}
        catch(Exception ex){InteractionDiagnostics.RecordFailure("Monitor presets",ex);}
        // The existing working files are authoritative for edits made since the
        // last switch; never overwrite them with an older preset snapshot here.
        RemoveGeneratedPresets();
        BuildPresetButtons();
    }
    private SavedPreset CapturePreset()=>new(CaptureGridLayout(),Slots.Select(s=>new PresetCell(s.TransferTarget,s.Shortcut?.CustomName,s.Shortcut?.Presentation,s.Shortcut?.IconPath,s.IsActive,SensorCellPreferences.Capture(CellLocation(s),s.TransferTarget))).ToArray());
    private static bool LegacyGpuTarget(string? target)=>target is "sensor:GpuPowerLimit" or "sensor:GpuPowerLimitActive" or "sensor:GpuThermalLimitActive" or "sensor:GpuLimitReason";
    internal static bool IsRetiredFrameTarget(string? target) => target is "sensor:GameCpuCores" or "sensor:FrameStutters" or "sensor:FramePcLatency";
    private SavedPreset SplitPerformanceDetails(SavedPreset preset)
    {
        foreach (var area in preset.Grid.Cells)
        {
            if (area.Slot >= preset.Cells.Length || preset.Cells[area.Slot].Target != "sensor:FrameDetails") continue;
            bool horizontal = area.Width >= 2;
            if (!horizontal && area.Height < 4) continue;
            var occupied = preset.Grid.Cells.Select(c => c.Slot).ToHashSet();
            int slot = Enumerable.Range(0, Slots.Count).FirstOrDefault(i => !occupied.Contains(i) &&
                (i >= preset.Cells.Length || string.IsNullOrEmpty(preset.Cells[i].Target)), -1);
            if (slot < 0) continue;

            var left = horizontal ? area with { Width = (area.Width + 1) / 2 } : area with { Height = area.Height / 2 };
            var right = horizontal
                ? area with { Slot = slot, X = area.X + left.Width, Width = area.Width - left.Width }
                : area with { Slot = slot, Y = area.Y + left.Height, Height = area.Height - left.Height };
            var cells = preset.Cells.ToList();
            while (cells.Count <= slot) cells.Add(new(null, null, null, null, true, null));
            var original = cells[area.Slot];
            cells[area.Slot] = original with { Target = "sensor:GameFrames" };
            cells[slot] = original with { Target = "sensor:SystemReadings" };
            var grid = preset.Grid.Move(left);
            preset = new(grid with { Cells = [..grid.Cells, right] }, cells.ToArray());
        }
        return preset;
    }

    private SavedPreset UpgradePreset(SavedPreset preset)
    {
        preset = SplitPerformanceDetails(preset);
        var retired = preset.Cells.Select((cell, index) => (cell, index))
            .Where(entry => IsRetiredFrameTarget(entry.cell.Target))
            .Select(entry => entry.index).ToHashSet();
        if (retired.Count > 0)
        {
            var updated = preset.Cells.ToArray();
            foreach (int slot in retired) updated[slot] = new(null, null, null, null, true, null);
            preset = new(preset.Grid with { Cells = preset.Grid.Cells.Where(c => !retired.Contains(c.Slot)).ToArray() }, updated);
        }
        var old=preset.Grid.Cells.Where(c=>c.Slot<preset.Cells.Length&&LegacyGpuTarget(preset.Cells[c.Slot].Target)).ToArray();
        if(old.Length==0)return preset;
        var keeper=old.OrderByDescending(c=>c.Width*c.Height).First();
        int x=old.Min(c=>c.X),y=old.Min(c=>c.Y),right=old.Max(c=>c.X+c.Width),bottom=old.Max(c=>c.Y+c.Height);
        var remaining=preset.Grid with{Cells=preset.Grid.Cells.Where(c=>!old.Contains(c)).ToArray()};
        var combined=new MonitorGridCell(keeper.Slot,x,y,right-x,bottom-y);
        if(!remaining.Fits(combined,keeper.Slot))combined=keeper with{LargeGraph=false};
        var cells=preset.Cells.ToArray();
        foreach(var cell in old)cells[cell.Slot]=new(null,null,null,null,true,null);
        cells[keeper.Slot]=new("sensor:GpuStatus",null,null,null,true,SensorFactoryDefaults.ForMetric(MetricKind.GpuStatus));
        return new(remaining with{Cells=[..remaining.Cells,combined]},cells);
    }
    private void MigrateGpuStatus()
    {
        var current=CapturePreset();var upgraded=UpgradePreset(current);
        bool changed=!ReferenceEquals(current,upgraded);
        foreach(string key in savedPresets.Keys.ToArray()){var old=savedPresets[key];savedPresets[key]=UpgradePreset(old);changed|=!ReferenceEquals(old,savedPresets[key]);}
        if(!changed)return;
        RestorePreset(upgraded);savedPresets[selectedPreset]=upgraded;
        AtomicJson.Write(PresetsPath,new PresetFile(selectedPreset,savedPresets,buttonAppearances));
    }
    private SavedPreset FactoryPreset(string name)
    {
        if(name=="All" || (name=="CPU" && ViewKey=="full"))
        {
            var captured=name=="CPU"?CurrentMonitorDefaults.SecondFull:CurrentMonitorDefaults.For(ViewKey);var fullCells=captured.Cells;return new(captured.Grid,Enumerable.Range(0,fullCells.Max(c=>c.Index)+1).Select(i=>fullCells.FirstOrDefault(c=>c.Index==i) is {} c?new PresetCell(c.Target,null,null,null,true,c.Presentation):new PresetCell(null,null,null,null,true,null)).ToArray());
        }
        return new SavedPreset(new MonitorGridLayout(GridColumns, 12, []), []);
    }

    // Older releases filled additional layouts the first time they were opened.
    // Compare placement and all saved properties before discarding such a layout.
    private void RemoveGeneratedPresets()
    {
        bool changed = false;
        foreach (string name in PresetNames.Skip(1))
        {
            if (!savedPresets.TryGetValue(name, out var saved)) continue;
            var generated = LegacyGeneratedPreset(name);
            if (!MatchesGenerated(saved, generated)) continue;
            if (name == selectedPreset)
            {
                if (!MatchesGenerated(CapturePreset(), generated)) continue;
                RestorePreset(FactoryPreset(name));
            }
            savedPresets.Remove(name);
            changed = true;
        }
        if (changed) AtomicJson.Write(PresetsPath, new PresetFile(selectedPreset, savedPresets,buttonAppearances));
    }

    private static bool MatchesGenerated(SavedPreset saved, SavedPreset generated)
    {
        if (saved.Grid.Columns != generated.Grid.Columns || saved.Grid.Rows != generated.Grid.Rows ||
            !saved.Grid.Cells.SequenceEqual(generated.Grid.Cells) || saved.Cells.Length < generated.Cells.Length)
            return false;

        var empty = new PresetCell(null, null, null, null, true, null);
        for (int i = 0; i < saved.Cells.Length; i++)
        {
            var expected = i < generated.Cells.Length ? generated.Cells[i] : empty;
            if (JsonSerializer.Serialize(saved.Cells[i]) != JsonSerializer.Serialize(expected))
                return false;
        }
        return true;
    }

    private SavedPreset LegacyGeneratedPreset(string name)
    {
        if(name=="GPU")
        {
            var metrics=SelectableMetrics.Where(k=>MetricGroup(k)=="GPU"&&k!=MetricKind.GpuStatus).ToArray();
            int w=GridColumns/3;int rowHeight=12/(int)Math.Ceiling(metrics.Length/2d);
            var tiles=metrics.Select((k,i)=>new MonitorGridCell(i,i%2*w,i/2*rowHeight,w,rowHeight)).Append(new(metrics.Length,w*2,0,GridColumns-w*2,12)).ToArray();
            var data=metrics.Append(MetricKind.GpuStatus).Select(k=>new PresetCell("sensor:"+k,null,null,null,true,SensorFactoryDefaults.ForView(ViewKey,k) with{Mode="Value"})).ToArray();
            return new(new(GridColumns,12,tiles),data);
        }
        var kinds=SelectableMetrics.Where(k=>MetricGroup(k)==name).ToArray();
        int across=3,rows=(int)Math.Ceiling(kinds.Length/(double)across),width=GridColumns/across,height=12/rows;
        var grid=new MonitorGridLayout(GridColumns,12,Enumerable.Range(0,across*rows).Select(i=>new MonitorGridCell(i,i%across*width,i/across*height,width,height,false)).ToArray());
        var cells=Enumerable.Range(0,across*rows).Select(i=>i<kinds.Length?new PresetCell("sensor:"+kinds[i],null,null,null,true,SensorFactoryDefaults.ForView(ViewKey,kinds[i]) with{Mode="Value"}):new PresetCell(null,null,null,null,true,null)).ToArray();
        return new(grid,cells);
    }
    private void RestorePreset(SavedPreset preset)
    {
        preset=UpgradePreset(preset);
        foreach(var slot in Slots)slot.SetContent(null);
        for(int i=0;i<Math.Min(Slots.Count,preset.Cells.Length);i++){var cell=preset.Cells[i];Slots[i].SetContent(cell.Target,cell.Name,cell.Appearance,cell.Icon);Slots[i].IsActive=cell.Active;}
        SensorCellPreferences.ApplyPlacement(Slots.Select((s,i)=>(s,i)).ToDictionary(p=>CellLocation(p.s),p=>p.i<preset.Cells.Length?preset.Cells[p.i].Sensor:null));
        ApplyGridLayout(preset.Grid);UpdateSensorActivity();RefreshValues();SaveSlots();
    }
    private void ApplyFirstLayout()
    {
        string first = PresetNames[0];
        if (selectedPreset == first) return;
        var original = savedPresets.GetValueOrDefault(first) ?? FactoryPreset(first);
        var previous = CapturePreset();
        var updated = new Dictionary<string, SavedPreset>(savedPresets) { [selectedPreset] = original };
        try
        {
            RestorePreset(original);
            AtomicJson.Write(PresetsPath, new PresetFile(selectedPreset, updated,buttonAppearances));
            savedPresets[selectedPreset] = original;
        }
        catch
        {
            RestorePreset(previous);
            throw;
        }
    }

    internal void SwitchPreset(string name)
    {
        if(!PresetNames.Contains(name)||name==selectedPreset)return;
        var previous=CapturePreset();savedPresets[selectedPreset]=previous;
        var next=savedPresets.GetValueOrDefault(name)??FactoryPreset(name);
        try{RestorePreset(next);}catch{RestorePreset(previous);throw;}
        selectedPreset=name;savedPresets[name]=next;
        AtomicJson.Write(PresetsPath,new PresetFile(selectedPreset,savedPresets,buttonAppearances));
        RefreshPresetButtons();
    }
    private void BuildPresetButtons()
    {
        presetButtons.Children.Clear();
        foreach(string name in PresetNames)
        {
            var appearance=buttonAppearances.GetValueOrDefault(name);
            string caption=appearance?.Name??(Array.IndexOf(PresetNames,name)+1).ToString();
            var button=new Button{Tag="NoWindowDrag",Height=48,Margin=new Thickness(2,0,2,0),Style=HeaderSelectionStyle.Create(fillContent:true,darkSelection:true),ToolTip=caption};
            button.Content=PresetButtonContent(caption,appearance);
            System.Windows.Automation.AutomationProperties.SetName(button,caption);
            var edit=UiLanguage.Menu(new MenuItem{},"UiEdit");
            edit.SetResourceReference(StyleProperty,"MiniMenuItemStyle");
            edit.Click+=(_,_)=>CreatePresetButtonEditor(name).ShowDialog();
            button.ContextMenu=new ContextMenu();
            button.ContextMenu.SetResourceReference(StyleProperty,"MiniContextMenuStyle");
            button.ContextMenu.Items.Add(edit);
            button.Click+=(_,e)=>{e.Handled=true;SwitchPreset(name);};presetButtons.Children.Add(button);
        }
        RefreshPresetButtons();
    }

    private static Grid PresetButtonContent(string caption,ButtonAppearance? appearance)
    {
        var content=new Grid{IsHitTestVisible=false};
        content.ColumnDefinitions.Add(new(){Width=GridLength.Auto});content.ColumnDefinitions.Add(new());
        var face=new PresetFace();Grid.SetColumnSpan(face,2);content.Children.Add(face);
        face.SetBinding(VisibilityProperty,new System.Windows.Data.Binding{Path=new PropertyPath("(0)",Selector.IsSelectedProperty),RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(Button),1),Converter=new BooleanToVisibilityConverter()});
        string mode=appearance?.Mode??(appearance?.Icon==null?"Text":"IconText");
        bool iconOnly=mode=="Icon";
        if(mode!="Text" && IconBitmap.Load(appearance?.Icon,96) is {} bitmap){
            double side=iconOnly?44:40;
            if(!iconOnly){content.ColumnDefinitions[0].Width=new GridLength(.75,GridUnitType.Star);content.ColumnDefinitions[0].MaxWidth=side+8;}
            var image=new AdaptiveIconImage{SkinIcon=true,Source=bitmap,Stretch=Stretch.Uniform,Width=iconOnly?side:double.NaN,MaxWidth=side,Height=side,Margin=new Thickness(4,0,4,0)};
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            EcoEffects.SetEffect(image,QuickLaunchBar.TopBarIconShadow);
            if(iconOnly)Grid.SetColumnSpan(image,2);content.Children.Add(image);
        }else iconOnly=false;
        if(!iconOnly){
            var text=new OpticallyCenteredText{Text=caption,Margin=new Thickness(3,0,3,0),TextFontFamily=FontEditor.Family(appearance?.Family??"Segoe UI Semibold"),TextFontSize=appearance?.Size??14,TextFontWeight=appearance?.Bold==true?FontWeights.Bold:FontWeights.Normal,TextFontStyle=appearance?.Italic==true?FontStyles.Italic:FontStyles.Normal,Ellipsis=true};
            text.SetResourceReference(OpticallyCenteredText.TextBrushProperty,"PanelTextBrush");content.Children.Add(text);Grid.SetColumn(text,1);
        }
        return content;
    }

    private sealed class PresetFace:FrameworkElement
    {
        private static readonly SolidColorBrush Plain=new(Color.FromRgb(22,23,24));
        private static readonly SolidColorBrush SelectionHighlight=new(Color.FromArgb(14,255,255,255));
        internal PresetFace()=>CommonMetal.SetSurface(this,true);
        protected override void OnRender(DrawingContext dc)
        {
            if(ActualWidth<1 || ActualHeight<1)return;
            var shape=new RectangleGeometry(new Rect(RenderSize),6,6);
            if(CommonMetal.NoSkin)dc.DrawGeometry(Plain,null,shape);
            else if(!CatalogRailFace.TryDrawPresetSurface(dc,shape))LightMetalBevel.Draw(dc,shape,this,RailGeometry.EdgeWidth,completeFace:true,luminance:CatalogRailFace.RestingLuminance);
            dc.DrawGeometry(SelectionHighlight,null,shape);
        }
    }
    private SettingsWindow CreatePresetButtonEditor(string name)
    {
        var defaults=new ButtonAppearance(null,null);
        var current=buttonAppearances.GetValueOrDefault(name)??defaults;
        string? icon=current.Icon;
        string fallback=(Array.IndexOf(PresetNames,name)+1).ToString();
        var dialog=AppearanceEditorUi.Window(UiLanguage.Caption("Edit"),Window.GetWindow(this),490);
        dialog.Width=740;
        var root=new DockPanel{Margin=new Thickness(12)};dialog.Content=root;
        var footer=new DockPanel{LastChildFill=false,Margin=new Thickness(0,12,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var left=new StackPanel{Margin=new Thickness(4,0,10,0)};var right=new StackPanel{Margin=new Thickness(10,0,4,0)};
        root.Children.Add(MacroUi.Scroll(AppearanceEditorUi.Columns(left,right)));
        var field=new TextBox{Name="PresetName",Text=current.Name??fallback};
        EditorUi.Field(left,"Name",field);
        var button=(Button)presetButtons.Children[Array.IndexOf(PresetNames,name)];
        var originalContent=button.Content;
        bool saved=false;
        dialog.Closed+=(_,_)=>{if(!saved)button.Content=originalContent;};
        var mode=AppearanceEditorUi.Presentation(current.Mode??(icon==null?"Text":"IconText"));mode.Name="PresetMode";EditorUi.Field(left,"Show on tab",mode);
        var icons=new WrapPanel();left.Children.Add(icons);
        var size=new ComboBox{Name="PresetTextSize",ItemsSource=new double[]{10,12,14,16,18,20,22,24,28,32,36},SelectedItem=current.Size};
        EditorUi.Field(right,"Text size",size);
        var font=new FontEditor(right,current.Family,current.Bold,current.Italic,0,includeEffect:false);
        ButtonAppearance Draft()=>new(string.IsNullOrWhiteSpace(field.Text)||field.Text.Trim()==fallback?null:field.Text.Trim(),icon,font.SelectedFamily,size.SelectedItem is double n?n:defaults.Size,font.Bold,font.Italic,AppearanceEditorUi.Selected(mode)==(icon==null?"Text":"IconText")?null:AppearanceEditorUi.Selected(mode));
        void Preview(){var draft=Draft();button.Content=PresetButtonContent(draft.Name??fallback,draft);}
        void Choose(string? path){if(path!=null){if(icon==null && AppearanceEditorUi.Selected(mode)=="Text")mode.SelectedValue="IconText";icon=path;Preview();}}
        icons.Children.Add(MacroUi.Button("Choose file…",(_,_)=>Choose(DefaultIconCatalog.ChooseImage(dialog))));
        icons.Children.Add(MacroUi.Button("Built-in icons…",(_,_)=>Choose(BuiltInIconGallery.Choose(dialog))));
        icons.Children.Add(MacroUi.Button("Remove",(_,_)=>{icon=null;mode.SelectedValue="Text";Preview();}));
        var hint=AppearanceEditorUi.Help(left,"");mode.SelectionChanged+=(_,_)=>{hint.Text="";Preview();};
        field.TextChanged+=(_,_)=>Preview();size.SelectionChanged+=(_,_)=>Preview();font.Changed+=Preview;
        footer.Children.Add(MacroUi.Button("Default",(_,_)=>{
            field.Text=fallback;icon=null;mode.SelectedValue="Text";size.SelectedItem=defaults.Size;font.Reset(defaults.Family,false,false,0);Preview();
        }));
        var actions=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(actions,Dock.Right);footer.Children.Add(actions);
        actions.Children.Add(MacroUi.Button("Cancel",(_,_)=>dialog.Close()));
        actions.Children.Add(MacroUi.Button("Save",(_,_)=>{
            var updated=new Dictionary<string,ButtonAppearance>(buttonAppearances);
            if(AppearanceEditorUi.Selected(mode)!="Text" && IconBitmap.Load(icon,64)==null){hint.Text=UiLanguage.Caption("Choose file…");return;}
            var draft=Draft();if(draft==defaults)updated.Remove(name);else updated[name]=draft;
            AtomicJson.Write(PresetsPath,new PresetFile(selectedPreset,savedPresets,updated));
            buttonAppearances=updated;saved=true;BuildPresetButtons();dialog.Close();
        }));
        AppearanceEditorUi.Frame(dialog);return dialog;
    }
    private void RefreshPresetButtons()
    {
        for(int i=0;i<PresetNames.Length;i++){
            var button=(Button)presetButtons.Children[i];bool active=PresetNames[i]==selectedPreset;
            Selector.SetIsSelected(button,active);
            System.Windows.Automation.AutomationProperties.SetItemStatus(button,active?"Selected":"Not selected");
        }
    }
}
