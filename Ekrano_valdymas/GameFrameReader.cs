using System.Diagnostics;
using System.Globalization;
using System.IO;
using Kind = Ekrano_valdymas.SystemMonitorWidget.MetricKind;

namespace Ekrano_valdymas;

// One stream for all visible performance tiles. Capture and aggregation stay off the UI thread.
internal sealed class GameFrameReader : IDisposable
{
    private static readonly SemaphoreSlim CaptureOwner=new(1,1);
    private readonly CancellationTokenSource cancellation = new();
    private readonly Task worker;
    private IReadOnlyDictionary<Kind,double?> latest = Empty;
    private static IReadOnlyDictionary<Kind,double?> Empty { get; } = new Dictionary<Kind,double?>();
    // One capture owner; the last complete display sample may outlive a reader during a view switch.
    private sealed record DisplaySample(GameApplicationDetector.GameProcess Game, long At, IReadOnlyDictionary<Kind,double?> Values);
    private static DisplaySample? lastDisplay;
    private GameApplicationDetector.GameProcess? selectedGame;
    private const int DisplayGraceMs = 8000;

    internal IReadOnlyDictionary<Kind,double?> DisplayReadings()
    {
        var sample = Volatile.Read(ref lastDisplay);
        return sample != null && Environment.TickCount64 - sample.At <= DisplayGraceMs &&
            GameSessionClock.SameSession(Volatile.Read(ref selectedGame), sample.Game) ? sample.Values : Empty;
    }

    private void SelectGame(GameApplicationDetector.GameProcess? game)
    {
        Volatile.Write(ref selectedGame, game is { IsSuspended:false } ? game : null);
    }

    private string? problem;
    internal volatile bool Analyze;
    internal volatile bool HelperExpected;
    internal volatile FrameEvidenceBatch? HelperEvidence;
    internal volatile int ObservedPid;
    internal readonly PerformanceJournal Journal;
    internal GameFrameReader(PerformanceJournal journal, GameApplicationDetector.GameProcess? initialGame)
    {
        Journal=journal;
        SelectGame(initialGame);
        worker=Task.Run(()=>Run(cancellation.Token));
    }
    internal string? Problem => Volatile.Read(ref problem);
    internal IReadOnlyDictionary<Kind,double?> Read() => Volatile.Read(ref latest);
    internal static string Unit(Kind kind) => kind switch
    {
        >= Kind.FrameApp and <= Kind.FrameLow01 => "FPS",
        Kind.FrameGeneration => "×", _ => "ms"
    };

    private async Task Run(CancellationToken token)
    {
        var detector = new GameApplicationDetector();
        while (!token.IsCancellationRequested)
        {
            try
            {
                var game = detector.ReadRunningGame();
                SelectGame(game);
                if (game is { IsSuspended:false })
                {
                    await CaptureOwner.WaitAsync(token);
                    try { await Capture(game,detector,token); }
                    finally { CaptureOwner.Release(); }
                }
                else Volatile.Write(ref problem,null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception e) { Volatile.Write(ref problem,e.Message); }
            finally { Volatile.Write(ref latest,Empty); }
            await Task.Delay(2000, token);
        }
    }

    private async Task Capture(GameApplicationDetector.GameProcess game, GameApplicationDetector detector, CancellationToken token)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"Tools","PresentMon","PresentMon.exe"))
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true
        };
        using var process=Process.GetCurrentProcess();
        // A restarted instance can reclaim its own logger after an unclean shutdown.
        var sessionName=$"{Path.GetFileName(ProductProfile.InstanceMutex)}-Frames-{process.SessionId}";
        foreach (var arg in new[]{"--process_id",game.ProcessId.ToString(CultureInfo.InvariantCulture),"--session_name",
            sessionName,"--stop_existing_session","--output_stdout","--qpc_time_ms","--no_console_stats",
            "--track_frame_type","--terminate_on_proc_exit"})
            info.ArgumentList.Add(arg);
        using var lifetime = new ChildProcessLifetime();
        using var child = Process.Start(info) ?? throw new IOException("Could not start PresentMon.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        GameFrameEvidence? evidence=null;
        try
        {
            lifetime.Attach(child);
            var errors = child.StandardError.ReadToEndAsync(stop.Token);
            var stream = new FrameWindow();
            var ingest = Task.Run(async () =>
            {
                while (await child.StandardOutput.ReadLineAsync(stop.Token) is {} line)
                    stream.Accept(line);
            },stop.Token);
            long lastReading=Environment.TickCount64;
            while (!child.HasExited && !ingest.IsCompleted)
            {
                await Task.Delay(800,token);
                var current = detector.ReadRunningGame();
                SelectGame(current);
                if (!GameSessionClock.SameSession(game,current) || current!.IsSuspended)
                {
                    Volatile.Write(ref latest,Empty);
                    break;
                }
                Volatile.Write(ref problem,null);
                ObservedPid=Analyze?game.ProcessId:0;
                if(Analyze && !HelperExpected)evidence??=new GameFrameEvidence(game.ProcessId);
                else if(evidence!=null){evidence.Dispose();evidence=null;}
                stream.CollectPeriodFrames=Analyze;
                var snapshot=stream.Snapshot();
                if(Analyze && stream.Analysis is {} frames)
                    {
                    var remote=HelperEvidence;
                    var events=remote?.Pid==game.ProcessId && Environment.TickCount64-remote.At<4000?remote:evidence?.Snapshot(Journal.Queries());
                    Journal.Record(game.Application,game.ProcessId,frames,events);
                }
                Volatile.Write(ref latest,snapshot);
                if(snapshot.Count>0)
                {
                    lastReading=Environment.TickCount64;
                    Volatile.Write(ref lastDisplay,new(game,lastReading,snapshot));
                }
                else if(Environment.TickCount64-lastReading>=15000)break;
            }
            Volatile.Write(ref latest,Empty);
            if (child.HasExited && child.ExitCode!=0)
            {
                var error=(await errors).Trim();
                Volatile.Write(ref problem,error.Length>0?error:"PresentMon could not start.");
                await Task.Delay(30000,token);
            }
            else Volatile.Write(ref problem,null);
            stop.Cancel();
            if(ingest.IsCompleted)await ingest;
        }
        finally
        {
            Journal.EndSession();
            ObservedPid=0;
            evidence?.Dispose();
            stop.Cancel();
            if (!child.HasExited)
            {
                var close=new ProcessStartInfo(info.FileName){UseShellExecute=false,CreateNoWindow=true};
                foreach(var arg in new[]{"--session_name",sessionName,"--terminate_existing_session"})close.ArgumentList.Add(arg);
                using var terminator=Process.Start(close);
                if(terminator!=null){lifetime.Attach(terminator);terminator.WaitForExit(1500);}
                if(!child.WaitForExit(1500))child.Kill();
            }
        }
    }

    public void Dispose()
    {
        cancellation.Cancel();
        _ = worker.ContinueWith(t=>{ _=t.Exception; cancellation.Dispose(); },TaskScheduler.Default);
    }
}

internal enum FrameFactor { Cpu, Gpu, BothBusy, BelowThreshold, Mixed }

internal sealed class FrameWindow
{
    private sealed record Frame(double Time, double Duration, double? Display, double? Cpu, double? Gpu, string Type, double? CpuWait, double? GpuWait,double? Sync,bool HasQpcInterval);
    internal FrameAssessment? Analysis { get; private set; }
    private string? previousChain;
    internal bool CollectPeriodFrames {get;set;}=true;
    private double previousAppTime;
    private readonly Dictionary<string,Queue<Frame>> chains=new();
    private Dictionary<string,int> columns=new(StringComparer.OrdinalIgnoreCase);
    private long lastArrival;
    private double newest;
    internal void Accept(string line)
    {
        // The executable name can contain commas. All needed fields follow the PID.
        var data=line.Split(',');
        if(data.Length<6)return;
        if(data[0]=="Application")
        {
            columns=data.Select((name,index)=>(name,index)).ToDictionary(p=>p.name,p=>p.index,StringComparer.OrdinalIgnoreCase);
            return;
        }
        if(columns.Count==0||data.Length<columns.Count)return;
        int shift=data.Length-columns.Count;
        string Field(string name)=>columns.TryGetValue(name,out int i)?data[i+shift]:"";
        double? Number(string name)=>double.TryParse(Field(name),NumberStyles.Float,CultureInfo.InvariantCulture,out var v)&&double.IsFinite(v)&&v>=0?v:null;
        var qpcMs=Number("CPUStartQPCTimeInMs");
        double? timestamp=qpcMs??Number("CPUStartQPCTime")??Number("CPUStartTimeInMs")??Number("CPUStartTime")??Number("CPUStartTimeInSeconds")*1000;
        if(timestamp is not {} time)return;
        var appInterval=Number("MsBetweenAppStart");
        double duration=appInterval??Number("FrameTime")??Number("MsBetweenPresents")??0;
        var frame=new Frame(time,duration,Number("DisplayedTime")??Number("MsBetweenDisplayChange"),Number("MsCPUBusy")??Number("CPUBusy"),
            Number("MsGPUBusy")??Number("GPUBusy"),Field("FrameType"),Number("MsCPUWait")??Number("CPUWait"),Number("MsGPUWait")??Number("GPUWait"),Number("SyncInterval"),qpcMs.HasValue && appInterval>0);
        lock(chains)
        {
            newest=Math.Max(newest,time);
            string chain=Field("SwapChainAddress");
            if(!chains.TryGetValue(chain,out var queue))chains[chain]=queue=new();
            queue.Enqueue(frame);
            while(queue.Count>32000||queue.Peek().Time<time-30000)queue.Dequeue();
            lastArrival=Environment.TickCount64;
        }
    }
    private static bool Generated(Frame f)=>f.Type.Contains("XeSS",StringComparison.OrdinalIgnoreCase)||f.Type.Contains("AFMF",StringComparison.OrdinalIgnoreCase)||f.Type.Contains("Generated",StringComparison.OrdinalIgnoreCase);
    internal static FrameFactor? Estimate(double? frame, double? cpu, double? gpu)
    {
        if(frame is not >0 || cpu==null || gpu==null)return null;
        bool cpuBusy=cpu>=.85*frame, gpuBusy=gpu>=.85*frame;
        if(cpuBusy && cpu>1.15*gpu)return FrameFactor.Cpu;
        if(gpuBusy && gpu>1.15*cpu)return FrameFactor.Gpu;
        if(cpuBusy && gpuBusy)return FrameFactor.BothBusy;
        return cpuBusy || gpuBusy ? FrameFactor.Mixed : FrameFactor.BelowThreshold;
    }

    // The slowest percentile can have a different bottleneck from a typical frame.
    private static FrameFactor? SlowFactor(Frame[] frames,double[] sortedTimes)
    {
        int count=(int)Math.Ceiling(frames.Length*.01);
        if(count<3)return null;
        double cutoff=sortedTimes[^count];
        Span<int> votes=stackalloc int[5];
        votes.Clear();
        int total=0, measured=0;
        foreach(var frame in frames){
            if(frame.Duration<cutoff)continue;
            total++;
            if(Estimate(frame.Duration,frame.Cpu,frame.Gpu) is {} result){votes[(int)result]++;measured++;}
        }
        if(measured<3 || measured<total*.8)return null;
        for(int i=0;i<votes.Length;i++)if(votes[i]>=measured*.7)return (FrameFactor)i;
        return FrameFactor.Mixed;
    }
    internal Dictionary<Kind,double?> Snapshot()
    {
        Analysis=null;
        Frame[] frames;double end;string chain;
        lock(chains)
        {
            if(chains.Count==0||Environment.TickCount64-lastArrival>1500)return new();
            end=newest;
            foreach(var key in chains.Where(p=>p.Value.Last().Time<end-30000).Select(p=>p.Key).ToArray())chains.Remove(key);
            var selected=chains.MaxBy(p=>p.Value.Count(f=>f.Time>=end-1000));
            var queue=selected.Value;chain=selected.Key;
            if(queue==null)return new();
            frames=queue.Where(f=>f.Time>=end-30000).ToArray();
        }
        var app=frames.Where(f=>!Generated(f)&&f.Type!="Repeated"&&f.Duration>0).ToArray();
        var recent=app.Where(f=>f.Time>=end-1000).ToArray();
        if(recent.Length==0)return new();
        var times=app.Select(f=>f.Duration).Order().ToArray();
        var worst=app.MaxBy(f=>f.Duration)!;
        ulong.TryParse(chain.AsSpan(chain.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?2:0),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var chainId);
        FrameBatch? batch=null;
        if(CollectPeriodFrames)
        {
            var fresh=previousChain==chain && end-previousAppTime<=3000
                ? app.Where(f=>f.Time>previousAppTime).ToArray() : recent;
            previousChain=chain;
            if(fresh.Length>0)
            {
                previousAppTime=fresh.Max(f=>f.Time);
                var peak=fresh.MaxBy(f=>f.Duration)!;
                batch=new(fresh.Min(f=>f.Time),previousAppTime,fresh.Length,fresh.Sum(f=>f.Duration),
                    fresh.All(f=>f.Cpu.HasValue)?fresh.Sum(f=>f.Cpu!.Value):null,
                    fresh.All(f=>f.Gpu.HasValue)?fresh.Sum(f=>f.Gpu!.Value):null,
                    peak.Time,peak.Duration,peak.Cpu,peak.Gpu){HasQpcInterval=peak.HasQpcInterval};
            }
        }
        else previousChain=null;
        int measured=0,cpuCount=0,gpuCount=0,bothCount=0;
        if(CollectPeriodFrames)foreach(var frame in app){
            if(Estimate(frame.Duration,frame.Cpu,frame.Gpu) is not {} factor)continue;
            measured++;
            if(factor==FrameFactor.Cpu)cpuCount++;
            else if(factor==FrameFactor.Gpu)gpuCount++;
            else if(factor==FrameFactor.BothBusy)bothCount++;
        }
        int dominant=Math.Max(cpuCount,Math.Max(gpuCount,bothCount));
        string? factorName=measured>=3 && measured>=app.Length*.8 && dominant>measured/2
            ? dominant==cpuCount?"CPU side":dominant==gpuCount?"GPU bound":"CPU and GPU busy" : null;
        Analysis=new(chainId,end,recent.Average(f=>f.Duration),
            recent.All(f=>f.Cpu.HasValue)?recent.Average(f=>f.Cpu):null,recent.All(f=>f.Gpu.HasValue)?recent.Average(f=>f.Gpu):null,
            recent.All(f=>f.Sync>0),worst.Time,worst.Duration,worst.Cpu,worst.Gpu,times[times.Length/2],batch)
            {DominantFactor=factorName,DominantShare=factorName==null?0:(double)dominant/measured,WorstHasQpcInterval=worst.HasQpcInterval};
        double? Low(int divisor)=>times.Length<divisor?null:1000/times.TakeLast((int)Math.Ceiling(times.Length/(double)divisor)).Average();
        var output=frames.Where(f=>f.Time>=end-1000&&f.Display>0).ToArray();
        int rendered=output.Count(f=>f.Type=="Application"),generated=output.Count(Generated);
        return new()
        {
            [Kind.FrameApp]=1000/recent.Average(f=>f.Duration),
            [Kind.FrameDisplayed]=output.Length>0?1000/output.Average(f=>f.Display!.Value):null,
            [Kind.FrameGeneration]=rendered>0&&rendered+generated==output.Length&&frames.Any(Generated)?(double)output.Length/rendered:null,
            [Kind.FrameLow1]=Low(100),[Kind.FrameLow01]=Low(1000),
            [Kind.FrameSlowFactor]=(int?)SlowFactor(app,times),[Kind.FrameAnalysis]=recent.Average(f=>f.Duration),
            [Kind.FrameCpuWait]=recent.Average(f=>f.CpuWait),[Kind.FrameGpuWait]=recent.Average(f=>f.GpuWait),
            [Kind.FrameTime]=recent.Max(f=>f.Duration),
            [Kind.FrameCpuBusy]=recent.Average(f=>f.Cpu),[Kind.FrameGpuBusy]=recent.Average(f=>f.Gpu)
        };
    }
}
