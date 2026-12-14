using System.Diagnostics;
using System.Text.Json;
using ATCX.Core.Acc;

namespace ATCX.Core.Traffic;

/// <summary>Opt-in counters only. A log is observation evidence, never an automatic pass.</summary>
public sealed class TrafficRunLog(ITrafficPicture picture)
{
    private readonly long start = Stopwatch.GetTimestamp();
    private long sessions, disconnects, callbacks, batches;
    public void SessionOpened() => Interlocked.Increment(ref sessions);
    public void SessionClosed() => Interlocked.Increment(ref disconnects);
    public void OwnCallback() => Interlocked.Increment(ref callbacks);
    public void TrafficCallback() => Interlocked.Increment(ref batches);

    public string Sample()
    {
        var frame = picture.Read();
        using var process = Process.GetCurrentProcess();
        int Count(AccTrafficSource source) => frame.Targets.Count(x => x.Track.Source == source);
        return JsonSerializer.Serialize(new
        {
            frame.AsOfUtc,
            ElapsedSeconds = Stopwatch.GetElapsedTime(start).TotalSeconds,
            SessionsOpened = Interlocked.Read(ref sessions),
            SessionsClosed = Interlocked.Read(ref disconnects),
            OwnCallbacks = Interlocked.Read(ref callbacks),
            TrafficCallbacks = Interlocked.Read(ref batches),
            frame.HasRecentSweep,
            frame.MissingPeers,
            Own = Count(AccTrafficSource.OwnAircraft),
            Ai = Count(AccTrafficSource.AiAircraft),
            Peers = Count(AccTrafficSource.MultiplayerAircraft),
            Unknown = Count(AccTrafficSource.UnclassifiedAircraft),
            Excluded = frame.Targets.Count(x => !SeatTraffic.Eligible(x, frame.AsOfUtc)),
            Inactive = frame.Inactive.Count,
            MaxAgeMs = frame.Targets.Select(x => (frame.AsOfUtc - x.Track.UpdatedAtUtc).TotalMilliseconds)
                .DefaultIfEmpty().Max(),
            ManagedBytes = GC.GetTotalMemory(false),
            process.PrivateMemorySize64,
            process.WorkingSet64
        });
    }

    public async Task RecordAsync(string directory, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"traffic-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            token.ThrowIfCancellationRequested();
            await File.AppendAllTextAsync(path, Sample() + Environment.NewLine, token).ConfigureAwait(false);
        } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
    }
}
