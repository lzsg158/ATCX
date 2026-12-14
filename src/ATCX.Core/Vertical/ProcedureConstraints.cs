using System.Globalization;
using ATCX.Core.Continuity;

namespace ATCX.Core.Vertical;

/// <summary>One selection at the current crossing. Index is zero-based; fix names can repeat.</summary>
public sealed record ActiveProcedureLeg(ProcedureEvidence Planned, ProcedureEvidence Aircraft, int FixIndex,
    int? RouteStart = null, string? Transition = null);

/// <summary>
/// Normalized ATCX adapter fields, not ARINC, free text or chart interpretation.
/// AT:5000FT, MIN:5000FT, MAX:210KT, BETWEEN:5000FT:6000FT. Speed is IAS only.
/// A null dimension means no restriction in that dimension; a malformed one invalidates the crossing.
/// </summary>
public sealed record PublishedProcedureLimit(ProcedureEvidence Procedure, int FixIndex,
    RouteFixEvidence Fix, string? Altitude, string? IndicatedSpeed);

public sealed record VerifiedProcedureCrossing(FlightIdentity Flight, string Source, string Revision,
    DateTimeOffset VerifiedAt, DateTimeOffset ExpiresAt, bool IsSynthetic,
    IReadOnlyList<PublishedProcedureLimit> Rows, ProcedureCrossingObservation? Observation = null);

/// <summary>
/// Trusted host boundary. Independently verify authorization, cycle currency, version, geometry,
/// and all restrictions co-applicable at this crossing. For live use, attest the actual crossing
/// on this frame in Observation. Return null if any check is unavailable.
/// Never construct this authority from an OFP, pilot report or matching labels. No default source.
/// </summary>
public interface IProcedureConstraintSource
{
    VerifiedProcedureCrossing? Resolve(FlightIdentity flight, DateTimeOffset now);
}

public enum ProcedureConstraintStatus { Unavailable, Unverified, AiracMismatch, InvalidRestriction, Conflict, Verified }

/// <summary>Read-only crossing limits for observation. Not a clearance, target or command.</summary>
public sealed class ProcedureConstraintResult
{
    private readonly ProcedureCrossingObservation? observation;

    public ProcedureConstraintStatus Status { get; }
    public bool IsVerified => Status == ProcedureConstraintStatus.Verified;
    public string Message { get; }
    public string? Cycle { get; }
    public string? Source { get; }
    public string? Revision { get; }
    public string? FixIdent { get; }
    public bool IsSynthetic { get; }
    public DateTimeOffset? VerifiedAt { get; }
    public DateTimeOffset? ExpiresAt { get; }
    public int? MinAltitudeFeet { get; }
    public int? MaxAltitudeFeet { get; }
    public int? MinSpeedKnots { get; }
    public int? MaxSpeedKnots { get; }

    internal ProcedureConstraintResult(ProcedureConstraintStatus status, string reason)
    {
        Status = status;
        Message = reason + "；不推定限制或许可，请报告位置、高度和空速并协调核对。";
    }

    internal ProcedureConstraintResult(VerifiedProcedureCrossing crossing, ProcedureCrossingObservation? observation,
        string cycle, string fix, int? minFeet, int? maxFeet, int? minKnots, int? maxKnots)
    {
        this.observation = observation;
        Status = ProcedureConstraintStatus.Verified;
        Cycle = cycle;
        Source = crossing.Source;
        Revision = crossing.Revision;
        FixIdent = fix;
        VerifiedAt = crossing.VerifiedAt;
        ExpiresAt = crossing.ExpiresAt;
        IsSynthetic = crossing.IsSynthetic;
        Message = (IsSynthetic ? "合成训练数据：" : "") + "当前过点限制已核验，仅监控，不构成许可。";
        (MinAltitudeFeet, MaxAltitudeFeet) = (minFeet, maxFeet);
        (MinSpeedKnots, MaxSpeedKnots) = (minKnots, maxKnots);
    }

    // A numeric intersection without live evidence is useful for inspection only.
    public bool Applies(ProcedureCrossingObservation? current) =>
        IsVerified && observation is not null && observation.Matches(current);

    public bool AllowsAltitude(double feet) => IsVerified && feet is >= -2000 and <= 60000 &&
        !(feet < MinAltitudeFeet || feet > MaxAltitudeFeet);

    public bool AllowsSpeed(double indicatedKnots) => IsVerified && indicatedKnots is > 0 and <= 1500 &&
        !(indicatedKnots < MinSpeedKnots || indicatedKnots > MaxSpeedKnots);
}

public static class ProcedureConstraints
{
    /// <summary>Verify a single observed crossing. The host must resolve again on each frame.</summary>
    public static ProcedureConstraintResult Evaluate(ProcedureCrossingObservation? observation,
        IProcedureConstraintSource? source)
    {
        if (observation?.Snapshot() is not { } current)
            return new(ProcedureConstraintStatus.Unverified, "缺少当前过点、航段或航路版本证据");
        return EvaluateCore(current.Frame.Flight, current.Frame.Navigation, current.Fix,
            current.Legs, source, current.Frame.EvaluatedAt, current);
    }

    /// <summary>Check numerical bounds only. This unbound result never applies to live telemetry.</summary>
    public static ProcedureConstraintResult Evaluate(FlightIdentity flight, NavigationEvidence? navigation,
        RouteFixEvidence? fix, IReadOnlyList<ActiveProcedureLeg>? legs,
        IProcedureConstraintSource? source, DateTimeOffset now) =>
        EvaluateCore(flight, navigation, fix, legs, source, now, null);

    private static ProcedureConstraintResult EvaluateCore(FlightIdentity flight, NavigationEvidence? navigation,
        RouteFixEvidence? fix, IReadOnlyList<ActiveProcedureLeg>? legs, IProcedureConstraintSource? source,
        DateTimeOffset now, ProcedureCrossingObservation? observation)
    {
        if (flight is null || string.IsNullOrWhiteSpace(flight.Callsign) ||
            string.IsNullOrWhiteSpace(flight.Aircraft) || navigation is null || fix is null ||
            legs is not { Count: 1 or 2 })
            return new(ProcedureConstraintStatus.Unavailable, "缺少航班、导航、过点或程序信息");
        if (navigation.Compare(flight) != NavigationMode.MatchingLabels)
            return new(ProcedureConstraintStatus.AiracMismatch, "计划和机载 AIRAC 缺失、无效、不一致或航路不符");

        var selected = new Dictionary<ProcedureKind, ActiveProcedureLeg>();
        foreach (var leg in legs)
        {
            if (leg?.Planned is not { } plan ||
                plan.Kind is not (ProcedureKind.Star or ProcedureKind.Approach) ||
                !selected.TryAdd(plan.Kind, leg) || plan.TransitionFixes is not { Count: > 0 and <= 256 } ||
                leg.FixIndex < 0 || leg.FixIndex >= plan.TransitionFixes.Count ||
                !ProcedureCompatibility.Same(plan.TransitionFixes[leg.FixIndex], fix.Ident) ||
                !ProcedureCompatibility.Same(plan.NavigationCycle, navigation.PlanCycle) ||
                !Matches(plan, leg.Aircraft))
                return new(ProcedureConstraintStatus.Unverified, "程序、跑道、AIRAC 或过点顺序不符");
        }
        if (selected.Count == 2)
        {
            var star = selected[ProcedureKind.Star].Planned;
            if (!Matches(star, star with { Runway = selected[ProcedureKind.Approach].Planned.Runway }))
                return new(ProcedureConstraintStatus.Conflict, "STAR 与进近跑道冲突");
        }

        VerifiedProcedureCrossing? crossing;
        try { crossing = source?.Resolve(flight, now); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            return new(ProcedureConstraintStatus.Unavailable, "程序核验来源暂不可用");
        }
        if (crossing is null || crossing.Flight != flight || crossing.VerifiedAt == default ||
            crossing.VerifiedAt > now || now >= crossing.ExpiresAt ||
            string.IsNullOrWhiteSpace(crossing.Source) || string.IsNullOrWhiteSpace(crossing.Revision) ||
            crossing.Rows is not { Count: > 0 and <= 64 })
            return new(ProcedureConstraintStatus.Unverified, "没有适用、有效且可追溯的程序核验记录");

        if (observation is not null && (observation.Source != crossing.Source ||
            observation.Revision != crossing.Revision || !observation.Matches(crossing.Observation)))
            return new(ProcedureConstraintStatus.Unverified, "过点、来源、航段或航路版本与核验记录不符");

        var covered = new HashSet<ProcedureKind>();
        var altitude = new Bounds();
        var speed = new Bounds();
        foreach (var row in crossing.Rows)
        {
            if (row?.Procedure is null || !selected.TryGetValue(row.Procedure.Kind, out var leg) ||
                row.FixIndex != leg.FixIndex || !Matches(leg.Planned, row.Procedure) ||
                NavigationFixIdentity.Compare(fix, row.Fix).Status != FixIdentityStatus.VerifiedSame)
                return new(ProcedureConstraintStatus.Unverified, "核验记录与当前程序、AIRAC 或航点身份不符");
            covered.Add(row.Procedure.Kind);
            if ((row.Altitude is null && row.IndicatedSpeed is null) ||
                !altitude.Intersect(row.Altitude, "FT", -2000, 60000) ||
                !speed.Intersect(row.IndicatedSpeed, "KT", 1, 1500))
                return new(ProcedureConstraintStatus.InvalidRestriction, "高度或指示空速限制格式、单位或范围无效");
            if (altitude.Min > altitude.Max || speed.Min > speed.Max)
                return new(ProcedureConstraintStatus.Conflict, "同一过点的高度或指示空速限制冲突");
        }
        if (covered.Count != selected.Count)
            return new(ProcedureConstraintStatus.Unverified, "当前过点的程序限制核验不完整");
        return new(crossing, observation, navigation.PlanCycle!, fix.Ident, altitude.Min, altitude.Max, speed.Min, speed.Max);
    }

    internal static bool Matches(ProcedureEvidence plan, ProcedureEvidence? other) =>
        other?.TransitionFixes is { Count: > 0 and <= 256 } &&
        ProcedureCompatibility.Compare(plan, other).Status == ProcedureComparisonStatus.MatchingLabelsOnly;

    private sealed class Bounds
    {
        public int? Min { get; private set; }
        public int? Max { get; private set; }

        public bool Intersect(string? text, string unit, int floor, int ceiling)
        {
            if (text is null) return true;
            if (text.Length > 40) return false;
            var fields = text.Split(':');
            if (fields.Length != (fields[0] == "BETWEEN" ? 3 : 2) ||
                !Parse(fields[1], out var low))
                return false;
            var high = low;
            if (fields[0] == "BETWEEN" && (!Parse(fields[2], out high) || low > high)) return false;
            if (fields[0] is not ("AT" or "MIN" or "MAX" or "BETWEEN")) return false;
            if (fields[0] != "MAX" && (Min is null || low > Min)) Min = low;
            if (fields[0] != "MIN" && (Max is null || high < Max)) Max = high;
            return true;

            bool Parse(string field, out int value)
            {
                value = 0;
                if (!field.EndsWith(unit, StringComparison.Ordinal)) return false;
                var number = field.AsSpan(0, field.Length - unit.Length);
                return int.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
                    && value >= floor && value <= ceiling &&
                    number.SequenceEqual(value.ToString(CultureInfo.InvariantCulture));
            }
        }
    }
}
