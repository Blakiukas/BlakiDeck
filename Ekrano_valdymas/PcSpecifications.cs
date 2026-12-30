using System.Globalization;
using System.Management;
using Microsoft.Win32;

namespace Ekrano_valdymas;

internal sealed record PcSpecificationDevice(string Name,string Text,string HardwareKind="",string HardwareName="",bool IsMemory=false,string MemorySerial="",string Category="");
internal sealed record PcSpecificationSection(string Title,string Text)
{
    internal PcSpecificationDevice[] Devices => (Title is "System" or "Board & BIOS" ? [Text] : Text.Split([Environment.NewLine+Environment.NewLine],StringSplitOptions.RemoveEmptyEntries))
        .Select((text,index)=>
        {
            var lines=text.Split(Environment.NewLine);
            string Field(string label)=>lines.FirstOrDefault(l=>l.StartsWith(label+": "))?[(label.Length+2)..]??"";
            string name=Title switch {"Memory"=>Field("Part")+" · "+Field("Capacity")+" · module "+(index+1),"Board & BIOS"=>Field("Board"),"System"=>Field("Windows"),_=>""};
            if(string.IsNullOrWhiteSpace(name))name=lines[0].Contains(": ")?lines[0][(lines[0].IndexOf(": ")+2)..]:lines[0];
            if(Title=="Audio" && Field("Brand / driver family")=="iFi (AMR)")name="iFi · "+name;
            return new PcSpecificationDevice(name,text,Title=="CPU"?"Cpu":Title=="Graphics"?"Gpu":"",name,Title=="Memory",Title=="Memory"?Field("Serial"):"",Title);
        }).ToArray();
}

internal static partial class PcSpecifications
{
    internal static Task<PcSpecificationSection[]> ReadAsync()=>Task.Run(()=>Read().SelectMany(section=>section.Title=="Graphics"?SplitGraphics(section):[section]).ToArray());
    private static string Value(object? value)=>value switch
    {
        null=>"Not reported",
        string s when string.IsNullOrWhiteSpace(s)=>"Not reported",
        Array a=>string.Join(", ",a.Cast<object>()),
        _=>Convert.ToString(value,CultureInfo.InvariantCulture)?.Trim()??"Not reported"
    };
    private static string Bytes(object? value)=>ulong.TryParse(Value(value),out var n)&&n>0
        ?n>=1099511627776UL?$"{n/1099511627776d:0.##} TB":$"{n/1073741824d:0.##} GB":"Not reported";
    private static string Frequency(object? value)=>uint.TryParse(Value(value),out var n)&&n>0?$"{n} MHz":"Not reported";
    private static string YesNo(object? value)=>value is bool b?(b?"Yes":"No"):"Not reported";
    private static string Cache(object? value)=>ulong.TryParse(Value(value),out var n)&&n>0?(n>=1024?$"{n/1024d:0.##} MB":$"{n} KB"):"Not reported";
    private static string MemoryType(object? value)=>Value(value) switch{"26"=>"DDR4","34"=>"DDR5","24"=>"DDR3","30"=>"LPDDR4","35"=>"LPDDR5",_=>"Not reported"};
    private static string Date(object? value){try{return ManagementDateTimeConverter.ToDateTime(Value(value)).ToString("yyyy-MM-dd");}catch{return "Not reported";}}
    private static string ReadRows(string query,(string Property,string Label,Func<object?,string>? Format)[] fields,string scope=@"root\cimv2")
    {
        try
        {
            using var search=new ManagementObjectSearcher(scope,query);
            search.Options.Timeout=TimeSpan.FromSeconds(4);
            using var objects=search.Get();var devices=new List<string>();
            foreach(ManagementObject item in objects)
            using(item)
            {
                devices.Add(string.Join(Environment.NewLine,fields.Select(f=>
                {
                    object? value=null;try{value=item[f.Property];}catch{}
                    return f.Label+": "+(f.Format??Value)(value);
                })));
            }
            return devices.Count==0?"No devices reported by Windows.":string.Join(Environment.NewLine+Environment.NewLine,devices);
        }
        catch{return "Windows could not provide this information.";}
    }
    private static string GpuMemory(object? name)
    {
        // AdapterRAM is only 32-bit and truncates modern GPU capacities. Use the
        // driver's 64-bit dedicated-memory property instead; never guess 4 GB.
        try
        {
            using var root=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach(string sub in root?.GetSubKeyNames()??[])
            {
                using var key=root!.OpenSubKey(sub);
                if(!string.Equals(Value(key?.GetValue("DriverDesc")),Value(name),StringComparison.OrdinalIgnoreCase))continue;
                if(key?.GetValue("HardwareInformation.qwMemorySize") is long bytes&&bytes>0)return Bytes(bytes);
                if(key?.GetValue("HardwareInformation.qwMemorySize") is byte[] raw&&raw.Length==8)return Bytes(BitConverter.ToUInt64(raw));
            }
        }
        catch{}
        return "Not reported (shared memory is not counted as dedicated VRAM)";
    }
    private static PcSpecificationSection[] Read()=>
    [
        new("System",ReadRows("SELECT Manufacturer,Model,SystemType,TotalPhysicalMemory FROM Win32_ComputerSystem",
            [("Manufacturer","Manufacturer",null),("Model","Model",null),("SystemType","Architecture",null),("TotalPhysicalMemory","RAM available to Windows",Bytes)])+Environment.NewLine+Environment.NewLine+
            ReadRows("SELECT Caption,Version,BuildNumber,OSArchitecture,LastBootUpTime FROM Win32_OperatingSystem",
            [("Caption","Windows",null),("Version","Version",null),("BuildNumber","Build",null),("OSArchitecture","OS architecture",null),("LastBootUpTime","Last boot",v=>{try{return ManagementDateTimeConverter.ToDateTime(Value(v)).ToString("yyyy-MM-dd HH:mm:ss");}catch{return "Not reported";}})])+Environment.NewLine+"Power plan: "+SystemMonitorWidget.PowerPlanName()),
        new("CPU",ReadRows("SELECT Name,Manufacturer,SocketDesignation,NumberOfCores,NumberOfEnabledCore,NumberOfLogicalProcessors,MaxClockSpeed,L2CacheSize,L3CacheSize,AddressWidth,VirtualizationFirmwareEnabled FROM Win32_Processor",
            [("Name","Processor",null),("Manufacturer","Manufacturer",null),("SocketDesignation","Socket",null),("NumberOfCores","Cores",null),("NumberOfEnabledCore","Enabled cores",null),("NumberOfLogicalProcessors","Logical processors",null),("MaxClockSpeed","Windows-reported maximum clock",Frequency),("L2CacheSize","L2 cache",Cache),("L3CacheSize","L3 cache",Cache),("AddressWidth","Address width (bits)",null),("VirtualizationFirmwareEnabled","Firmware virtualization enabled",YesNo)])),
        new("Memory",ReadRows("SELECT DeviceLocator,BankLabel,Manufacturer,PartNumber,SerialNumber,Capacity,SMBIOSMemoryType,Speed,ConfiguredClockSpeed,DataWidth,ConfiguredVoltage FROM Win32_PhysicalMemory",
            [("DeviceLocator","Slot",null),("BankLabel","Bank",null),("Manufacturer","Manufacturer",null),("PartNumber","Part",null),("SerialNumber","Serial",null),("Capacity","Capacity",Bytes),("SMBIOSMemoryType","Type",MemoryType),("Speed","Reported speed (MT/s)",null),("ConfiguredClockSpeed","Configured speed (MT/s)",null),("DataWidth","Data width (bits)",null),("ConfiguredVoltage","Voltage (firmware reported, not measured)",v=>uint.TryParse(Value(v),out var n)&&n>0?$"{n/1000d:0.###} V":"Not reported")])),
        new("Graphics",ReadRows("SELECT Name,PNPDeviceID,VideoProcessor,AdapterCompatibility,DriverVersion,DriverDate,CurrentHorizontalResolution,CurrentVerticalResolution,CurrentRefreshRate FROM Win32_VideoController",
            [("Name","Graphics adapter",null),("PNPDeviceID","Device ID",null),("VideoProcessor","Processor",null),("AdapterCompatibility","Manufacturer",null),("Name","Dedicated VRAM (driver reported)",GpuMemory),("DriverVersion","Driver",null),("DriverDate","Driver date",Date),("CurrentHorizontalResolution","Reported display width (px)",null),("CurrentVerticalResolution","Reported display height (px)",null),("CurrentRefreshRate","Reported refresh rate (Hz)",null)])),
        new("Storage",ReadStorage()),
        new("Board & BIOS",ReadRows("SELECT Manufacturer,Product,Version FROM Win32_BaseBoard",
            [("Manufacturer","Manufacturer",null),("Product","Board",null),("Version","Revision",null)])+Environment.NewLine+Environment.NewLine+
            ReadRows("SELECT Manufacturer,SMBIOSBIOSVersion,ReleaseDate,SMBIOSMajorVersion,SMBIOSMinorVersion FROM Win32_BIOS",
            [("Manufacturer","BIOS vendor",null),("SMBIOSBIOSVersion","BIOS version",null),("ReleaseDate","Release date",Date),("SMBIOSMajorVersion","SMBIOS major version",null),("SMBIOSMinorVersion","SMBIOS minor version",null)])),
        new("Displays",ReadDisplays()),
        new("Network",ReadNetwork()),
        new("Audio",ReadAudio())
    ];

    private static string MonitorText(object? value)=>value is ushort[] chars&&chars.Any(c=>c!=0)?new string(chars.Where(c=>c!=0).Select(c=>(char)c).ToArray()):"Not reported";

    private static string ReadDisplays()
    {
        // Match EDID metadata by device identity, never by friendly name (two
        // identical models may have different active modes).
        static string Key(string path)
        {
            string result=path.Replace(@"\\?\","").Replace('#','\\');int suffix=result.IndexOf(@"\{");
            if(suffix>=0)result=result[..suffix];
            if(result.EndsWith("_0",StringComparison.Ordinal))result=result[..^2];
            return result;
        }
        var metadata=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var search=new ManagementObjectSearcher(@"root\wmi","SELECT InstanceName,ManufacturerName,WeekOfManufacture,YearOfManufacture FROM WmiMonitorID WHERE Active=True");search.Options.Timeout=TimeSpan.FromSeconds(4);
            using var objects=search.Get();foreach(ManagementObject item in objects)using(item)
                metadata[Key(Value(item["InstanceName"]))]=string.Join(Environment.NewLine,"Manufacturer ID: "+MonitorText(item["ManufacturerName"]),"Manufacture week: "+Value(item["WeekOfManufacture"]),"Manufacture year: "+Value(item["YearOfManufacture"]));
        }
        catch { }
        var blocks=new List<string>();
        foreach(var display in MonitorRefreshRate.ReadActiveDisplays())
        {
            var screen=System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s=>s.DeviceName.Equals(display.Device,StringComparison.OrdinalIgnoreCase));
            string hz=display.Denominator>0&&display.Numerator>0?$"{display.Numerator/(double)display.Denominator:0.##} Hz":"Not reported";
            string resolution=display.Width>0&&display.Height>0?$"{display.Width} × {display.Height} px":"Not reported";
            var lines=new List<string>{"Monitor: "+display.Name,"Active signal resolution: "+resolution,"Refresh rate: "+hz,"Windows display: "+display.Device};
            if(screen!=null){lines.Add($"Desktop bounds (Windows coordinates): {screen.Bounds.Width} × {screen.Bounds.Height} px");lines.Add("Primary display: "+(screen.Primary?"Yes":"No"));}
            lines.Add("Rotation: "+(display.Rotation switch{1=>"0°",2=>"90°",3=>"180°",4=>"270°",_=>"Not reported"}));
            if(metadata.TryGetValue(Key(display.Path),out string? detail))lines.Add(detail);
            blocks.Add(string.Join(Environment.NewLine,lines));
        }
        return blocks.Count>0?string.Join(Environment.NewLine+Environment.NewLine,blocks):"Active monitor modes could not be read from Windows.";
    }

    private static string ReadAudio()
    {
        var devices=new List<string>();
        try
        {
            using var enumerator=new NAudio.CoreAudioApi.MMDeviceEnumerator();
            var defaults=new Dictionary<string,List<string>>(StringComparer.Ordinal);
            foreach(var flow in new[]{NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.DataFlow.Capture})
                foreach(var role in new[]{NAudio.CoreAudioApi.Role.Console,NAudio.CoreAudioApi.Role.Multimedia,NAudio.CoreAudioApi.Role.Communications})
                    try{using var endpoint=enumerator.GetDefaultAudioEndpoint(flow,role);if(!defaults.TryGetValue(endpoint.ID,out var roles))defaults[endpoint.ID]=roles=[];roles.Add(role switch {NAudio.CoreAudioApi.Role.Console=>"System",NAudio.CoreAudioApi.Role.Multimedia=>"Media",_=>"Communications"});}catch{}
            foreach(var device in enumerator.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.All,NAudio.CoreAudioApi.DeviceState.Active))
            using(device)
            {
                string text="Audio endpoint: "+device.FriendlyName+Environment.NewLine+"Direction: "+(device.DataFlow==NAudio.CoreAudioApi.DataFlow.Render?"Playback":"Recording");
                text+=Environment.NewLine+"Device name: "+device.DeviceFriendlyName;
                if(device.DeviceFriendlyName.Equals("AMR HD+ USB Audio",StringComparison.OrdinalIgnoreCase))text+=Environment.NewLine+"Brand / driver family: iFi (AMR)";
                text+=Environment.NewLine+"Default role: "+(defaults.TryGetValue(device.ID,out var roles)?string.Join(" / ",roles):"Not a default endpoint");
                try { using var client=device.CreateAudioClient();var f=client.MixFormat;text+=$"\nShared-mode sample rate: {f.SampleRate} Hz\nChannels: {f.Channels}\nShared-mode format: {f.BitsPerSample} bit · {f.Encoding}"; } catch { }
                devices.Add(text.Replace("\r\n","\n").Replace("\n",Environment.NewLine));
            }
        }
        catch { }
        return devices.Count>0?string.Join(Environment.NewLine+Environment.NewLine,devices):ReadRows("SELECT Name,Manufacturer FROM Win32_SoundDevice",[("Name","Audio device",null),("Manufacturer","Manufacturer",null)]);
    }

    internal static HardwareReading[] LiveReadings(PcSpecificationDevice device)
    {
        if(device.HardwareKind.Length==0)return [];
        static string Normalize(string name)
        {
            name=System.Text.RegularExpressions.Regex.Replace(name,@"\b\d+-Core Processor\b","",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            name=name.Replace("(TM)","",StringComparison.OrdinalIgnoreCase).Replace("(R)","",StringComparison.OrdinalIgnoreCase);
            return new string(name.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        }
        var matches=HardwareTelemetry.Readings.Where(r=>r.HardwareKind.StartsWith(device.HardwareKind,StringComparison.OrdinalIgnoreCase)&&Normalize(r.Device)==Normalize(device.HardwareName)).ToArray();
        // Never mix identically named adapters in different hardware slots.
        if(matches.Select(r=>string.Join("/",r.Id.Split('/').Take(3))).Distinct().Count()>1)return [];
        return matches.Where(r=>r.Unit is "MHz" or "W" or "°C" or "%" or "MB" or "RPM" or "V")
            .OrderBy(r=>r.Unit switch {"MHz"=>0,"W"=>1,"°C"=>2,"%"=>3,_=>4}).ThenBy(r=>r.Name).ToArray();
    }
}
