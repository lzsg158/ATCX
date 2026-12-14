using System.Text;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Recording;
using Xunit;

namespace ATCX.Core.Tests;

public class FlightReplayTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;
    private static SimulationControllerDriver Driver(int capacity = 256) =>
        new(new(new("ZBAD", "ZSJN", "CCA1234", "A320")), recordingCapacity: capacity);

    private static FlightReplay Sample(int capacity = 256)
    {
        var driver = Driver(capacity);
        driver.Receive("pushing back", Language.InternationalEnglish, At);
        driver.Recorder.TrafficUnavailable(At.AddSeconds(10));
        driver.Recorder.Traffic([], At.AddSeconds(20));
        driver.Close(At.AddSeconds(30));
        using var stream = new MemoryStream(FlightArchive.Export(driver.Recorder.Snapshot()));
        return FlightReplay.Load(stream);
    }

    [Fact]
    public void AdvancePreservesAllSimultaneousRows()
    {
        var replay = Sample();
        var batches = replay.Advance(TimeSpan.Zero).ToList();
        Assert.True(batches.Count > 1);
        Assert.All(batches, row => Assert.Equal(0, row.ElapsedTicks));
        Assert.Empty(replay.Advance(TimeSpan.Zero));
        batches.AddRange(replay.Advance(TimeSpan.FromSeconds(19)));
        Assert.Null(replay.Current!.Traffic);
        batches.AddRange(replay.Advance(TimeSpan.MaxValue));
        Assert.Equal(replay.Recording.Events.ToArray(), batches.ToArray());
        Assert.True(replay.AtEnd);
        Assert.Empty(replay.Advance(TimeSpan.MaxValue));
        Assert.False(replay.Step());
        Assert.Equal(TimeSpan.FromSeconds(30), replay.Position);
        replay.Reset();
        var steps = new List<FlightEvent>();
        while (replay.Step()) steps.Add(replay.Current!);
        Assert.Equal(batches, steps);
    }

    [Fact]
    public void SeekDistinguishesBeforeWindowAndMissingTraffic()
    {
        var replay = Sample(4);
        Assert.True(replay.Recording.Dropped > 0);
        replay.Seek(TimeSpan.Zero);
        Assert.Null(replay.Current);
        replay.Seek(TimeSpan.FromSeconds(20));
        Assert.Equal(FlightEventKind.Traffic, replay.Current!.Kind);
        Assert.Equal(new TrafficSummary(0, 0, 0, 0, 0), replay.Current.Traffic);
        replay.Seek(TimeSpan.FromSeconds(10));
        Assert.Equal(FlightEventKind.Traffic, replay.Current!.Kind);
        Assert.Null(replay.Current.Traffic);
        replay.Seek(TimeSpan.MaxValue);
        Assert.Equal(FlightEventKind.End, replay.Current!.Kind);
    }

    [Fact]
    public void EmptyRecordingIsInertAndNegativeTimeIsRejected()
    {
        var replay = new FlightReplay(Driver().Recorder.Snapshot());
        replay.Seek(TimeSpan.MaxValue);
        Assert.True(replay.AtEnd);
        Assert.False(replay.Step());
        Assert.Empty(replay.Advance(TimeSpan.MaxValue));
        Assert.Equal(TimeSpan.Zero, replay.Position);
        Assert.Throws<ArgumentOutOfRangeException>(() => replay.Seek(TimeSpan.FromTicks(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => replay.Advance(TimeSpan.FromTicks(-1)));
    }

    [Fact]
    public void ExportIsStableAnonymousAndCannotTouchLiveAuthority()
    {
        var live = Driver();
        var replay = Sample();
        string Export()
        {
            using var result = new StringWriter(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
            replay.WriteDiagnostics(result);
            return result.ToString();
        }
        var before = Export();
        replay.Advance(replay.Duration);
        Assert.Equal(before, Export());
        Assert.Contains("Unavailable", before);
        Assert.Contains("Observed", before);
        Assert.DoesNotContain("CCA1234", before);
        Assert.DoesNotContain("pushing back", before);
        Assert.DoesNotContain(replay.Recording.Session.ToString(), before);
        var lines = before.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1 + replay.Recording.Events.Count, lines.Length);
        Assert.All(lines, line => Assert.Equal(24, line.Split(',').Length));
        Assert.Null(live.Automation.Clearances.Current);
        Assert.Equal(FlightPhase.AtStand, live.Automation.Session.Phase);
        Assert.Empty(live.Recorder.Snapshot().Events);
    }

    [Fact]
    public void BoundedReaderRejectsOversizedNonSeekableStreamWithoutClosingCaller()
    {
        using var input = new Endless();
        Assert.Throws<InvalidDataException>(() => FlightReplay.Load(input));
        Assert.InRange(input.BytesRead, FlightArchive.MaxBytes + 1, FlightArchive.MaxBytes + 65536);
        Assert.True(input.CanRead);
    }

    [Fact]
    public void CorruptFileCannotCreateReplay()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("ATCXREC1-invalid"));
        Assert.Throws<InvalidDataException>(() => FlightReplay.Load(input));
    }

    private sealed class Endless : MemoryStream
    {
        public int BytesRead { get; private set; }
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override int Read(Span<byte> buffer)
        {
            BytesRead += buffer.Length;
            return buffer.Length;
        }
    }
}
