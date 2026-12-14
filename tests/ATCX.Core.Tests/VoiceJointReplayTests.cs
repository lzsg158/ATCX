using System.Runtime.CompilerServices;
using ATCX.Speech;
using ATCX.Core.Acc;
using ATCX.Core.Airports;
using ATCX.Core.Traffic;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.Asr;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
using ATCX.Speech.VoicePro;
using Xunit;
using Input = ATCX.Core.Continuity.SimulationInput;
using Seat = ATCX.Core.Domain.ControllerPosition;

namespace ATCX.Core.Tests;

/// <summary>
/// Offline component integration. The pilot's provider updates, TTS sink, runways,
/// levels, clocks and emergency are fictional; no real recognition or device metrics.
/// Navigation and voice sink are shared with the pre-existing #20 replay fixtures.
/// </summary>
public sealed class VoiceJointReplayTests
{
    private sealed class TrafficClock(Func<DateTimeOffset> read) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => read();
    }

    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly OperationalContext Origin = new("ZBAD", "17L", true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    private static readonly OperationalContext Arrival = Origin with { AirportIcao = "ZSJN", ActiveRunway = "19" };

    private sealed class Controller : IVoiceReadbackController
    {
        public Func<SimulationFrame, Input?>? Next;
        public Input? Poll(SimulationFrame frame) => Interlocked.Exchange(ref Next, null)?.Invoke(frame);
        // Neither matching cycle labels nor a voice transcript establish a reviewed route.
        public bool VerifyReference(FlightIdentity flight, NavigationEvidence nav, ClearanceInstruction instruction) =>
            false;
        public OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now) =>
            flight != Flight ? null : issued.Owner is Seat.Approach or Seat.Center ||
                issued.Phase == FlightPhase.Final ? Arrival : Origin;
    }

    // A PCM marker traverses the real input/session pipeline, but the transcript is
    // scripted, not inferred from audio. Null simulates an ASR disconnect after capture.
    private sealed class ScriptedPtt(string? words, string tag, DateTimeOffset now) : IAudioInput, IAsrProvider
    {
        public string Name => "offline-only";
        public bool Consumed { get; private set; }

        public async IAsyncEnumerable<AudioChunk> CaptureAsync(AudioCaptureOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new(new byte[320], "audio/pcm", 16000, 1, now);
        }

        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(IAsyncEnumerable<AudioChunk> input,
            AsrRequestOptions options, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var frame in input.WithCancellation(cancellationToken))
            {
                Consumed = !frame.Data.IsEmpty;
                if (words == null) throw new EndOfStreamException();
                yield return new(words, tag, .98, false, now);
                yield return new(words, tag, .98, true, now);
                yield break;
            }
        }
    }

    private sealed class FailedTts : ITtsProvider
    {
        public string Name => "offline-failure";
        public Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default)
            => throw new IOException();
    }

    public static IEnumerable<object?[]> Scenarios()
    {
        foreach (var language in new[] { Language.ChineseMandarin, Language.InternationalEnglish })
        {
            yield return [language, "2612", "2612", false, NavigationMode.MatchingLabels];
            yield return [language, "2001", "2001", false, NavigationMode.MatchingLabels];
            yield return [language, "2001", "2612", false, NavigationMode.Mismatch];
            yield return [language, "2612", "2001", false, NavigationMode.Mismatch];
            yield return [language, "2612", "2612", true, NavigationMode.Mismatch];
            yield return [language, null, null, false, NavigationMode.Unavailable];
            yield return [language, "broken", "2612", false, NavigationMode.Partial];
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Cca1234ZbadZsjnA320VoiceToTextAndBack(Language language, string? plan,
        string? aircraft, bool missingFix, NavigationMode expected)
    {
        var zh = language == Language.ChineseMandarin;
        string Say(string cn, string en) => zh ? cn : en;
        var address = Say("国航幺两三四 ", "Air China one two three four ");
        var now = DateTimeOffset.UnixEpoch;
        var nav = SimulationControllerDriverTests.Import(plan, aircraft, 1, now) with { MissingFix = missingFix };
        var session = new FlightContinuityEngine(Flight) { Navigation = nav, Levels = new(2500, 1300) };
        var source = new Controller();
        var bridge = new VoiceReadbackBridge(session, source);
        var driver = bridge.Driver;
        var control = driver.Automation.Clearances;
        var seats = driver.Automation.Handoffs;
        var voices = new ControllerVoiceAssignments();
        foreach (var seat in Enum.GetValues<Seat>()) voices.SetSelection(new(seat, seat + "-zh", seat + "-en"));
        var sink = new Cca1234AcceptanceTests.RecordingAudio();
        var speaker = new FlightVoice(sink, sink);
        using var radio = new VoiceRadio(voices);
        using var transport = new VoiceTransport();
        var heardSeats = new HashSet<Seat>();
        var contacts = new HashSet<FlightPhase>();
        bool ground = true;
        int altitude = 0, rate = 0, speed = 0;
        long moves = 0, messages = 0, sequence = 0;

        // Same flight and clock run ground advisories and shared native/provider traffic.
        // Geometry and observations are fixture-only and cannot create a clearance.
        var traffic = new TrafficPicture(out var jointRegistry, new TrafficClock(() => now));
        var jointPositions = jointRegistry.Register("isolated-training-feed", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions);
        var simulatorTraffic = traffic.OpenSimConnectSession();
        TrafficSample Target(uint id, string call) => new(
            SimConnectAccTrackAdapter.FromNearbyAircraft(id, call, 0.02, 0, 0, 0, 0, now, 0));
        GroundGuidanceResult Ground(string airport, bool outbound)
        {
            var nodes = outbound
                ? new GroundRouteNode[] { new("TEST-STAND", new(0.02, 0)), new("TEST-HOLD", new(0.021, 0), "TEST-TAXI", true, "17L") }
                : new GroundRouteNode[] { new("TEST-EXIT", new(0.02, 0)), new("TEST-STAND", new(0.021, 0), "TEST-TAXI") };
            var fake = new AirportGroundDataset(airport, new("offline-v1", "Three-component fixture",
                "https://example.invalid/fixture", now, now, now.AddMinutes(2), AirportDataTrust.SyntheticTraining),
                [new("TEST-HOLD", AirportFeatureKind.HoldShortPoint, "TEST-HOLD", [new(0.021, 0)])]);
            return new GroundGuidanceEngine().Evaluate(fake, new(airport, "TEST-ONLY", nodes, "offline-v1"),
                new(new(0.0209, 0), 0, 0, true, now), now);
        }

        FlightContact? Step(Func<SimulationFrame, Input?>? command = null)
        {
            source.Next = command;
            now = now.AddSeconds(1);
            session.Inputs.Publish(FlightSource.Simulator, new(now, ground, altitude, rate, speed), now);
            var contact = driver.Tick(now, language);
            Assert.Same(nav, session.Navigation);
            Assert.Equal(expected, nav.Compare(Flight));
            if (contact != null)
            {
                contacts.Add(contact.Phase);
                Assert.False(contact.IsOperationalClearance);
                Assert.Equal(expected, contact.Navigation);
                if (expected != NavigationMode.MatchingLabels)
                    Assert.Contains(Say("不指定程序", "No procedure assigned"), contact.Message);
            }
            return contact;
        }

        void Move(FlightMilestoneKind kind, int knots, OperationalContext? airport = null)
        {
            speed = knots;
            Step(f => new Input.Movement(f, new(Flight, ++moves, f.Observation, kind,
                airport?.AirportIcao, airport?.ActiveRunway)));
        }

        Task<VoiceResult> Play(FlightContact call, ControllerVoiceAssignments selection, CancellationToken ct) =>
            speaker.SpeakAsync(call, selection, ct);

        async Task Broadcast(FlightContact call, bool readback = false)
        {
            var id = ++messages;
            var text = transport.Publish(id, call.Message, readback)!;
            Assert.True(text.TextDelivered);
            if (!transport.VoiceEnabled) return;
            var routed = call with { Seat = seats.Owner };
            Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(text.Generation, $"msg{id}", routed, Play));
            Assert.True(transport.MarkPlayed(id, text.Generation));
            Assert.False(transport.Find(id)!.Heard);
            Assert.Equal(seats.Owner + Say("-zh", "-en"), sink.Last!.VoiceId);
            Assert.Equal(call.Message, sink.Last.Text);
            heardSeats.Add(seats.Owner);
        }

        void OpenRadio() => Assert.True(radio.Bind(transport.Recover(), seats.Owner));

        async Task Transfer(Seat to)
        {
            if (!seats.IsPending) Step(f => new Input.Offer(f, to));
            Assert.Equal(to, seats.Target);
            var before = seats.Owner;
            var old = transport.Generation;
            Step(f => new Input.Respond(f, f.HandoffId, to, AccHandoffStatus.Accepted));
            Assert.Equal(before, seats.Owner);
            var response = Step(f => new Input.Respond(f, f.HandoffId, to, AccHandoffStatus.Completed));
            Assert.Equal(to, seats.Owner);
            OpenRadio();
            Assert.False(transport.AcceptFinal(old, ++sequence, true, true));
            await Broadcast(response!);
        }

        VoiceReadbackTicket Capture() => Assert.IsType<VoiceReadbackTicket>(
            bridge.Capture(control.Current, transport.Generation, now, transport.SessionId(transport.Generation)));

        SpeechRecognitionResult Final(VoiceReadbackTicket ticket, string words) =>
            AsrResultNormalizer.Normalize(new(words, Say("zh-CN", "en-US"), .98, true),
                ticket.SessionId, ++sequence, now)!;

        async Task<VoiceReadbackReply> Speak(string words)
        {
            Assert.False(radio.IsBusy);
            OpenRadio();
            var ticket = Capture();
            var ptt = new ScriptedPtt(words, Say("zh-CN", "en-US"), now);
            var finals = new List<SpeechRecognitionResult>();
            using var release = new CancellationTokenSource();
            Assert.True(await transport.ListenAsync(ticket.Generation, ptt, ptt, new(), result =>
            {
                finals.Add(result);
                release.Cancel();
                return Task.CompletedTask;
            }, release.Token));
            Assert.True(ptt.Consumed);
            var result = Assert.Single(finals);
            Assert.True(result.IsFinal);
            var reply = bridge.Submit(ticket, transport.Generation, result, language, now);
            Assert.False(bridge.Submit(ticket, transport.Generation, result, language, now).Accepted);
            return reply;
        }

        async Task Reject(string words, string field)
        {
            var deadline = control.Current!.ExpiresAt;
            var reply = await Speak(words);
            Assert.False(reply.Accepted);
            Assert.True(reply.Repeat);
            Assert.Contains(field, reply.Message);
            Assert.Equal(ClearanceStatus.AwaitingReadback, control.Current.Status);
            Assert.Equal(deadline, control.Current.ExpiresAt);
            Assert.Null(control.GetVerifiedAltitude(now));
        }

        async Task Confirm(string echo)
        {
            var result = transport.VoiceEnabled ? await Speak(address + echo) :
                bridge.SubmitText(Capture(), transport.Generation, address + echo, language, now);
            Assert.True(result.Accepted, result.Message);
            Assert.Equal(ClearanceStatus.Active, control.Current!.Status);
            transport.Retire(Assert.Single(transport.Pending).Id);
        }

        OpenRadio();
        await Broadcast(Step(f => new Input.Issue(f, 1, new(ClearanceKind.Route, "R1"), Origin))!);
        Assert.Null(control.Current);
        await Transfer(Seat.Ground);
        Move(FlightMilestoneKind.PushbackStarted, 3);
        Move(FlightMilestoneKind.PushbackStopped, 0);
        Move(FlightMilestoneKind.TaxiOutStarted, 8);
        Move(FlightMilestoneKind.HoldingPoint, 0);
        var outbound = Ground("ZBAD", outbound: true);
        Assert.Equal("Hold short", outbound.NextInstruction!.Action);
        Assert.Contains(outbound.Alerts, a => a.Code == "UNVERIFIED_DATA");
        Assert.Null(control.Current);
        simulatorTraffic.ReplaceNearby(now, [Target(2, "SYN2")]);
        Assert.Single(traffic.Read().Targets);
        await Transfer(Seat.Tower);
        Step(f => new Input.Publish(f, new(Origin, now, now, false)));
        await Broadcast(Step(f => new Input.IssueRunway(f, 2, ClearanceKind.Takeoff, "17L"))!, true);
        var takeoff = Say("跑道17左可以起飞", "runway 17L cleared for takeoff");
        await Reject(Say("国航幺两三五 ", "Air China one two three five ") + takeoff, Say("呼号", "callsign"));
        await Reject(address + Say("跑道17右可以起飞", "runway 17R cleared for takeoff"), Say("跑道", "runway"));
        await Confirm(takeoff);
        Move(FlightMilestoneKind.TakeoffRoll, 110, Origin);
        (ground, altitude, rate, speed) = (false, 500, 1200, 170);
        Step(f => new Input.Publish(f, new(Origin, now, now, false)));
        Step();
        Step();
        Assert.Equal(FlightPhase.Climb, session.Phase);
        Assert.Equal(ClearanceStatus.Completed, control.Current!.Status);
        await Transfer(Seat.Departure);

        // A real queued interruption, not a sleep or an artificial emergency result.
        var climb = Step(f => new Input.Issue(f, 3, new(ClearanceKind.Climb, AltitudeFeet: 2500),
            Origin, f.VerticalOwner))!;
        var request = transport.Publish(++messages, climb.Message, true)!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var normal = radio.EnqueueAsync(request.Generation, "climb", climb, async (_, _, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return VoiceResult.Played;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var priority = climb with { Message = address + Say("紧急通信，报告意向。", "Emergency traffic. Advise intentions.") };
        var alert = transport.Publish(++messages, priority.Message, emergency: true)!;
        var urgent = radio.EnqueueAsync(alert.Generation, "alert", priority, Play, "emergency-1");
        Assert.Equal(RadioStatus.Interrupted, await normal);
        Assert.Equal(RadioStatus.Played, await urgent);
        Assert.True(transport.MarkPlayed(alert.Id, alert.Generation));
        Assert.Equal(2, transport.Pending.Count);
        Assert.Equal(RadioStatus.Duplicate, await radio.EnqueueAsync(alert.Generation, "duplicate", priority,
            Play, "emergency-1"));
        Assert.True(transport.ConfirmHeard(alert.Id));
        Assert.Equal(request.Id, Assert.Single(transport.Pending).Id);
        Assert.False(transport.Find(request.Id)!.Played);
        Assert.Equal(ClearanceStatus.AwaitingReadback, control.Current.Status);
        var reminder = driver.Receive(Say("请重复", "say again"), language, now);
        Assert.Contains("2500", reminder.Message);
        await Broadcast(reminder);
        await Reject(address + Say("上升到3500英尺", "climb to 3500 feet"), Say("高度", "altitude"));
        await Reject(address + Say("上升到", "climb to"), Say("全部参数", "all parameters"));
        // Frequency is coordination, never a fabricated ClearanceKind or acceptance of a level.
        await Reject(address + Say("联系塔台幺幺八点幺", "contact tower 118.1"), Say("频率", "frequency"));
        await Confirm(Say("上升到2500英尺", "climb to 2500 feet"));
        Assert.Equal(3, control.GetVerifiedAltitude(now)!.Id);
        (altitude, rate) = (2500, 0);
        Step(f => new Input.Finish(f, 3, Origin, f.VerticalOwner));
        Assert.Equal(ClearanceStatus.Completed, control.Current.Status);
        for (var i = 0; i < 16; i++) Step();
        Assert.Equal(FlightPhase.Cruise, session.Phase);
        await Transfer(Seat.Center);

        // Inject source disconnect independently of voice and of ATC's own telemetry.
        var oldBatch = Target(7, "SYN7");
        simulatorTraffic.ReplaceNearby(now, [oldBatch]);
        Assert.True(traffic.TryReplaceProvider(jointPositions, now, [Target(8, "SYN8")]));
        Assert.Equal(2, traffic.Read().Targets.Count);
        simulatorTraffic.Disconnect();
        Assert.Equal("SYN8", Assert.Single(traffic.Read().Targets).Track.Callsign);
        var resumedTraffic = traffic.OpenSimConnectSession();
        simulatorTraffic.ReplaceNearby(now, [oldBatch]);
        resumedTraffic.ReplaceNearby(now, [Target(9, "SYN9")]);
        Assert.DoesNotContain(traffic.Read().Targets, t => t.Track.Callsign == "SYN7");
        Assert.Contains(traffic.Read().Targets, t => t.Track.Callsign == "SYN9");

        // Simulated ASR disconnect: continue the same flight over explicit text.
        await Broadcast(Step(f => new Input.Issue(f, 4, new(ClearanceKind.Descend, AltitudeFeet: 1300),
            Arrival, f.VerticalOwner))!, true);
        var lost = Capture();
        var lower = Say("下降到1300英尺", "descend to 1300 feet");
        var delayed = Final(lost, address + lower);
        var disconnected = new ScriptedPtt(null, Say("zh-CN", "en-US"), now);
        var callbacks = 0;
        Assert.False(await transport.ListenAsync(lost.Generation, disconnected, disconnected, new(),
            _ => { callbacks++; return Task.CompletedTask; }, CancellationToken.None));
        Assert.True(disconnected.Consumed);
        Assert.Equal(0, callbacks);
        Assert.False(transport.VoiceEnabled);
        Assert.True(control.Connected);
        Assert.Single(transport.Pending);
        for (var i = 0; i < 14; i++) Step();
        await Broadcast(Step()!); // Core's 15-second text prompt, still the same instruction.
        Assert.Equal(4, control.Current.Id);
        await Confirm(lower);
        OpenRadio();
        Assert.False(transport.AcceptFinal(lost.Generation, delayed.Sequence, true, true));
        Assert.False(bridge.Submit(lost, transport.Generation, delayed, language, now).Accepted);
        Assert.Empty(transport.Pending);
        rate = -1200;
        for (var i = 0; i < 3; i++) { altitude -= 20; Step(); }
        Assert.Equal(FlightPhase.Descent, session.Phase);
        Assert.Equal(4, control.GetVerifiedAltitude(now)!.Id);
        (altitude, rate) = (1300, 0);
        Step(f => new Input.Finish(f, 4, Arrival, f.VerticalOwner));
        Assert.Equal(ClearanceStatus.Completed, control.Current.Status);
        await Transfer(Seat.Approach);
        await Broadcast(Step(f => new Input.Issue(f, 5, new(ClearanceKind.Approach, "APP19"), Arrival))!);
        Assert.Equal(4, control.Current.Id);
        (altitude, rate) = (1100, -500);
        Move(FlightMilestoneKind.ApproachEstablished, 180);
        altitude = 700;
        Move(FlightMilestoneKind.FinalEstablished, 150);
        await Transfer(Seat.Tower);
        Step(f => new Input.Publish(f, new(Arrival, now, now, false)));
        var first = Step(f => new Input.IssueRunway(f, 6, ClearanceKind.Land, "19"))!;
        var message = transport.Publish(++messages, first.Message, true)!;
        var missed = Capture();
        var land = Say("跑道19可以落地", "runway 19 cleared to land");
        var stale = Final(missed, address + land);
        var failing = new FlightVoice(new FailedTts(), sink);
        var count = sink.Count;
        var failed = await radio.EnqueueAsync(missed.Generation, "missed", first,
            (call, selection, ct) => failing.SpeakAsync(call, selection, ct));
        Assert.Equal(RadioStatus.Unavailable, failed);
        Assert.Equal(count, sink.Count);
        Assert.True(transport.Fallback(missed.Generation, VoiceStage.Synthesis, VoiceFault.Service));
        Assert.False(transport.VoiceEnabled);
        Assert.True(message.TextDelivered);
        rate = 800;
        Move(FlightMilestoneKind.GoAround, 160);
        Assert.True(session.InGoAround);
        Assert.Equal(ClearanceStatus.Interrupted, control.Current.Status);
        transport.Retire(message.Id);
        OpenRadio();
        Assert.Empty(transport.Pending);
        Assert.Null(bridge.Capture(missed.Issued, transport.Generation, now));
        rate = -400;
        Move(FlightMilestoneKind.ApproachEstablished, 175);
        await Transfer(Seat.Approach);
        Move(FlightMilestoneKind.FinalEstablished, 150);
        await Transfer(Seat.Tower);
        Step(f => new Input.Publish(f, new(Arrival, now, now, false)));
        await Broadcast(Step(f => new Input.IssueRunway(f, 7, ClearanceKind.Land, "19"))!, true);
        Assert.False(bridge.Submit(missed, transport.Generation, stale, language, now).Accepted);
        Assert.Equal(7, control.Current.Id);
        Assert.Equal(ClearanceStatus.AwaitingReadback, control.Current.Status);
        await Confirm(land);
        (ground, altitude, rate) = (true, 0, 0);
        Move(FlightMilestoneKind.Touchdown, 90, Arrival);
        Step(f => new Input.Publish(f, new(Arrival, now, now, false)));
        Step();
        Assert.Equal(ClearanceStatus.Executing, control.Current.Status);
        Move(FlightMilestoneKind.RunwayVacated, 10, Arrival);
        Assert.Equal(ClearanceStatus.Completed, control.Current.Status);
        await Transfer(Seat.Ground);
        var inbound = Ground("ZSJN", outbound: false);
        Assert.True(inbound.GuidanceAvailable);
        Assert.Equal("TEST-TAXI", inbound.NextInstruction!.TaxiwayOrTarget);
        Assert.Contains(inbound.Alerts, a => a.Code == "UNVERIFIED_DATA");
        Assert.Equal(ClearanceStatus.Completed, control.Current.Status);
        speed = 0;
        await Broadcast(Step(f => new Input.Movement(f, new(Flight, ++moves, f.Observation,
            FlightMilestoneKind.ParkedAtStand)))!);
        Assert.Equal(FlightPhase.Parked, session.Phase);
        Assert.Null(driver.Tick(now.AddMinutes(10), language));
        Assert.Empty(transport.Pending);
        Assert.Equal(Enum.GetValues<Seat>().Length, heardSeats.Count);
        Assert.Equal(Enum.GetValues<FlightPhase>().Length, contacts.Count);
    }
}
