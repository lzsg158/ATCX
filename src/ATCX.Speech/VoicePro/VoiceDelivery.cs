namespace ATCX.Speech.VoicePro;

/// <summary>
/// Immutable receipt for an already displayed ATC text message, not a clearance. Audio
/// completion does not prove hearing; hearing does not prove a correct readback.
/// </summary>
public sealed record VoiceDelivery(long Id, long Generation, string Text,
    bool RequiresReadback, bool Emergency, bool Played = false, bool Heard = false, bool Retired = false)
{
    public bool TextDelivered => true;
    public bool IsPending => !Retired && (RequiresReadback || (Emergency && !Heard));
}

public sealed partial class VoiceTransport
{
    private readonly SortedDictionary<long, VoiceDelivery> _ledger = new();
    private long _highestId = -1;

    public IReadOnlyList<VoiceDelivery> Pending
    {
        get { lock (_gate) return _ledger.Values.Where(item => item.IsPending).ToArray(); }
    }

    public VoiceDelivery? Find(long id)
    {
        lock (_gate) return _ledger.GetValueOrDefault(id);
    }

    /// <summary>
    /// Register once from the ordered text sink. Use strictly increasing IDs for this flight,
    /// including across seat changes. Never drop unconfirmed priority items to free space.
    /// On exhaustion the host must retain text and reconcile with Core, not retry over voice.
    /// </summary>
    public VoiceDelivery? Publish(long id, string text, bool requiresReadback = false, bool emergency = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 8192) throw new ArgumentOutOfRangeException(nameof(text));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (id <= _highestId) return null;
            if (_ledger.Count >= _capacity)
            {
                var removable = _ledger.Values.FirstOrDefault(item => !item.IsPending);
                if (removable == null) throw new InvalidOperationException("Pending voice ledger full; retain ATC text.");
                _ledger.Remove(removable.Id);
            }
            var item = new VoiceDelivery(id, _generation, text, requiresReadback, emergency);
            _ledger.Add(id, item);
            _highestId = id;
            Diagnostics.Record(_generation, VoiceStage.Delivery, TimeSpan.Zero);
            return item;
        }
    }

    public bool MarkPlayed(long id, long generation)
    {
        lock (_gate)
        {
            if (_session == null || generation != _generation || !_ledger.TryGetValue(id, out var item) ||
                item.Generation != generation || item.Retired || item.Played) return false;
            _ledger[id] = item with { Played = true };
            return true;
        }
    }

    public bool ConfirmHeard(long id)
    {
        lock (_gate)
        {
            if (_disposed || !_ledger.TryGetValue(id, out var item) || item.Retired || item.Heard) return false;
            _ledger[id] = item with { Heard = true };
            return true;
        }
    }

    /// <summary>Only the holder of Core state decides which requests are satisfied or no longer valid.</summary>
    public void Retire(long id)
    {
        lock (_gate)
            if (!_disposed && _ledger.TryGetValue(id, out var item)) _ledger[id] = item with { Retired = true };
    }
}
