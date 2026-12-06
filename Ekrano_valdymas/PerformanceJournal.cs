using System.Diagnostics;

namespace Ekrano_valdymas;

internal sealed record FrameAssessment(ulong Chain,double End,double Mean,double? Cpu,double? Gpu,bool Sync,
    double WorstStart,double Worst,double? WorstCpu,double? WorstGpu,double Median,FrameBatch? Batch=null)
{
    internal string? DominantFactor {get;init;}
    internal double DominantShare {get;init;}
    internal bool WorstHasQpcInterval {get;init;}
}

internal sealed record FrameBatch(double Start,double End,int Count,double Total,double? CpuTotal,double? GpuTotal,
    double PeakTime,double Peak,double? PeakCpu,double? PeakGpu)
{
    internal bool HasQpcInterval {get;init;}
    internal FrameBatch Append(FrameBatch next)
    {
        var peak=next.Peak>Peak?next:this;
        return new(Start,next.End,Count+next.Count,Total+next.Total,CpuTotal+next.CpuTotal,GpuTotal+next.GpuTotal,
            peak.PeakTime,peak.Peak,peak.PeakCpu,peak.PeakGpu){HasQpcInterval=peak.HasQpcInterval};
    }
}

internal sealed record PeakObservation(string Kind,double Milliseconds);
internal sealed record PerformancePeriod(string Game,DateTime Time,string Now,string Worst,FrameBatch Frames,bool WindowsEvents,PeakObservation? Why)
{
    internal FrameQuery? Query {get;init;}
    internal ThreadTiming? Timing {get;init;}
    internal PerformancePeriod Append(PerformancePeriod next) => this with {
        Query=next.Frames.Peak>Frames.Peak?next.Query:Query,
        Timing=next.Frames.Peak>Frames.Peak?next.Timing:Timing,
        Worst=next.Frames.Peak>Frames.Peak?next.Worst:Worst,
        Why=next.Frames.Peak>Frames.Peak?next.Why:Why,
        Frames=Frames.Append(next.Frames),WindowsEvents=WindowsEvents && next.WindowsEvents};
}

internal sealed record PerformanceEntry(string Game,DateTime Time,string Now,string Worst,FrameAssessment Frames,bool WindowsEvents)
{
    internal PeakObservation? Why {get;init;}
    internal ThreadTiming? Timing {get;init;}
}
internal sealed class PerformanceJournal
{
    private readonly object gate=new();
    private readonly Queue<PerformancePeriod> completed=new();
    private PerformancePeriod? active,pending;
    private readonly Dictionary<FrameQuery,ThreadTiming> timings=new();
    internal FrameQuery[] Queries()
    {
        lock(gate){
            if(latest==null)return [];
            var f=latest.Frames;
            var recent=new[]{active?.Query,pending?.Query}.Concat(completed.Reverse().Select(p=>p.Query));
            if(f.WorstHasQpcInterval)recent=recent.Prepend(new(previousPid,f.Chain,f.WorstStart,f.Worst));
            return recent.OfType<FrameQuery>().Where(q=>q.Pid==previousPid && q.Start>=f.End-35000 && !timings.ContainsKey(q)).Distinct().Take(16).ToArray();
        }
    }
    private PerformancePeriod WithTiming(PerformancePeriod period)=>period.Query is {} key && timings.TryGetValue(key,out var found)?period with{Timing=found}:period;
    private double pendingSince;
    private int previousPid;
    private PerformanceEntry? latest;
    private long lastUpdate;
    internal PerformanceEntry? Latest {get{lock(gate)return Environment.TickCount64-lastUpdate<3000?latest:null;}}
    internal PerformancePeriod[] History()
    {
        lock(gate)
        {
            if(active==null)return completed.Reverse().Select(WithTiming).ToArray();
            return completed.Reverse().Prepend(pending==null?active:active.Append(pending)).Take(120).Select(WithTiming).ToArray();
        }
    }
    private void Finish()
    {
        if(active!=null)
        {
            if(completed.Count==120)completed.Dequeue();
            completed.Enqueue(pending==null?active:active.Append(pending));
        }
        active=pending=null;
    }
    internal void EndSession(){lock(gate){Finish();latest=null;}}
    private static string Assess(double time,double? cpu,double? gpu,bool sync)
        => FrameWindow.Estimate(time,cpu,gpu) switch
        {
            FrameFactor.Gpu=>"GPU bound",
            FrameFactor.Cpu=>"CPU side",
            FrameFactor.BothBusy=>"CPU and GPU busy",
            FrameFactor.BelowThreshold when sync=>"VSync requested",
            _=>"Cause undetermined"
        };
    internal void Record(string game,int pid,FrameAssessment f,FrameEvidenceBatch? evidence)
    {
        var now=evidence?.Sustained(f.Chain,f.End)??Assess(f.Mean,f.Cpu,f.Gpu,f.Sync);
        var worst=Assess(f.Worst,f.WorstCpu,f.WorstGpu,false);
        if(f.Worst>=1.5*f.Median && evidence?.Match(f.Chain,f.WorstStart,f.Worst) is {} cause)worst=cause;
        lock(gate)
        {
            if(evidence?.Pid==pid && evidence.Available)foreach(var timing in evidence.Timings)timings[timing.Frame]=timing;
            if(timings.Count>512){
                var keep=completed.Select(p=>p.Query).Append(active?.Query).Append(pending?.Query).ToHashSet();
                foreach(var key in timings.Keys.Where(k=>!keep.Contains(k) && k.Start<f.End-35000).ToArray())timings.Remove(key);
            }
            var entry=new PerformanceEntry(game,DateTime.Now,now,worst,f,evidence?.Available==true);
            long tick=Environment.TickCount64;
            if(previousPid!=pid || latest?.Frames.Chain!=f.Chain || tick-lastUpdate>=3000 ||
                latest!=null && (f.End<latest.Frames.End || f.End-latest.Frames.End>3000))Finish();
            var whyNow=f.WorstHasQpcInterval?evidence?.Explain(pid,f.Chain,f.WorstStart,f.Worst):null;
            if(whyNow==null && latest!=null && latest.Frames.Chain==f.Chain && previousPid==pid &&
                tick-lastUpdate<3000 && f.End>=latest.Frames.End && latest.Frames.WorstStart==f.WorstStart && latest.Frames.Worst==f.Worst)
                whyNow=latest.Why;
            previousPid=pid;latest=entry with{Why=whyNow,Timing=f.WorstHasQpcInterval?timings.GetValueOrDefault(new(pid,f.Chain,f.WorstStart,f.Worst)):null};lastUpdate=tick;
            if(f.Batch is not {} batch || batch.End<=(pending??active)?.Frames.End)return;
            var peakCause=Assess(batch.Peak,batch.PeakCpu,batch.PeakGpu,false);
            if(batch.Peak>=1.5*f.Median)
                peakCause=evidence?.Match(f.Chain,batch.PeakTime,batch.Peak)??peakCause;
            var why=batch.HasQpcInterval?evidence?.Explain(pid,f.Chain,batch.PeakTime,batch.Peak):null;
            var sample=new PerformancePeriod(game,entry.Time.AddMilliseconds(batch.Start-f.End),now,peakCause,batch,entry.WindowsEvents,why){Query=batch.HasQpcInterval?new(pid,f.Chain,batch.PeakTime,batch.Peak):null};
            if(active==null){active=sample;return;}
            if(pending!=null && pending.Now!=now)
            {
                active=active.Append(pending);
                pending=null;
            }
            if(now==active.Now){active=active.Append(sample);return;}
            if(pending==null)pendingSince=batch.End;
            bool confirmed=batch.End-pendingSince>=3000;
            pending=pending==null?sample:pending.Append(sample);
            if(confirmed)
            {
                var next=pending;pending=null;Finish();active=next;
            }
        }
    }
}
