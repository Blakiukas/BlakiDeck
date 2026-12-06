using System.Globalization;
using System.IO;
using System.Xml.Linq;

namespace Ekrano_valdymas;

internal sealed record DiskReference(double? ReadMBps, double? WriteMBps, string Source)
{
    // Samsung MZ-V9P2T0B: manufacturer maximum sequential rates in decimal MB/s.
    // https://www.samsung.com/us/business/memory-storage/nvme-ssd/990-pro-pcie-4-0-nvme-ssd-2tb-sku-mz-v9p2t0b-am/
    internal static DiskReference? For(StorageInfo disk)
    {
        if (disk.Name.Trim().Equals("Samsung SSD 990 PRO 2TB", StringComparison.OrdinalIgnoreCase)
            && disk.Capacity is >= 2e12 and < 2.01e12)
            return new(7450e6 / 1048576, 6900e6 / 1048576, "Rated sequential");
        return Measurements.Value.GetValueOrDefault((disk.Id,disk.Name.Trim().ToUpperInvariant(),disk.Capacity));
    }
    private static readonly Lazy<Dictionary<(string,string,double),DiskReference>> Measurements = new(ReadAssessments);
    private static Dictionary<(string,string,double),DiskReference> ReadAssessments()
    {
        var result = new Dictionary<(string,string,double),DiskReference>();
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Performance","WinSAT","DataStore");
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder,"*Disk.Assessment*.xml").OrderDescending())
            {
                try
                {
                    var report=XDocument.Load(path);
                    var disk=report.Descendants("SystemDisk").SingleOrDefault();
                    if(disk?.Element("Model")?.Value is not {} model || disk.Element("DiskNum")?.Value is not {} number ||
                       !double.TryParse(disk.Element("Size")?.Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out var size))continue;
                    var assessed=report.Descendants("PerDiskData").SingleOrDefault()?.Element("Disk")?.Value;
                    if(!string.Equals(assessed,@"\\.\PhysicalDrive"+number,StringComparison.OrdinalIgnoreCase))continue;
                    var key=(number,model.Trim().ToUpperInvariant(),size);
                    result.TryGetValue(key,out var previous);
                    double? Speed(string kind) => report.Descendants("DiskMetrics").Elements("AvgThroughput")
                        .Where(e=>(string?)e.Attribute("kind")==kind && (string?)e.Attribute("units")=="MB/s")
                        .Select(e=>double.TryParse(e.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&n>0?(double?)n:null).FirstOrDefault();
                    result[key]=new(previous?.ReadMBps??Speed("Sequential Read"),previous?.WriteMBps??Speed("Sequential Write"),"WinSAT");
                }
                catch(Exception e) when(e is IOException or System.Xml.XmlException or InvalidOperationException or UnauthorizedAccessException){}
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return result;
    }
}
