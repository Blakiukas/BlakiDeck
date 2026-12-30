using System.Net;
using System.Net.NetworkInformation;

namespace Ekrano_valdymas;

internal sealed class PingMonitor : IDisposable
{
    internal record Result(long? Milliseconds, string Status);
    private CancellationTokenSource? cancellation;
    private readonly Func<string, CancellationToken, Task<Result>> probe;
    internal PingMonitor(Func<string, CancellationToken, Task<Result>>? probe = null) => this.probe = probe ?? ProbeAsync;
    internal bool IsRunning => cancellation != null;
    internal static bool TryNormalizeHost(string text, out string host)
    {
        host = text.Trim();
        if (IPAddress.TryParse(host, out var address)) { host = address.ToString(); return true; }
        return host.Length is > 0 and <= 253 && Uri.CheckHostName(host) == UriHostNameType.Dns;
    }
    internal void Start(string host, Action<Result> receive)
    {
        Stop();
        var session = cancellation = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!session.IsCancellationRequested)
                {
                    Result result;
                    try { result = await probe(host, session.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (session.IsCancellationRequested) { break; }
                    catch (Exception) { result = new(null, "Request failed"); }
                    if (session.IsCancellationRequested) break;
                    receive(result);
                    await Task.Delay(1000, session.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            finally { session.Dispose(); }
        });
    }
    private static async Task<Result> ProbeAsync(string host, CancellationToken token)
    {
        using var ping = new Ping();
        var reply = await ping.SendPingAsync(host, TimeSpan.FromSeconds(2), new byte[32], null, token).ConfigureAwait(false);
        return reply.Status == IPStatus.Success ? new(reply.RoundtripTime, "Reply received")
            : new(null, reply.Status == IPStatus.TimedOut ? "No reply (timeout)" : "No reply: " + reply.Status);
    }
    internal void Stop()
    {
        var session = cancellation;
        cancellation = null;
        if (session != null) { try { session.Cancel(); } catch (ObjectDisposedException) { } }
    }
    public void Dispose() => Stop();
}
