using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Win32.SafeHandles;

namespace Ekrano_valdymas;

// All times use the same QPC clock as PresentMon --qpc_time_ms.
internal sealed class GameFrameEvidence : IDisposable
{
    internal string? Failure {get;private set;}
    private Task? consumer;
    private readonly Dictionary<int,(ulong Chain,double Time)> presenters = [];
    private readonly Dictionary<ulong,(int Thread,double Time)> reads = [];
    private TraceEventSession? session;
    private readonly PresenterSchedule schedule=new();
    private int previousLoss;
    private readonly int pid;
    private readonly SafeWaitHandle lowMemory = CreateMemoryResourceNotification(0);
    private readonly SafeProcessHandle process;
    private readonly object gate = new();
    private volatile bool available;
    internal bool Available => available;
    private static double Milliseconds(long qpc) => qpc * (1000d / Stopwatch.Frequency);

    internal GameFrameEvidence(int pid)
    {
        this.pid = pid;
        process = OpenProcess(0x400,false,pid);
        try
        {
            session = new TraceEventSession($"BlakiDeck-Analysis-{Environment.ProcessId}-{Guid.NewGuid():N}",
                TraceEventSessionOptions.NoRestartOnCreate);
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.DiskIO |
                KernelTraceEventParser.Keywords.ContextSwitch | KernelTraceEventParser.Keywords.Dispatcher | KernelTraceEventParser.Keywords.Thread |
                KernelTraceEventParser.Keywords.DiskIOInit | KernelTraceEventParser.Keywords.MemoryHardFaults);
            var source = session.Source;
            var kernel = source.Kernel;
            kernel.ThreadCSwitch += e=>{
                schedule.Transition(e.OldThreadID,e.TimeStampQPC,(int)e.OldThreadState switch {
                    1 or 3 or 7=>PresenterSchedule.State.Ready,5=>PresenterSchedule.State.Blocked,_=>PresenterSchedule.State.Unknown});
                schedule.Transition(e.NewThreadID,e.TimeStampQPC,PresenterSchedule.State.Running);
            };
            kernel.DispatcherReadyThread += e=>schedule.Transition(e.AwakenedThreadID,e.TimeStampQPC,PresenterSchedule.State.Ready);
            kernel.ThreadStop += e=>schedule.Stop(e.ThreadID);
            kernel.DiskIOReadInit += e =>
            {
                if(e.ProcessID != pid || !presenters.ContainsKey(e.ThreadID))return;
                if(reads.Count >= 2048)reads.Clear();
                reads[e.Irp] = (e.ThreadID,Milliseconds(e.TimeStampQPC));
            };
            kernel.DiskIORead += e =>
            {
                if(reads.Remove(e.Irp,out var start) && ((int)e.IrpFlags & 4)!=0)
                    Add(start.Thread,start.Time,Milliseconds(e.TimeStampQPC),"Game disk read");
            };
            kernel.MemoryHardFault += e =>
            {
                if(e.ProcessID!=pid || !presenters.ContainsKey(e.ThreadID) || !double.IsFinite(e.ElapsedTimeMSec))return;
                double end = Milliseconds(e.TimeStampQPC);
                bool low = !lowMemory.IsInvalid && QueryMemoryResourceNotification(lowMemory,out var inUse) && inUse;
                Add(e.ThreadID,end-e.ElapsedTimeMSec,end,low?"RAM pressure":"Memory page-in");
            };
            source.Dynamic.All += e =>
            {
                if(e.ProcessID!=pid)return;
                if(e.ProviderGuid==Dxgi && (int)e.ID==42)
                {
                    var chain = Convert.ToUInt64(e.PayloadByName("pIDXGISwapChain"));
                    if(presenters.Count>=256 && !presenters.ContainsKey(e.ThreadID))presenters.Clear();
                    presenters[e.ThreadID]=(chain,Milliseconds(e.TimeStampQPC));
                    schedule.Present(e.ThreadID,chain,Milliseconds(e.TimeStampQPC));
                }
                else if(e.ProviderGuid==Dxgi && (int)e.ID==43)schedule.PresentEnd(e.ThreadID,pid,Milliseconds(e.TimeStampQPC));
                else if(e.ProviderGuid==Graphics && (int)e.ID==339 &&
                    Convert.ToUInt64(e.PayloadByName("NumBytesToTrim"))>0 && OverLocalBudget())
                {
                    var time=Milliseconds(e.TimeStampQPC);
                    Add(e.ThreadID,time,time,"VRAM pressure");
                }
            };
            session.EnableProvider(Dxgi,TraceEventLevel.Informational,ulong.MaxValue,
                new TraceEventProviderOptions{ProcessIDFilter=[pid],EventIDsToEnable=[42,43]});
            session.EnableProvider(Graphics,TraceEventLevel.Verbose,134217732,
                new TraceEventProviderOptions{ProcessIDFilter=[pid],EventIDsToEnable=[339]});
            available=true;
            consumer = Task.Run(() => {try{source.Process();}catch(Exception){ }finally{available=false;}});
        }
        catch(Exception error){Failure=error.Message;session?.Dispose();session=null;}
    }
    private static readonly Guid Dxgi=new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid Graphics=new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private readonly List<FrameObservation> attributed=[];
    private void Add(int thread,double start,double end,string cause)
    {
        if(!presenters.TryGetValue(thread,out var present) || end-present.Time>1000 || end<present.Time)return;
        if(cause!="VRAM pressure" && end-start<2)return;
        lock(gate)
        {
            if(attributed.Count>=512)attributed.RemoveAt(0);
            attributed.Add(new(present.Chain,thread,start,end,cause));
        }
    }
    internal FrameEvidenceBatch Snapshot(FrameQuery[]? queries=null)
    {
        int loss=session?.EventsLost??0;
        if(loss!=previousLoss){schedule.Lost();previousLoss=loss;}
        var timings=Available?schedule.Measure(pid,queries):[];
        lock(gate)return new(pid,Available,Environment.TickCount64,attributed.ToArray(),Failure){Timings=timings};
    }
    private bool OverLocalBudget()
    {
        if(process.IsInvalid || IntPtr.Size!=8)return false;
        // D3DKMT_ADAPTERINFO has five 32-bit fields. Each returned handle must be closed.
        var list=new AdapterList{Count=16,Adapters=Marshal.AllocHGlobal(16*20)};
        try
        {
            if(D3DKMTEnumAdapters2(ref list)!=0)return false;
            bool over=false;int usedAdapters=0;
            for(int i=0;i<list.Count;i++)
            {
                uint adapter=(uint)Marshal.ReadInt32(list.Adapters,i*20);
                try
                {
                    var info=new BudgetInfo{Process=process.DangerousGetHandle(),Adapter=adapter};
                    if(D3DKMTQueryVideoMemoryInfo(ref info)==0 && info.Usage>0){
                        usedAdapters++;
                        over|=info.Budget>0 && info.Usage>info.Budget;
                    }
                }
                finally{D3DKMTCloseAdapter(ref adapter);}
            }
            return usedAdapters==1 && over;
        }
        finally{Marshal.FreeHGlobal(list.Adapters);}
    }
    [StructLayout(LayoutKind.Sequential)] private struct AdapterList{internal uint Count;internal nint Adapters;}
    [StructLayout(LayoutKind.Sequential)] private struct BudgetInfo{internal nint Process;internal uint Adapter,Group;internal ulong Budget,Usage,Reservation,Available;internal uint Index;}
    [DllImport("gdi32")] private static extern int D3DKMTEnumAdapters2(ref AdapterList list);
    [DllImport("gdi32")] private static extern int D3DKMTCloseAdapter(ref uint adapter);
    [DllImport("gdi32")] private static extern int D3DKMTQueryVideoMemoryInfo(ref BudgetInfo info);
    [DllImport("kernel32")] private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32")] private static extern SafeWaitHandle CreateMemoryResourceNotification(int type);
    [DllImport("kernel32")] private static extern bool QueryMemoryResourceNotification(SafeWaitHandle handle,out bool low);
    public void Dispose(){session?.Dispose();consumer?.GetAwaiter().GetResult();process.Dispose();lowMemory.Dispose();}
}


internal sealed record FrameObservation(ulong Chain,int Thread,double Start,double End,string Cause);
internal sealed record FrameEvidenceBatch(int Pid,bool Available,long At,FrameObservation[] Events,string? Failure=null)
{
    public ThreadTiming[] Timings {get;init;}=[];
    internal PeakObservation? Explain(int pid,ulong chain,double start,double duration)
    {
        if(!Available || Pid!=pid || chain==0 || duration<=0)return null;
        var overlaps=Events.Where(e=>e.Chain==chain && e.Thread>0 && e.End>start && e.Start<start+duration &&
            e.End>e.Start && e.Cause is "Game disk read" or "RAM pressure" or "Memory page-in")
            .GroupBy(e=>(e.Thread,Disk:e.Cause=="Game disk read")).Take(2).ToArray();
        // Different threads or kinds can overlap; their times cannot be added as one stall.
        if(overlaps.Length!=1)return null;
        double total=0,right=start;
        foreach(var item in overlaps[0].OrderBy(e=>e.Start))
        {
            double stop=Math.Min(item.End,start+duration);
            total+=Math.Max(0,stop-Math.Max(right,item.Start));
            right=Math.Max(right,stop);
        }
        return total>0?new(overlaps[0].Key.Disk?"Synchronous disk read":"Memory page-in",total):null;
    }
    internal string? Match(ulong chain,double start,double duration)
    {
        var matches=Events.Where(x=>x.Chain==chain && x.End>=start && x.Start<=start+duration)
            .Where(e=>e.Cause=="VRAM pressure" ||
                Math.Min(start+duration,e.End)-Math.Max(start,e.Start)>=duration*.4).ToArray();
        if(matches.Any(e=>e.Cause=="RAM pressure"))return "RAM pressure";
        return matches.Select(e=>e.Cause).Distinct().Take(2).ToArray() is [var single]?single:null;
    }
    internal string? Sustained(ulong chain,double end)
    {
        // Merge overlapping operations before comparing their time to the one-second window.
        var dominant=new List<string>();
        foreach(var group in Events.Where(x=>x.Chain==chain && x.End>end-1000 && x.Start<end)
            .GroupBy(e=>(e.Thread,e.Cause)))
        {
            double total=0,right=end-1000;
            foreach(var op in group.OrderBy(e=>e.Start))
            {
                double stop=Math.Min(end,op.End);
                total+=Math.Max(0,stop-Math.Max(right,op.Start));right=Math.Max(right,stop);
            }
            if(total>=400)dominant.Add(group.Key.Cause);
        }
        return dominant.Distinct().Take(2).ToArray() is [var cause]?cause:null;
    }
}
