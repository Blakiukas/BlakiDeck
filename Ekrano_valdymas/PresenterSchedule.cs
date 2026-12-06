using System.Diagnostics;

namespace Ekrano_valdymas;

internal sealed record FrameQuery(int Pid,ulong Chain,double Start,double Duration);
internal sealed record ThreadTiming(FrameQuery Frame,int Thread,double Running,double? Ready);

// All timestamps are QPC milliseconds. Only presentation threads have scheduling histories.
internal sealed class PresenterSchedule
{
    internal enum State { Unknown,Running,Ready,Blocked }
    private sealed class ThreadHistory
    {
        internal readonly Queue<(double Time,State State)> Changes=new();
        internal readonly Queue<(double Start,double End)> Gaps=new();
        internal double Run,Ready;
        internal long GapsSeen,RunGaps;
        internal State Last;
        internal double Latest;
    }
    private readonly Dictionary<int,ThreadHistory> histories=new();
    private readonly Queue<(double Time,ulong Chain,int Tid)> presents=new();
    private readonly Dictionary<int,ulong> inPresent=new();
    private sealed record Boundary(int Tid,double Time,double Run,double Ready,long Gaps,long RunGaps);
    private readonly Dictionary<ulong,Boundary> previous=new();
    private readonly Queue<ThreadTiming> frames=new();
    private readonly object gate=new();
    // Accessed only from the single ETW consumer.
    private readonly HashSet<int> tracked=new();
    private double invalidBefore;
    private const int RetentionMs=38000;

    internal void Present(int tid,ulong chain,double time)
    {
        lock(gate)
        {
            if(tracked.Add(tid))histories[tid]=new();
            if(previous.TryGetValue(chain,out var prior) && prior.Tid!=tid)previous.Remove(chain);
            inPresent[tid]=chain;
            if(histories[tid].Last!=State.Running)histories[tid].RunGaps++;
            Change(histories[tid],time,State.Running);
            while(presents.TryPeek(out var first) && (first.Time<time-RetentionMs || presents.Count>=64000))presents.Dequeue();
            presents.Enqueue((time,chain,tid));
        }
    }

    internal void PresentEnd(int tid,int pid,double time)
    {
        lock(gate)
        {
            if(!inPresent.Remove(tid,out var chain) || !histories.TryGetValue(tid,out var h))return;
            if(h.Last!=State.Running)h.RunGaps++;
            Change(h,time,State.Running);
            if(previous.TryGetValue(chain,out var b) && b.Tid==tid && b.RunGaps==h.RunGaps && time>b.Time){
                var q=new FrameQuery(pid,chain,b.Time,time-b.Time);
                frames.Enqueue(new(q,tid,h.Run-b.Run,b.Gaps==h.GapsSeen?h.Ready-b.Ready:null));
            }
            previous[chain]=new(tid,time,h.Run,h.Ready,h.GapsSeen,h.RunGaps);
            while(frames.TryPeek(out var old) && (old.Frame.Start<time-RetentionMs || frames.Count>64000))frames.Dequeue();
        }
    }

    internal void Stop(int tid)
    {
        if(tracked.Remove(tid))lock(gate){
            histories.Remove(tid);inPresent.Remove(tid);
            foreach(var chain in previous.Where(p=>p.Value.Tid==tid).Select(p=>p.Key).ToArray())previous.Remove(chain);
        }
    }

    internal void Transition(int tid,long qpc,State next)
    {
        if(!tracked.Contains(tid))return;
        lock(gate)Change(histories[tid],qpc*(1000d/Stopwatch.Frequency),next);
    }

    private static void Change(ThreadHistory h,double time,State state)
    {
        if(time<h.Latest){h.Changes.Clear();h.Last=State.Unknown;h.RunGaps++;}
        double delta=time-h.Latest;
        if(h.Last==State.Running)h.Run+=delta;
        else if(h.Last==State.Ready)h.Ready+=delta;
        else if(h.Last==State.Unknown || (h.Last==State.Blocked && state==State.Running))h.GapsSeen++;
        // A dispatch directly out of a blocked state indicates missing readiness evidence.
        if(h.Last==State.Blocked && state==State.Running)h.Gaps.Enqueue((h.Latest,time));
        while(h.Gaps.TryPeek(out var gap) && (gap.End<time-RetentionMs || h.Gaps.Count>65536))h.Gaps.Dequeue();
        if(h.Last!=state || h.Changes.Count==0)h.Changes.Enqueue((time,state));
        h.Latest=time;h.Last=state;
        while(h.Changes.Count>1 && h.Changes.Peek().Time<time-RetentionMs || h.Changes.Count>65536)h.Changes.Dequeue();
    }

    internal void Lost(){lock(gate)invalidBefore=Stopwatch.GetTimestamp()*(1000d/Stopwatch.Frequency);}

    internal ThreadTiming[] Measure(int pid,FrameQuery[]? queries)
    {
        if(queries==null || queries.Length==0)return [];
        var result=new List<ThreadTiming>();
        lock(gate)foreach(var q in queries.Take(16))
        {
            double end=q.Start+q.Duration;
            if(q.Pid!=pid || q.Chain==0 || !double.IsFinite(end) || q.Duration<=0 || q.Start<=invalidBefore)continue;
            // PresentMon and DXGI stop boundaries can differ by sub-microsecond timestamp conversion.
            // Bound the error at both ends below one microsecond (UI resolution 0.01 ms).
            var exact=frames.FirstOrDefault(x=>x.Frame.Chain==q.Chain && Math.Abs(x.Frame.Start-q.Start)<.001 &&
                Math.Abs(x.Frame.Start+x.Frame.Duration-end)<.001);
            if(exact!=null){result.Add(exact with{Frame=q});continue;}
            int tid=0;
            foreach(var p in presents)
            {
                if(p.Time>=end)break;
                if(p.Chain!=q.Chain || p.Time<q.Start)continue;
                if(tid!=0 && tid!=p.Tid){tid=0;break;}
                tid=p.Tid;
            }
            if(tid==0 || !histories.TryGetValue(tid,out var h) || h.Latest<end ||
                h.Gaps.Any(g=>g.Start<end && g.End>q.Start) || !h.Changes.TryPeek(out var first) || first.Time>q.Start)continue;
            State state=State.Unknown;
            double cursor=q.Start,run=0,ready=0;
            bool complete=true;
            void Add(double stop)
            {
                if(stop<=cursor)return;
                if(state==State.Running)run+=stop-cursor;
                else if(state==State.Ready)ready+=stop-cursor;
                else if(state==State.Unknown)complete=false;
                cursor=stop;
            }
            foreach(var step in h.Changes)
            {
                if(step.Time>=end)break;
                Add(step.Time);state=step.State;
            }
            Add(end);
            if(complete)result.Add(new(q,tid,run,ready));
        }
        return result.ToArray();
    }
}
