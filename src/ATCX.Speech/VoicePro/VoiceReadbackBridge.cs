using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using ATCX.Speech.Asr;

namespace ATCX.Speech.VoicePro;

/// <summary>
/// Optional capability of the same trusted, local simulator that supplies the driver.
/// Review synchronously against current independent evidence (not ASR, not cached
/// issue context). Like Poll, this must be nonblocking. Return null on uncertainty.
/// </summary>
public interface IVoiceReadbackController : ISimulationController
{
    OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now);
}

/// <summary>Single-use handle held by the flight loop, never reconstructed from provider data.</summary>
public sealed class VoiceReadbackTicket
{
    internal VoiceReadbackTicket(ClearanceRecord issued, long generation, string sessionId, DateTimeOffset at) =>
        (Issued, Generation, SessionId, CapturedAt) = (issued, generation, sessionId, at);

    public ClearanceRecord Issued { get; }
    public long Generation { get; }
    public string SessionId { get; }
    public DateTimeOffset CapturedAt { get; }
}

public sealed record VoiceReadbackReply(bool Accepted, bool Repeat, string Message);

/// <summary>
/// On the serialized flight loop, bind the exact displayed issue BEFORE starting a
/// transmission. Submit the original ticket and live channel generation, not one
/// captured on callback. Never treats synthesized delivery or a bare "roger" as an echo.
/// The one driver below owns the only ClearanceSession for this flight.
/// </summary>
public sealed partial class VoiceReadbackBridge
{
    private readonly IVoiceReadbackController? reviewer;
    private VoiceReadbackTicket? pending;
    private CancellationTokenSource? checking;

    private void Supersede()
    {
        pending = null;
        // Private veto only: no provider callbacks are registered on this token.
        checking?.Cancel();
    }

    private long generation = -1, generationFloor, lastSequence = -1;
    private string? sessionId;
    public SimulationControllerDriver Driver { get; }

    public VoiceReadbackBridge(FlightContinuityEngine session, ISimulationController? controller = null,
        RunwaySafetyGate? runway = null, DateTimeOffset? resumedAt = null)
    {
        Driver = new(session, controller, runway, resumedAt);
        reviewer = controller as IVoiceReadbackController;
    }

    public VoiceReadbackTicket? Capture(ClearanceRecord? displayed, long generation, DateTimeOffset now,
        string? sessionId = null)
    {
        if (generation < generationFloor) return null;
        generationFloor = generation;
        Supersede();
        if (sessionId is not null && (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 128))
            return null;
        if (generation != this.generation)
        {
            if (sessionId is not null && sessionId == this.sessionId) return null;
            this.generation = generation;
            this.sessionId = sessionId ?? Guid.NewGuid().ToString("N");
            lastSequence = -1;
        }
        if (sessionId is not null && sessionId != this.sessionId) return null;
        if (displayed is null || !Current(displayed, now)) return null;
        return pending = new(displayed, generation, this.sessionId!, now);
    }

    private bool Bound(VoiceReadbackTicket? ticket, long liveGeneration)
    {
        // Once the host has observed a newer channel a late callback cannot use
        // its former generation, even when no replacement was captured yet.
        if (liveGeneration > generationFloor)
        {
            generationFloor = liveGeneration;
            Supersede();
        }
        return ticket is not null && ReferenceEquals(ticket, pending) && liveGeneration == ticket.Generation;
    }

    private bool Current(ClearanceRecord issued, DateTimeOffset now)
    {
        var host = Driver.Automation;
        return ReferenceEquals(issued, host.Clearances.Current) &&
            issued.Status == ClearanceStatus.AwaitingReadback && host.Clearances.Connected &&
            !host.Handoffs.IsPending && issued.Owner == host.Handoffs.Owner &&
            issued.OwnerRevision == host.Handoffs.Id && issued.Phase == host.Session.Phase &&
            issued.IssuedAt <= now && now < issued.ExpiresAt;
    }

    public VoiceReadbackReply Submit(VoiceReadbackTicket? ticket, long generation,
        SpeechRecognitionResult result, Language language, DateTimeOffset now)
    {
        // The host generation is authoritative even on a partial. In a bound session
        // every update has its own sequence, as in ContinuousSpeechSession and VoiceTransport.
        if (!Bound(ticket, generation) || ticket is null ||
            result.SessionId != ticket.SessionId || result.Sequence <= lastSequence ||
            result.Timestamp < ticket.CapturedAt || result.Timestamp > now)
            return result.IsFinal ? Coordinate(language) : new(false, false, "");
        lastSequence = result.Sequence;
        // A partial advances ordering only. Never consume the ticket, prompt or reach Core.
        if (!result.IsFinal) return new(false, false, "");
        return Verify(ticket, generation, AviationPhraseParser.Parse(result), language, now);
    }

    /// <summary>Only for an explicit pilot text entry, never auto-filled from untrusted ASR/LLM text.</summary>
    public VoiceReadbackReply SubmitText(VoiceReadbackTicket? ticket, long generation, string text,
        Language language, DateTimeOffset now) =>
        Verify(ticket, generation, AviationPhraseParser.ParseText(text, language), language, now);

    private VoiceReadbackReply Verify(VoiceReadbackTicket? ticket, long generation,
        AviationPhrase? phrase, Language language, DateTimeOffset now)
    {
        if (!Bound(ticket, generation) || ticket is null ||
            !Enum.IsDefined(language) || now < ticket.CapturedAt) return Coordinate(language);
        pending = null;
        // A synchronous evidence provider can re-enter this serialized loop. A new
        // capture (even on this channel) or newer generation vetoes the old attempt.
        using var attempt = new CancellationTokenSource();
        checking = attempt;
        try { return Review(ticket.Issued, phrase, language, now, attempt.Token); }
        finally { checking = null; }
    }

    private VoiceReadbackReply Review(ClearanceRecord issued, AviationPhrase? phrase, Language language,
        DateTimeOffset now, CancellationToken superseded)
    {
        var control = Driver.Automation.Clearances;
        if (!Current(issued, now) || reviewer is null) return Coordinate(language);
        control.Refresh(now); // Stale source/route/reservation/seat? Do not even request an old repeat.
        if (superseded.IsCancellationRequested || !Current(issued, now)) return Coordinate(language);

        // Record equality covers Kind, Route, AltitudeFeet and Runway, including
        // nulls. Frequency, station and FL have no corresponding core fields. Never
        // invent a frequency assignment or silently substitute pressure level for feet.
        if (phrase?.Instruction is not { } echo ||
            !string.Equals(phrase.Callsign, control.Flight.Callsign, StringComparison.OrdinalIgnoreCase) ||
            echo != issued.Instruction || phrase.FlightLevel is not null ||
            phrase.Frequency is not null || phrase.Station is not null || phrase.Waypoint is not null)
        {
            var reply = Coordinate(language);
            OnMismatch(issued, phrase, language, now, ref reply);
            return superseded.IsCancellationRequested ? Coordinate(language) : reply;
        }

        OperationalContext? context;
        try { context = reviewer.ReviewReadback(control.Flight, issued, now); }
        catch (Exception) { return Coordinate(language); }
        if (superseded.IsCancellationRequested || context?.Authority != AuthorityMode.AuthorizedSimulation ||
            !Current(issued, now) || !control.TryReadback(issued.Id, phrase.Callsign, echo, context, now, superseded))
            return Coordinate(language);

        // ClearanceRecovery emits the authoritative acceptance on the next heartbeat.
        return new(true, false, "");
    }

    private static VoiceReadbackReply Coordinate(Language language) => new(false, false,
        language == Language.ChineseMandarin
            ? "本次复诵未确认，请与当前管制席核实有效指令，必要时重新申请。"
            : "Readback not confirmed. Verify current instructions with the controller; request reissue if necessary.");

    partial void OnMismatch(ClearanceRecord issued, AviationPhrase? phrase, Language language,
        DateTimeOffset now, ref VoiceReadbackReply reply);
}
