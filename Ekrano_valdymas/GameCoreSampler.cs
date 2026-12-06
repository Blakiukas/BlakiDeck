using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Ekrano_valdymas;

internal sealed record GameCoreReading(string Game, int Pid, double[]? Percent, long At)
{
    public double? Total => Percent is { Length: > 0 } loads ? loads.Average() : null;
    public double[]? SystemPercent {get;init;}
    public double? BusiestThread {get;init;}
}

// One observation window is shared by every logical processor. Never substitute whole-PC load.
internal sealed class GameCoreSampler : IDisposable
{
    private readonly GameApplicationDetector detector = new();
    private TraceEventSession? session;
    private volatile GameCoreReading? latest;
    private int target;
    private DateTime? started;
    private long retryAt;
    private int generation;

    internal GameCoreReading Read()
    {
        var game = detector.ReadRunningGame();
        int pid = game?.ProcessId ?? 0;
        if (pid != target || started != game?.StartTimeUtc)
        {
            Dispose();
            target = pid;
            started = game?.StartTimeUtc;
            retryAt = 0;
        }
        if (game == null) return new("", 0, null, Environment.TickCount64);
        if (session == null && Environment.TickCount64 >= retryAt)
        {
            retryAt = Environment.TickCount64 + 30000;
            try { Start(game); }
            catch (Exception error) { Dispose(); InteractionDiagnostics.RecordFailure("Game CPU cores", error); }
        }
        var sample = latest;
        if (sample != null && sample.Pid == pid && Environment.TickCount64 - sample.At < 5000) return sample;
        return new(game.Application, pid, null, Environment.TickCount64);
    }

    private void Start(GameApplicationDetector.GameProcess game)
    {
        // The event's processor number is group-relative on older Windows traces.
        if (GetActiveProcessorGroupCount() != 1) return;
        int count = checked((int)GetActiveProcessorCount(0));
        var trace = new TraceEventSession($"BlakiDeck-GameCores-{Environment.ProcessId}-{Guid.NewGuid():N}",
            TraceEventSessionOptions.NoRestartOnCreate);
        session = trace;
        trace.EnableKernelProvider(KernelTraceEventParser.Keywords.ContextSwitch | KernelTraceEventParser.Keywords.Thread);
        var source = trace.Source;
        using var process = Process.GetProcessById(game.ProcessId);
        var threads = new HashSet<int>();
        foreach (ProcessThread thread in process.Threads) { using (thread) threads.Add(thread.Id); }
        var kernel = source.Kernel;
        kernel.ThreadStart += e => { if (e.ProcessID == game.ProcessId) threads.Add(e.ThreadID); else threads.Remove(e.ThreadID); };
        kernel.ThreadStop += e => threads.Remove(e.ThreadID);
        long window = 0;
        var last = new long[count];
        var ticks = new long[count];
        var running = new int[count];
        var nonIdle=new bool[count];
        var systemTicks=new long[count];
        var threadTicks = new Dictionary<int,long>();
        void Charge(int cpu,long now)
        {
            int tid=running[cpu];
            long elapsed=Math.Max(0,now-last[cpu]);
            if(nonIdle[cpu])systemTicks[cpu]+=elapsed;
            if(tid==0)return;
            ticks[cpu]+=elapsed;
            threadTicks[tid]=threadTicks.GetValueOrDefault(tid)+elapsed;
        }
        bool warmed = false;
        int priorLoss = trace.EventsLost;
        int token = generation;
        kernel.ThreadCSwitch += e =>
        {
            int cpu = e.ProcessorNumber;
            if ((uint)cpu >= count) return;
            long now = e.TimeStampQPC;
            if (window == 0) window = now;
            if (now - window >= Stopwatch.Frequency)
            {
                int loss = trace.EventsLost;
                var percent = new double[count];
                var systemPercent=new double[count];
                for (int i = 0; i < count; i++)
                {
                    Charge(i,now);
                    percent[i] = Math.Clamp(100d * ticks[i] / (now - window), 0, 100);
                    systemPercent[i]=Math.Clamp(100d*systemTicks[i]/(now-window),0,100);
                    systemTicks[i]=0;
                    ticks[i] = 0;
                    last[i] = now;
                }
                if (token == Volatile.Read(ref generation))
                    latest = warmed && loss == priorLoss ? new(game.Application, game.ProcessId, percent,
                        Environment.TickCount64 - (long)Math.Max(0,Stopwatch.GetElapsedTime(now).TotalMilliseconds))
                        { SystemPercent=systemPercent,BusiestThread=Math.Clamp(threadTicks.Values.DefaultIfEmpty().Max()*100d/(now-window),0,100) } : null;
                threadTicks.Clear();
                warmed = loss == priorLoss;
                priorLoss = loss;
                window = now;
            }
            Charge(cpu,now);
            nonIdle[cpu]=e.NewThreadID!=0;
            running[cpu] = threads.Contains(e.NewThreadID)?e.NewThreadID:0;
            last[cpu] = now;
        };
        _ = Task.Run(() => { try { source.Process(); } catch (Exception error) {
            InteractionDiagnostics.RecordFailure("Game CPU trace", error);
        } });
    }

    public void Dispose()
    {
        Interlocked.Increment(ref generation);
        session?.Dispose();
        session = null;
        latest = null;
    }

    [DllImport("kernel32.dll")] private static extern ushort GetActiveProcessorGroupCount();
    [DllImport("kernel32.dll")] private static extern uint GetActiveProcessorCount(ushort group);
}
