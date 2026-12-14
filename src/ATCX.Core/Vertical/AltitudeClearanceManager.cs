namespace ATCX.Core.Vertical;

public enum AltitudeClearanceState
{
    Active,
    Expired,
    Revoked,
    Superseded
}

public enum AltitudeClearanceOperationStatus
{
    Success,
    InvalidInput,
    AlreadyActive,
    NotFound,
    NotActive,
    VersionConflict
}

public sealed record AltitudeClearance(
    Guid Id,
    string Callsign,
    string ControllerPosition,
    double ClearedAltitudeFeet,
    int Revision,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? RevokedAtUtc,
    AltitudeClearanceState State);

public sealed record AltitudeClearanceOperationResult(
    AltitudeClearanceOperationStatus Status,
    AltitudeClearance? Clearance,
    string Message)
{
    public bool Succeeded => Status == AltitudeClearanceOperationStatus.Success;
}

/// <summary>
/// Thread-safe, in-memory lifecycle manager for explicit ATC altitude clearances.
/// This component records and validates clearances; it never issues aircraft commands.
/// Callers must provide UTC-normalized effective times so expiry behavior is deterministic.
/// </summary>
public sealed class AltitudeClearanceManager
{
    private const double MinimumAltitudeFeet = -2000;
    private const double MaximumAltitudeFeet = 60000;

    private readonly object _gate = new();
    private readonly Dictionary<Guid, AltitudeClearance> _records = new();
    private readonly Dictionary<Guid, List<AltitudeClearance>> _history = new();
    private readonly Dictionary<string, Guid> _currentByCallsign = new(StringComparer.OrdinalIgnoreCase);

    public AltitudeClearanceOperationResult Issue(
        string callsign,
        string controllerPosition,
        double clearedAltitudeFeet,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        if (!ValidIdentity(callsign, controllerPosition) ||
            !ValidAltitude(clearedAltitudeFeet) ||
            !ValidUtc(issuedAtUtc) ||
            !ValidUtc(expiresAtUtc) ||
            expiresAtUtc <= issuedAtUtc)
            return Failure(AltitudeClearanceOperationStatus.InvalidInput, "呼号、管制席位、高度或许可有效时间无效。");

        lock (_gate)
        {
            var key = NormalizeCallsign(callsign);
            if (_currentByCallsign.TryGetValue(key, out var currentId) &&
                _records.TryGetValue(currentId, out var current) &&
                current.State == AltitudeClearanceState.Active &&
                current.ExpiresAtUtc > issuedAtUtc)
                return Result(AltitudeClearanceOperationStatus.AlreadyActive, current,
                    "该航班已有有效许可；请使用修改操作，不得创建相互冲突的并行许可。");

            if (_currentByCallsign.TryGetValue(key, out currentId) &&
                _records.TryGetValue(currentId, out current) &&
                current.State == AltitudeClearanceState.Active)
            {
                current = current with { State = AltitudeClearanceState.Expired };
                _records[currentId] = current;
                _history[currentId].Add(current);
            }

            var clearance = new AltitudeClearance(
                Guid.NewGuid(), callsign.Trim(), controllerPosition.Trim(),
                clearedAltitudeFeet, 1, issuedAtUtc.ToUniversalTime(),
                expiresAtUtc.ToUniversalTime(), null, AltitudeClearanceState.Active);
            _records.Add(clearance.Id, clearance);
            _history.Add(clearance.Id, new List<AltitudeClearance> { clearance });
            _currentByCallsign[key] = clearance.Id;
            return Result(AltitudeClearanceOperationStatus.Success, clearance, "管制许可高度已创建。");
        }
    }

    public AltitudeClearanceOperationResult Amend(
        Guid clearanceId,
        int expectedRevision,
        double newClearedAltitudeFeet,
        DateTimeOffset amendedAtUtc,
        DateTimeOffset? newExpiresAtUtc = null)
    {
        if (clearanceId == Guid.Empty || expectedRevision < 1 ||
            !ValidAltitude(newClearedAltitudeFeet) || !ValidUtc(amendedAtUtc) ||
            (newExpiresAtUtc is DateTimeOffset expiry &&
             (!ValidUtc(expiry) || expiry <= amendedAtUtc)))
            return Failure(AltitudeClearanceOperationStatus.InvalidInput, "许可编号、版本、高度或修改时间无效。");

        lock (_gate)
        {
            if (!_records.TryGetValue(clearanceId, out var current))
                return Failure(AltitudeClearanceOperationStatus.NotFound, "未找到指定许可。");
            if (current.Revision != expectedRevision)
                return Result(AltitudeClearanceOperationStatus.VersionConflict, current,
                    "许可版本已变化；拒绝使用旧版本覆盖当前许可。");
            if (current.State != AltitudeClearanceState.Active ||
                current.ExpiresAtUtc <= amendedAtUtc)
            {
                if (current.State == AltitudeClearanceState.Active)
                {
                    current = current with { State = AltitudeClearanceState.Expired };
                    _records[clearanceId] = current;
                    _history[clearanceId].Add(current);
                }
                return Result(AltitudeClearanceOperationStatus.NotActive, current,
                    "许可已撤销或过期，不能修改。");
            }

            var amended = current with
            {
                ClearedAltitudeFeet = newClearedAltitudeFeet,
                Revision = current.Revision + 1,
                ExpiresAtUtc = (newExpiresAtUtc ?? current.ExpiresAtUtc).ToUniversalTime()
            };
            if (amended.ExpiresAtUtc <= amendedAtUtc)
                return Result(AltitudeClearanceOperationStatus.InvalidInput, current,
                    "修改后的许可到期时间必须晚于修改时间。");

            _records[clearanceId] = amended;
            _history[clearanceId].Add(amended);
            return Result(AltitudeClearanceOperationStatus.Success, amended, "管制许可高度已修改，版本号已递增。");
        }
    }

    public AltitudeClearanceOperationResult Revoke(
        Guid clearanceId,
        int expectedRevision,
        DateTimeOffset revokedAtUtc)
    {
        if (clearanceId == Guid.Empty || expectedRevision < 1 || !ValidUtc(revokedAtUtc))
            return Failure(AltitudeClearanceOperationStatus.InvalidInput, "许可编号、版本或撤销时间无效。");

        lock (_gate)
        {
            if (!_records.TryGetValue(clearanceId, out var current))
                return Failure(AltitudeClearanceOperationStatus.NotFound, "未找到指定许可。");
            if (current.Revision != expectedRevision)
                return Result(AltitudeClearanceOperationStatus.VersionConflict, current,
                    "许可版本已变化；拒绝使用旧版本撤销当前许可。");
            if (current.State != AltitudeClearanceState.Active ||
                current.ExpiresAtUtc <= revokedAtUtc)
            {
                if (current.State == AltitudeClearanceState.Active)
                {
                    current = current with { State = AltitudeClearanceState.Expired };
                    _records[clearanceId] = current;
                }
                return Result(AltitudeClearanceOperationStatus.NotActive, current,
                    "许可已撤销或过期，无需再次撤销。");
            }

            var revoked = current with
            {
                State = AltitudeClearanceState.Revoked,
                RevokedAtUtc = revokedAtUtc.ToUniversalTime(),
                Revision = current.Revision + 1
            };
            _records[clearanceId] = revoked;
            _history[clearanceId].Add(revoked);
            if (_currentByCallsign.TryGetValue(NormalizeCallsign(current.Callsign), out var activeId) &&
                activeId == clearanceId)
                _currentByCallsign.Remove(NormalizeCallsign(current.Callsign));

            return Result(AltitudeClearanceOperationStatus.Success, revoked, "管制许可已撤销。");
        }
    }

    public AltitudeClearance? GetActive(string callsign, DateTimeOffset atUtc)
    {
        if (string.IsNullOrWhiteSpace(callsign) || !ValidUtc(atUtc))
            return null;

        lock (_gate)
        {
            var key = NormalizeCallsign(callsign);
            if (!_currentByCallsign.TryGetValue(key, out var id) ||
                !_records.TryGetValue(id, out var current))
                return null;

            if (current.State == AltitudeClearanceState.Active &&
                current.ExpiresAtUtc <= atUtc)
            {
                current = current with { State = AltitudeClearanceState.Expired };
                _records[id] = current;
                _history[id].Add(current);
                _currentByCallsign.Remove(key);
                return null;
            }

            return current.State == AltitudeClearanceState.Active ? current : null;
        }
    }

    public IReadOnlyList<AltitudeClearance> GetHistory(string callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign))
            return Array.Empty<AltitudeClearance>();

        lock (_gate)
        {
            return _history.Values
                .SelectMany(x => x)
                .Where(x => string.Equals(x.Callsign, callsign.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.IssuedAtUtc)
                .ThenBy(x => x.Revision)
                .ToArray();
        }
    }

    private static bool ValidIdentity(string callsign, string controller) =>
        !string.IsNullOrWhiteSpace(callsign) && callsign.Trim().Length <= 32 &&
        !string.IsNullOrWhiteSpace(controller) && controller.Trim().Length <= 32;

    private static bool ValidAltitude(double altitude) =>
        double.IsFinite(altitude) && altitude >= MinimumAltitudeFeet && altitude <= MaximumAltitudeFeet;

    private static bool ValidUtc(DateTimeOffset value) => value.Offset == TimeSpan.Zero;

    private static string NormalizeCallsign(string callsign) => callsign.Trim().ToUpperInvariant();

    private static AltitudeClearanceOperationResult Failure(
        AltitudeClearanceOperationStatus status, string message) => new(status, null, message);

    private static AltitudeClearanceOperationResult Result(
        AltitudeClearanceOperationStatus status, AltitudeClearance clearance, string message) =>
        new(status, clearance, message);
}
