using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;

namespace Ekrano_valdymas;

internal static partial class PcSpecifications
{
    private static PcSpecificationSection[] SplitGraphics(PcSpecificationSection section)
    {
        var blocks=Blocks(section.Text);
        bool Usb(string block)=>Field(block,"Device ID").StartsWith(@"USB\",StringComparison.OrdinalIgnoreCase);
        var result=new List<PcSpecificationSection>();
        var gpu=blocks.Where(b=>!Usb(b)).ToArray();
        if(gpu.Length>0)result.Add(new("Graphics",string.Join(Environment.NewLine+Environment.NewLine,gpu)));
        var usb=blocks.Where(Usb).Select(b=>string.Join(Environment.NewLine,b.Split(Environment.NewLine).Where(l=>!l.StartsWith("Dedicated VRAM")&&!l.StartsWith("Processor: ")))).ToArray();
        if(usb.Length>0)result.Add(new("USB display adapters",string.Join(Environment.NewLine+Environment.NewLine,usb)));
        return result.ToArray();
    }
    private static string[] Blocks(string text)=>text.Split([Environment.NewLine+Environment.NewLine],StringSplitOptions.RemoveEmptyEntries);
    private static string Field(string block,string label)=>block.Split(Environment.NewLine).FirstOrDefault(l=>l.StartsWith(label+": ",StringComparison.Ordinal))?[(label.Length+2)..]??"";
    private static string ReadStorage()
    {
        string physical=ReadRows("SELECT Index,Model,SerialNumber,Size,InterfaceType,MediaType,FirmwareRevision,Partitions,BytesPerSector FROM Win32_DiskDrive",
            [("Model","Drive",null),("Index","Windows disk number",null),("SerialNumber","Serial",null),("Size","Capacity",Bytes),("InterfaceType","Windows-reported interface",null),("MediaType","Media",null),("FirmwareRevision","Firmware",null),("Partitions","Partitions",null),("BytesPerSector","Bytes per sector",null)]);
        string modern=ReadRows("SELECT Number,BusType,PartitionStyle,HealthStatus,LogicalSectorSize,PhysicalSectorSize,IsBoot,IsSystem,IsReadOnly,IsOffline FROM MSFT_Disk",
            [("Number","Windows disk number",null),("BusType","Storage bus",v=>Value(v) switch{"1"=>"SCSI","3"=>"ATA","7"=>"USB","8"=>"RAID","10"=>"SAS","11"=>"SATA","14"=>"Virtual","15"=>"File backed virtual","16"=>"Storage Spaces","17"=>"NVMe",_=>"Not reported / other"}),
            ("PartitionStyle","Partition style",v=>Value(v) switch{"1"=>"MBR","2"=>"GPT","0"=>"RAW",_=>"Not reported"}),
            ("HealthStatus","Windows health",v=>Value(v) switch{"0"=>"Healthy","1"=>"Warning","2"=>"Unhealthy",_=>"Unknown"}),
            ("LogicalSectorSize","Logical sector (bytes)",null),("PhysicalSectorSize","Physical sector (bytes)",null),
            ("IsBoot","Windows boot volume on disk",YesNo),("IsSystem","System partition on disk",YesNo),("IsReadOnly","Read-only",YesNo),("IsOffline","Offline",YesNo)],@"root\Microsoft\Windows\Storage");
        var result=new List<string>();
        foreach(string block in Blocks(physical))
        {
            string id=Field(block,"Windows disk number");
            var matches=Blocks(modern).Where(b=>id.Length>0 && uint.TryParse(id,out _) && Field(b,"Windows disk number")==id).ToArray();
            result.Add(block+Environment.NewLine+(matches.Length==1?string.Join(Environment.NewLine,matches[0].Split(Environment.NewLine).Skip(1)):"Storage provider details: Not available"));
        }
        try
        {
            using var query=new ManagementObjectSearcher("SELECT DeviceID,VolumeName,FileSystem,Size,FreeSpace FROM Win32_LogicalDisk WHERE DriveType=3");query.Options.Timeout=TimeSpan.FromSeconds(4);
            using var volumes=query.Get();
            foreach(ManagementObject volume in volumes)using(volume)
            {
                ulong.TryParse(Value(volume["Size"]),out ulong size);ulong.TryParse(Value(volume["FreeSpace"]),out ulong free);
                bool valid=size>0 && free<=size && volume["FreeSpace"]!=null;
                result.Add(string.Join(Environment.NewLine,"Volume: "+Value(volume["DeviceID"]),"Label: "+Value(volume["VolumeName"]),"File system: "+Value(volume["FileSystem"]),
                    "Capacity: "+Bytes(volume["Size"]),"Free: "+(valid&&free==0?"0 GB":Bytes(volume["FreeSpace"])),"Used: "+(valid?(size==free?"0 GB":Bytes(size-free)):"Not reported"),
                    "Used (%): "+(valid?(100d*(size-free)/size).ToString("0.0",CultureInfo.InvariantCulture):"Not reported")));
            }
        }
        catch{result.Add("Volumes: Windows could not provide volume information.");}
        return string.Join(Environment.NewLine+Environment.NewLine,result);
    }
    private static string ReadNetwork()
    {
        string raw=ReadRows("SELECT Name,Manufacturer,GUID,NetConnectionID,NetEnabled,Speed FROM Win32_NetworkAdapter WHERE PhysicalAdapter=True",
            [("Name","Network adapter",null),("Manufacturer","Manufacturer",null),("GUID","Adapter ID",null),("NetConnectionID","Connection",null),("NetEnabled","Enabled",YesNo),("Speed","Reported link rate",v=>ulong.TryParse(Value(v),out var n)&&n>0&&n<long.MaxValue?$"{n/1000000d:0.##} Mbit/s":"Not connected / not reported")]);
        NetworkInterface[] adapters;try{adapters=NetworkInterface.GetAllNetworkInterfaces();}catch{return raw;}
        return string.Join(Environment.NewLine+Environment.NewLine,Blocks(raw).Select(block=>
        {
            if(!Guid.TryParse(Field(block,"Adapter ID"),out var id))return block;
            var matches=adapters.Where(a=>Guid.TryParse(a.Id,out var aid)&&aid==id).ToArray();if(matches.Length!=1)return block;
            var adapter=matches[0];var lines=new List<string>{block,"Link status: "+adapter.OperationalStatus,"Adapter type: "+adapter.NetworkInterfaceType};
            try
            {
                var properties=adapter.GetIPProperties();string Join(IEnumerable<string> values)=>string.Join(", ",values.DefaultIfEmpty("Not configured"));
                lines.Add("MAC address: "+string.Join(":",adapter.GetPhysicalAddress().GetAddressBytes().Select(b=>b.ToString("X2"))));
                lines.Add("IP addresses: "+Join(properties.UnicastAddresses.Select(a=>a.Address.ToString())));
                lines.Add("Gateways: "+Join(properties.GatewayAddresses.Select(a=>a.Address.ToString())));
                lines.Add("DNS servers: "+Join(properties.DnsAddresses.Select(a=>a.ToString())));
                var ipv4=properties.GetIPv4Properties();if(ipv4!=null){lines.Add("IPv4 MTU: "+ipv4.Mtu);lines.Add("DHCP enabled: "+(ipv4.IsDhcpEnabled?"Yes":"No"));}
            }
            catch{lines.Add("IP configuration: Not available");}
            return string.Join(Environment.NewLine,lines);
        }));
    }
}
