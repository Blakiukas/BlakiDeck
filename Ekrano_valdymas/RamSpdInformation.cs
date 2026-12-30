using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using LibreHardwareMonitor.Hardware;
using RAMSPDToolkit.SPD;

namespace Ekrano_valdymas;

internal static class RamSpdInformation
{
    // The pinned LHM version retains its DDR5 accessor in the DIMM temperature
    // sensor. Reuse that exact bus/device; never guess a bus from WMI ordering.
    internal static string Read(Computer computer,out RamSpdModule[] snapshots)
    {
        snapshots=[];
        var captured=new List<RamSpdModule>();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var modules=computer.Hardware.Where(h=>h.Identifier.ToString().StartsWith("/memory/dimm/",StringComparison.Ordinal)).ToArray();
        var output=new List<string>{"Stored SPD profiles — not the active settings"};
        var watch=Stopwatch.StartNew();
        using var busMutex=new Mutex(false,@"Global\Access_SMBUS.HTP.Method");
        bool ownsBus=false;
        bool timer=timeBeginPeriod(1)==0;
        try
        {
            try { ownsBus=busMutex.WaitOne(1000); } catch(AbandonedMutexException) { ownsBus=true; }
            if(!ownsBus)return "SPD / EXPO / XMP: N/A — SMBus is busy. Use Refresh to retry.";
            foreach(var module in modules)
            {
                var sensor=module.GetType().GetField("_thermalSensor",flags)?.GetValue(module);
                var accessor=sensor?.GetType().GetFields(flags).Select(f=>f.GetValue(sensor)).OfType<DDR5Accessor>().SingleOrDefault();
                if(accessor==null){output.Add($"{module.Identifier}: N/A — DDR5 SPD access is unavailable.");continue;}
                try
                {
                    var raw=new byte[1024];
                    for(ushort i=0;i<raw.Length;i++)
                    {
                        if(watch.Elapsed>TimeSpan.FromSeconds(12))throw new TimeoutException();
                        raw[i]=accessor.At(i);
                    }
                    string text=Decode(raw,$"SPD address 0x{accessor.Index+0x50:X2}");
                    var serial=raw.AsSpan(517,4).ToArray();
                    bool identity=serial.Any(b=>b!=0 && b!=255);
                    for(ushort i=0;i<4;i++)identity&=accessor.At((ushort)(517+i))==serial[i];
                    captured.Add(new(identity?Convert.ToHexString(serial):"",text));
                    output.Add(text);
                }
                catch(Exception error)
                {
                    output.Add($"{module.Identifier}: N/A — SPD read failed or timed out.");
                    InteractionDiagnostics.RecordFailure("RAM SPD snapshot",error);
                    if(error is TimeoutException)break;
                }
            }
        }
        finally { if(ownsBus)busMutex.ReleaseMutex();if(timer)timeEndPeriod(1); }
        if(modules.Length==0)output.Add("N/A — no accessible DIMM SPD devices. Sensor support may be required.");
        snapshots=captured.ToArray();
        output.Add("Source: DIMM SPD via RAMSPDToolkit / LibreHardwareMonitor. SPD addresses are not Windows slot numbers.");
        return string.Join("\n\n",output);
    }

    internal static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc=0;
        foreach(byte b in data)
        {
            crc^=(ushort)(b<<8);
            for(int bit=0;bit<8;bit++)crc=(ushort)((crc<<1)^((crc&0x8000)!=0?0x1021:0));
        }
        return crc;
    }
    internal static string Decode(byte[] raw,string identity)
    {
        if(raw.Length!=1024 || raw[2]!=0x12)return identity+": N/A — invalid DDR5 SPD data.";
        int U16(int offset)=>raw[offset]|raw[offset+1]<<8;
        bool Valid(int start,int count)=>Crc(raw.AsSpan(start,count))==U16(start+count);
        string part=Encoding.ASCII.GetString(raw,521,30).Trim(' ','\0');
        if(part.Length==0 || part.Any(c=>c<' ' || c>'~'))part="unreadable part number";
        var lines=new List<string>{identity+" · "+part,"Serial (SPD): "+Convert.ToHexString(raw.AsSpan(517,4))};
        void Timings(string heading,int cycle,int timing)
        {
            int ps=U16(cycle);
            if(ps<100 || ps>2500){lines.Add(heading+": N/A — invalid cycle time.");return;}
            // SPD stores tCK in whole picoseconds; nominal transfer grades are
            // rounded to 100 MT/s (312 ps represents the DDR5-6400 profile).
            double nominal=Math.Round(2000000d/ps/100)*100;
            lines.Add($"{heading} · nominal {nominal:0} MT/s · tCK {ps} ps");
            // Preserve SPD time units instead of guessing clock-cycle rounding rules.
            lines.Add(string.Join(" · ",new[]{"tAA","tRCD","tRP","tRAS","tRC","tWR"}.Select((n,i)=>$"{n} {U16(timing+i*2)/1000d:0.###} ns")));
            lines.Add($"tRFC1 {U16(timing+12)} ns · tRFC2 {U16(timing+14)} ns · tRFCsb {U16(timing+16)} ns");
        }
        string Voltage(int index)=>$"{(raw[index]>>5)+(raw[index]&31)*0.05:0.##} V";
        if(Valid(0,510))Timings("JEDEC minimum timings",20,30);
        else lines.Add("JEDEC: N/A — SPD checksum failed; values withheld.");
        bool expo=raw.AsSpan(832,4).SequenceEqual("EXPO"u8);
        if(raw[640]==0x0c && raw[641]==0x4a)
        {
            if(!Valid(640,62))lines.Add("XMP: N/A — header checksum failed.");
            else if(raw[642]!=0x30)lines.Add("XMP: N/A — unsupported profile revision.");
            else for(int i=0;i<3;i++)
            {
                if((raw[643]&(1<<i))==0 || (expo&&i==2))continue;
                int start=704+i*64;
                if(!Valid(start,62)){lines.Add($"XMP {i+1}: N/A — checksum failed.");continue;}
                Timings($"XMP {i+1}",start+5,start+13);
                lines.Add($"Profile VDD {Voltage(start+1)} · VDDQ {Voltage(start+2)} · VPP {Voltage(start)}");
            }
        }
        else lines.Add("XMP: no profile signature found in this snapshot.");
        if(expo)
        {
            if(!Valid(832,126))lines.Add("EXPO: N/A — checksum failed.");
            else if((raw[836]>>4)!=1)lines.Add("EXPO: N/A — unsupported profile revision.");
            else for(int i=0;i<2;i++)
            {
                if((raw[837]&(i==0?1:14))==0)continue;
                int start=842+i*40;
                Timings($"EXPO {i+1}",start+4,start+6);
                lines.Add($"Profile VDD {Voltage(start)} · VDDQ {Voltage(start+1)} · VPP {Voltage(start+2)}");
            }
        }
        else lines.Add("EXPO: no profile signature found in this snapshot.");
        return string.Join("\n",lines);
    }
    [DllImport("winmm.dll")]private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")]private static extern uint timeEndPeriod(uint period);
}
