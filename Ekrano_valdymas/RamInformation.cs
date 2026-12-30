using System.Globalization;
using System.Runtime.Intrinsics.X86;
using LibreHardwareMonitor.Hardware;

namespace Ekrano_valdymas;

internal sealed record RamSpdModule(string Serial,string Text);
internal sealed record RamInformationSnapshot(DateTime SampledAt, string Controller, string Profiles,RamSpdModule[]? Modules=null)
{
    internal string Text => $"Snapshot: {SampledAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n\n{Controller}\n\n{Profiles}";
    internal string TextFor(string serial)
    {
        var matches=Modules?.Where(m=>serial.Length==8 && m.Serial.Equals(serial,StringComparison.OrdinalIgnoreCase)).ToArray()??[];
        string profiles=matches.Length==1?"Stored SPD profiles for this module — not the active settings\n\n"+matches[0].Text+
            "\nSource: DIMM SPD via RAMSPDToolkit / LibreHardwareMonitor. Matched by serial number.":
            "Module mapping unavailable; showing all detected SPD devices.\n\n"+Profiles;
        return $"Snapshot: {SampledAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n\nShared memory controller\n{Controller}\n\n{profiles}";
    }
    internal static RamInformationSnapshot Unavailable(string reason) => new(DateTime.UtcNow,
        "Memory controller: N/A — " + reason, "SPD / EXPO / XMP: N/A — no snapshot acquired.");
}

// Invoked only by an explicit RAM request, on the helper's serial command loop.
// Register selectors are read-only; no memory configuration is written.
internal static class RamInformation
{
    internal static RamInformationSnapshot Read(Computer computer)
    {
        var lines = new List<string> { "Active memory controller settings" };
        var cpu = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        bool supported = false;
        if (X86Base.IsSupported)
        {
            var vendor = X86Base.CpuId(0, 0);
            uint id = (uint)X86Base.CpuId(1, 0).Eax;
            int family = (int)((id >> 8) & 15) + (int)((id >> 20) & 255);
            int model = (int)((id >> 4) & 15) | (int)((id >> 12) & 240);
            supported = vendor.Ebx == 0x68747541 && vendor.Edx == 0x69746e65 && vendor.Ecx == 0x444d4163
                && family == 0x1a && model is >= 0x40 and <= 0x4f;
        }
        if (!supported) lines.Add("Timings: N/A — this controller is not supported by the verified Granite Ridge DDR5 reader.");
        else
        {
            LibreHardwareMonitor.PawnIo.AmdFamily17? reader = null;
            using var pci=new Mutex(false,@"Global\Access_PCI");
            bool ownsPci=false;
            try
            {
                try { ownsPci=pci.WaitOne(1000); } catch(AbandonedMutexException) { ownsPci=true; }
                if(!ownsPci)throw new TimeoutException("PCI bus is busy");
                reader = new();
                int found = 0;
                // AM5 exposes two UMCs. Report each controller, never infer a DIMM/slot association.
                for (uint channel = 0; channel < 2; channel++)
                {
                    uint origin = channel << 20;
                    uint Read(uint address) => reader.ReadSmn(origin + address);
                    var enabled = Enumerable.Range(0, 4).Where(cs => (Read(0x50000 + (uint)cs * 4) & 1) != 0).ToArray();
                    if (enabled.Length == 0) continue;
                    uint state = Read(0x50d6c) & 7;
                    if (state > 3) { lines.Add($"UMC {channel}: N/A — unsupported memory P-state {state}."); continue; }
                    uint shift = state * 0x100;
                    uint config = Read(0x50200 + shift);
                    if (config == uint.MaxValue || (config & 65535) == 0) continue;
                    var values = new List<string>();
                    void Timing(string name, uint address, int bit, uint mask)
                    {
                        uint raw = Read(address + shift);
                        values.Add(name + ": " + (raw == uint.MaxValue ? "N/A" : ((raw >> bit) & mask).ToString(CultureInfo.InvariantCulture)));
                    }
                    Timing("tCL", 0x50204, 0, 63); Timing("tRCDRD", 0x50204, 16, 63);
                    Timing("tRCDWR", 0x50204, 24, 63); Timing("tRP", 0x50208, 16, 63);
                    Timing("tRAS", 0x50204, 8, 127); Timing("tRC", 0x50208, 0, 255);
                    Timing("tRRDS", 0x5020c, 0, 31); Timing("tRRDL", 0x5020c, 8, 31);
                    Timing("tRTP", 0x5020c, 24, 31); Timing("tFAW", 0x50210, 0, 255);
                    Timing("tCWL", 0x50214, 0, 63); Timing("tWTRS", 0x50214, 8, 31);
                    Timing("tWTRL", 0x50214, 16, 127); Timing("tWR", 0x50218, 0, 255);
                    Timing("tREFI", 0x50230, 0, 65535);
                    foreach (int cs in enabled)
                    {
                        Timing($"CS {cs} tRFC", 0x50260 + (uint)cs * 4, 0, 65535);
                        Timing($"CS {cs} tRFC2", 0x50260 + (uint)cs * 4, 16, 65535);
                    }
                    if ((Read(0x50d6c) & 7) != state)
                    {
                        lines.Add($"UMC {channel}: N/A — memory P-state changed during reading. Refresh to retry.");
                        continue;
                    }
                    found++;
                    lines.Add($"\nUMC {channel} · P-state {state} · timings in clock cycles\n" + string.Join("\n", values.Chunk(2).Select(pair=>string.Join(" · ",pair))));
                    lines.Add("Command rate: " + (((config >> 17) & 1) == 0 ? "1T" : "2T"));
                    lines.Add("Gear Down Mode: " + (((config >> 18) & 1) == 0 ? "Off" : "On"));
                }
                if (found == 0) lines.Add("Timings: N/A — no readable active memory controller.");
                lines.Add("Source: AMD UMC registers via LibreHardwareMonitor / PawnIO.");
            }
            catch (Exception error)
            {
                lines.Add("Timings: N/A — hardware access failed.");
                InteractionDiagnostics.RecordFailure("RAM information", error);
            }
            finally { reader?.Close();if(ownsPci)pci.ReleaseMutex(); }
        }
        lines.Add("\nController sensor snapshot");
        cpu?.Update();
        float[]? table=null;
        LibreHardwareMonitor.PawnIo.RyzenSmu? smu=null;
        try
        {
            if(supported)
            {
                smu=new();smu.ResolvePmTable(out uint version,out _);
                // Explicit layouts only: no family-wide fallback for unknown firmware.
                int size=version switch {0x00620105=>0x724,0x00621202=>0x994,_=>0};
                if(size>0)
                {
                    smu.UpdatePmTable();var raw=smu.ReadPmTable((size+7)/8);
                    if(raw.Length*8>=size){table=new float[size/4];Buffer.BlockCopy(raw,0,table,0,size);}
                }
                lines.Add($"SMU table: 0x{version:X8}"+(size==0?" — unsupported layout":""));
            }
        }
        catch(Exception error) { InteractionDiagnostics.RecordFailure("RAM SMU snapshot",error); }
        finally { smu?.Close(); }
        foreach (var (name, sensorName, unit) in new[] { ("MCLK", "Memory", "MHz"), ("UCLK", "Uncore", "MHz"), ("FCLK", "Fabric", "MHz"), ("SoC voltage", "SoC Voltage", "V") })
        {
            var matches = cpu?.Sensors.Where(s => s.Name == sensorName && s.SensorType == (unit == "V" ? SensorType.Voltage : SensorType.Clock)).ToArray() ?? [];
            float? value = matches.Length == 1 ? matches[0].Value : null;
            int index=name switch {"MCLK"=>79,"UCLK"=>75,"FCLK"=>71,"SoC voltage"=>54,_=>-1};
            if(value==null && index>=0 && table?.Length>index)value=table[index];
            lines.Add(name + ": " + (value is > 0 && float.IsFinite(value.Value) ? $"{value:0.###} {unit}" : "N/A — sensor not available"));
        }
        if(table?.Length>269 && table[269] is >0 and <3)lines.Add($"CLDO VDDP (SMU reported): {table[269]:0.###} V");
        lines.Add("RAM VDD / VDDQ: N/A — no verified live voltage source.");
        lines.Add("Source: LibreHardwareMonitor / AMD SMU. Values are held until Refresh.");
        string profiles=RamSpdInformation.Read(computer,out var modules);
        return new(DateTime.UtcNow, string.Join("\n", lines), profiles,modules);
    }
}
