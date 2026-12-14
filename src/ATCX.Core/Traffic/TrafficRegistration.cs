using ATCX.Core.Acc;

namespace ATCX.Core.Traffic;

[Flags]
public enum TrafficAccess { Positions = 1, Evidence = 2, NativeLink = 4 }

/// <summary>Issued once, to the creator of a picture. Never hand this to a provider.</summary>
public sealed class TrafficRegistry
{
    internal TrafficPicture Picture { get; }
    internal TrafficRegistry(TrafficPicture picture) => Picture = picture;

    public TrafficProvider Register(string name, AccTrafficSource source, TrafficAccess access) =>
        Picture.Register(name, source, access);

    public bool Revoke(TrafficProvider provider) => Picture.Revoke(provider);
}

/// <summary>Opaque, process-local capability. Object identity, not the name, authorizes a write.</summary>
public sealed class TrafficProvider
{
    public string Name { get; }
    public AccTrafficSource Source { get; }
    internal TrafficAccess Access { get; }
    internal TrafficProvider(string name, AccTrafficSource source, TrafficAccess access) =>
        (Name, Source, Access) = (name, source, access);
}

/// <summary>A trusted native callback captures this before starting asynchronous work.</summary>
public sealed class TrafficObservation
{
    internal TrafficProvider Provider { get; }
    internal TrafficPicture.SimConnectSession Session { get; }
    internal TrafficSample Fix { get; }
    public string TrackId => Fix.Track.TrackId;
    public string Callsign => Fix.Track.Callsign;
    public DateTimeOffset ObservedAt => Fix.Track.UpdatedAtUtc;

    internal TrafficObservation(TrafficProvider provider, TrafficPicture.SimConnectSession session, TrafficSample fix) =>
        (Provider, Session, Fix) = (provider, session, fix);
}

public sealed partial class TrafficPicture
{
    private readonly Dictionary<string, TrafficProvider> registrations = new(Ids);
    private readonly Dictionary<string, Dictionary<TrafficProvider, TrafficEvidence>> evidence = new(Ids);

    public TrafficPicture(out TrafficRegistry registry, TimeProvider? clock = null) : this(clock) =>
        registry = new TrafficRegistry(this);

    internal TrafficProvider Register(string name, AccTrafficSource source, TrafficAccess access)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        const TrafficAccess all = TrafficAccess.Positions | TrafficAccess.Evidence | TrafficAccess.NativeLink;
        if (name != name.Trim() || name.Any(char.IsControl) || Ids.Equals(name, Native) ||
            name.StartsWith("SimConnect.", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid or reserved traffic provider.", nameof(name));
        if (source is not (AccTrafficSource.AiAircraft or AccTrafficSource.MultiplayerAircraft))
            throw new ArgumentOutOfRangeException(nameof(source));
        if (access == 0 || (access & ~all) != 0 ||
            (access.HasFlag(TrafficAccess.NativeLink) && !access.HasFlag(TrafficAccess.Positions)))
            throw new ArgumentOutOfRangeException(nameof(access));
        lock (gate)
        {
            var provider = new TrafficProvider(name, source, access);
            registrations.Add(name, provider);
            return provider;
        }
    }

    // All validation and subsequent mutation share the snapshot lock.
    private bool Registered(TrafficProvider? provider) => provider != null &&
        registrations.TryGetValue(provider.Name, out var registered) && ReferenceEquals(registered, provider);

    internal bool Revoke(TrafficProvider provider)
    {
        lock (gate)
        {
            if (!Registered(provider)) return false;
            registrations.Remove(provider.Name);
            feeds.Remove(provider.Name);
            foreach (var group in evidence.Values) group.Remove(provider);
            var now = time.GetUtcNow();
            Reconcile(now, now);
            return true;
        }
    }

    private TrafficObservation? Capture(SimConnectSession session, TrafficProvider provider, string id)
    {
        lock (gate)
        {
            if (!ReferenceEquals(session, currentSession) || !Registered(provider) ||
                (provider.Access & (TrafficAccess.Evidence | TrafficAccess.NativeLink)) == 0 ||
                string.IsNullOrWhiteSpace(id) || !feeds.TryGetValue(Native, out var native) ||
                !native.Rows.TryGetValue(id, out var fix) || fix.MotionSuspect ||
                !TrafficAttribution.Fresh(fix.Track.UpdatedAtUtc, time.GetUtcNow())) return null;
            return new(provider, session, fix);
        }
    }

    private bool Current(TrafficProvider provider, TrafficObservation? observation, DateTimeOffset now) =>
        observation != null && ReferenceEquals(provider, observation.Provider) &&
        ReferenceEquals(currentSession, observation.Session) &&
        feeds.TryGetValue(Native, out var native) && native.Rows.TryGetValue(observation.TrackId, out var fix) &&
        ReferenceEquals(fix, observation.Fix) && TrafficAttribution.Fresh(observation.ObservedAt, now);

    /// <summary>One assertion per registered provider and native observation. Never renews a position.</summary>
    public bool TryPublishEvidence(TrafficProvider? provider, TrafficObservation? observation, TrafficEvidence? claim)
    {
        lock (gate)
        {
            if (provider == null || observation == null || claim == null || !Registered(provider) ||
                !provider.Access.HasFlag(TrafficAccess.Evidence) || !Current(provider, observation, time.GetUtcNow()) ||
                claim.Provider != provider.Name || claim.Source != provider.Source ||
                claim.TrackId != observation.TrackId || claim.Callsign != observation.Callsign ||
                claim.ObservedAt != observation.ObservedAt) return false;
            if (!evidence.TryGetValue(observation.TrackId, out var group))
                evidence.Add(observation.TrackId, group = new());
            if (group.TryGetValue(provider, out var last) && last.ObservedAt >= claim.ObservedAt) return false;
            group[provider] = claim;
            return true;
        }
    }

    /// <summary>Validate the whole provider frame before replacing any positions.</summary>
    public bool TryReplaceProvider(TrafficProvider? provider, DateTimeOffset stamp, IReadOnlyList<TrafficSample> rows)
    {
        if (provider == null || rows == null) return false;
        var frame = rows.ToArray();
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (!Registered(provider) || !provider.Access.HasFlag(TrafficAccess.Positions) ||
                !TrafficAttribution.Fresh(stamp, now) || stamp <= sessionFloor ||
                (feeds.TryGetValue(provider.Name, out var old) && stamp <= old.Stamp)) return false;
            foreach (var row in frame)
            {
                if (row?.Track is not { } track || !Valid(track) || string.IsNullOrWhiteSpace(track.TrackId) ||
                    row.AiTrafficState != null || track.UpdatedAtUtc > stamp || track.UpdatedAtUtc <= sessionFloor ||
                    !TrafficAttribution.Fresh(track.UpdatedAtUtc, now) ||
                    (track.Source != AccTrafficSource.UnclassifiedAircraft && track.Source != provider.Source)) return false;
                if (row.LinkedSimObjectId is uint id)
                {
                    if (id == 0 || !provider.Access.HasFlag(TrafficAccess.NativeLink) ||
                        row.Binding is not { } binding || !Current(provider, binding, now) ||
                        binding.TrackId != $"SIM-{id}" || binding.Callsign != track.Callsign ||
                        track.UpdatedAtUtc < binding.ObservedAt ||
                        (old != null && binding.ObservedAt <= old.Stamp) ||
                        (binding.Fix.AircraftModel != null && row.AircraftModel != null &&
                         !Ids.Equals(binding.Fix.AircraftModel, row.AircraftModel))) return false;
                }
                else if (row.Binding != null) return false;
            }
            return Replace(provider.Name, stamp, frame);
        }
    }

    private void RetireIdentity(string id)
    {
        evidence.Remove(id);
        DetachLinks(id);
    }
}
