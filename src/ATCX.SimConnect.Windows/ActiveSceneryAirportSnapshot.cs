using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ATCX.SimConnect.Windows;

public enum AirportFacilityStatus { CapturedUnverified, Incomplete, Unsupported, SourceChanged, Timeout }
public enum AirportFacilityKind : uint
{
    Airport = 0, Runway = 1, Frequency = 3, Approach = 5, Departure = 10, Arrival = 11,
    TaxiPoint = 14, TaxiParking = 15, TaxiPath = 16, TaxiName = 17
}
public sealed record AirportFacilityRunway(double Latitude, double Longitude, float Heading, float LengthMetres,
    float WidthMetres, int Primary, int PrimaryDesignator, int Secondary, int SecondaryDesignator);
public sealed record AirportFacilityPoint(int Type, int Orientation, float BiasXMetres, float BiasZMetres)
{
    public bool IsHoldShort => Type is 2 or 4 or 5 or 6;
}
public sealed record AirportFacilityPath(int Type, int Start, int End, uint NameIndex, float WidthMetres,
    int RunwayNumber, int RunwayDesignator);
public sealed record AirportFacilityParking(int Type, int Name, int Suffix, uint Number, float Heading,
    float RadiusMetres, float BiasXMetres, float BiasZMetres);
public sealed record AirportFacilityFrequency(int Type, int Hertz, string Name);
public sealed record AirportFacilityApproach(int Type, int Suffix, int RunwayNumber, int RunwayDesignator);

// Indices refer to this capture alone. Neither topology nor a path label proves
// that a hold protects a particular strip, or that a vehicle can safely traverse it.
public sealed record FacilityRunwayLink(int PathIndex, int? RunwayIndex);
public sealed record FacilityGroundDiagnostics(
    IReadOnlyList<FacilityRunwayLink> RunwayLinks,
    IReadOnlyList<int> HoldPointIndices,
    IReadOnlyList<int> ParkingIndicesWithoutHoldConnection)
{
    internal static FacilityGroundDiagnostics Inspect(ActiveSceneryAirportSnapshot capture)
    {
        // Do not choose the nearest runway or break duplicate designators by row order.
        var ends = new Dictionary<(int, int), int?>();
        void Register(int number, int designator, int index)
        {
            if (number == 0) return;
            if (!ends.TryAdd((number, designator), index)) ends[(number, designator)] = null;
        }
        for (int i = 0; i < capture.Runways.Count; i++)
        {
            var runway = capture.Runways[i];
            Register(runway.Primary, runway.PrimaryDesignator, i);
            Register(runway.Secondary, runway.SecondaryDesignator, i);
        }

        // Undirected connectivity only. Flood from the hold points along TAXI and PATH.
        // RUNWAY, PARKING, CLOSED, road, vehicle and painted lines are never shortcuts.
        var links = new List<FacilityRunwayLink>();
        var points = capture.TaxiPoints;
        var graph = new List<int>?[points.Count];
        for (int i = 0; i < capture.TaxiPaths.Count; i++)
        {
            var edge = capture.TaxiPaths[i];
            if (edge.Type == 2)
                links.Add(new(i, ends.GetValueOrDefault((edge.RunwayNumber, edge.RunwayDesignator))));
            if (edge.Type is not (1 or 4) || edge.WidthMetres <= 0 ||
                points[edge.Start].Type == 0 || points[edge.End].Type == 0) continue;
            (graph[edge.Start] ??= []).Add(edge.End);
            (graph[edge.End] ??= []).Add(edge.Start);
        }
        var holds = Enumerable.Range(0, points.Count).Where(i => points[i].IsHoldShort).ToArray();
        var reached = new bool[points.Count];
        var queue = new Queue<int>(holds);
        foreach (var hold in holds) reached[hold] = true;
        while (queue.TryDequeue(out var point))
        {
            if (graph[point] is not { } neighbors) continue;
            foreach (var next in neighbors)
                if (!reached[next]) { reached[next] = true; queue.Enqueue(next); }
        }
        // Use the decoder's point -> parking layout. A stand is a terminal,
        // never a bridge between otherwise disconnected taxiway components.
        var connected = new bool[capture.Parking.Count];
        foreach (var edge in capture.TaxiPaths)
            if (edge.Type == 3 && edge.WidthMetres > 0 && reached[edge.Start])
                connected[edge.End] = true;

        return new(links.AsReadOnly(), Array.AsReadOnly(holds),
            Array.AsReadOnly(Enumerable.Range(0, connected.Length).Where(i => !connected[i]).ToArray()));
    }
}

// A complete SDK response is evidence of what SimConnect returned, not a verified visual scenery match.
// No public constructor or conversion from catalogs, CSV, or an exported JSON file.
public sealed class ActiveSceneryAirportSnapshot
{
    internal ActiveSceneryAirportSnapshot(string icao, double latitude, double longitude, long generation,
        uint request, DateTimeOffset at, string fingerprint, IReadOnlyDictionary<AirportFacilityKind, byte[][]> data)
    {
        Icao = icao; Latitude = latitude; Longitude = longitude; Generation = generation;
        RequestId = request; CapturedAtUtc = at; Fingerprint = fingerprint;
        Runways = Freeze(data[AirportFacilityKind.Runway], b => new AirportFacilityRunway(
            FacilityCapture.F64(b,0),FacilityCapture.F64(b,8),FacilityCapture.F32(b,16),FacilityCapture.F32(b,20),
            FacilityCapture.F32(b,24),FacilityCapture.I32(b,28),FacilityCapture.I32(b,32),FacilityCapture.I32(b,36),FacilityCapture.I32(b,40)));
        TaxiPoints = Freeze(data[AirportFacilityKind.TaxiPoint], b => new AirportFacilityPoint(
            FacilityCapture.I32(b,0),FacilityCapture.I32(b,4),FacilityCapture.F32(b,8),FacilityCapture.F32(b,12)));
        TaxiPaths = Freeze(data[AirportFacilityKind.TaxiPath], b => new AirportFacilityPath(
            FacilityCapture.I32(b,0),FacilityCapture.I32(b,4),FacilityCapture.I32(b,8),FacilityCapture.U32(b,12),
            FacilityCapture.F32(b,16),FacilityCapture.I32(b,20),FacilityCapture.I32(b,24)));
        Parking = Freeze(data[AirportFacilityKind.TaxiParking], b => new AirportFacilityParking(
            FacilityCapture.I32(b,0),FacilityCapture.I32(b,4),FacilityCapture.I32(b,8),FacilityCapture.U32(b,12),
            FacilityCapture.F32(b,16),FacilityCapture.F32(b,20),FacilityCapture.F32(b,24),FacilityCapture.F32(b,28)));
        TaxiNames = Freeze(data[AirportFacilityKind.TaxiName], FacilityCapture.DisplayText);
        Frequencies = Freeze(data[AirportFacilityKind.Frequency], b => new AirportFacilityFrequency(
            FacilityCapture.I32(b,0),FacilityCapture.I32(b,4),FacilityCapture.DisplayText(b[8..])));
        Arrivals = Freeze(data[AirportFacilityKind.Arrival], FacilityCapture.DisplayText);
        Departures = Freeze(data[AirportFacilityKind.Departure], FacilityCapture.DisplayText);
        Approaches = Freeze(data[AirportFacilityKind.Approach], b => new AirportFacilityApproach(
            FacilityCapture.I32(b,0),FacilityCapture.I32(b,4),FacilityCapture.I32(b,8),FacilityCapture.I32(b,12)));
        GroundDiagnostics = FacilityGroundDiagnostics.Inspect(this);
    }
    public FacilityGroundDiagnostics GroundDiagnostics { get; }
    // Independent hand-check of coverage in addition to the digest over exact raw rows.
    public string GroundReviewCounts => FormattableString.Invariant(
        $"{Runways.Count}/{TaxiPoints.Count}/{TaxiPaths.Count}/{Parking.Count}/{GroundDiagnostics.HoldPointIndices.Count}");
    private static IReadOnlyList<T> Freeze<T>(byte[][] rows, Func<byte[],T> project) =>
        Array.AsReadOnly(rows.Select(project).ToArray());

    public string Icao { get; }
    public double Latitude { get; }
    public double Longitude { get; }
    public long Generation { get; }
    public uint RequestId { get; }
    public DateTimeOffset CapturedAtUtc { get; }
    public string Fingerprint { get; }
    public string Source => "SIMCONNECT_FACILITY_DIAGNOSTIC";
    public string? VerifiedSceneryPackage => null;
    public bool OperationallyVerified => false;
    public IReadOnlyList<AirportFacilityRunway> Runways { get; }
    public IReadOnlyList<AirportFacilityPoint> TaxiPoints { get; }
    public IReadOnlyList<AirportFacilityPath> TaxiPaths { get; }
    public IReadOnlyList<AirportFacilityParking> Parking { get; }
    public IReadOnlyList<string> TaxiNames { get; }
    public IReadOnlyList<AirportFacilityFrequency> Frequencies { get; }
    public IReadOnlyList<string> Arrivals { get; }
    public IReadOnlyList<string> Departures { get; }
    public IReadOnlyList<AirportFacilityApproach> Approaches { get; }
}

public sealed record AirportFacilityResult(AirportFacilityStatus Status, string Detail, ActiveSceneryAirportSnapshot? Snapshot = null);

internal sealed class FacilityCapture(string icao, long generation, uint request)
{
    internal const uint DataMessage = 29, EndMessage = 30, Definition = 0x4100;
    private const int MaxRows = 16_384;
    private static readonly (AirportFacilityKind Kind, string SdkName, int Width, string Counter, string[] Fields)[] Schema =
    [
        (AirportFacilityKind.Runway, "RUNWAY",44,"N_RUNWAYS",["LATITUDE","LONGITUDE","HEADING","LENGTH","WIDTH","PRIMARY_NUMBER","PRIMARY_DESIGNATOR","SECONDARY_NUMBER","SECONDARY_DESIGNATOR"]),
        (AirportFacilityKind.TaxiPoint, "TAXI_POINT",16,"N_TAXI_POINTS",["TYPE","ORIENTATION","BIAS_X","BIAS_Z"]),
        (AirportFacilityKind.TaxiPath, "TAXI_PATH",28,"N_TAXI_PATHS",["TYPE","START","END","NAME_INDEX","WIDTH","RUNWAY_NUMBER","RUNWAY_DESIGNATOR"]),
        (AirportFacilityKind.TaxiParking, "TAXI_PARKING",32,"N_TAXI_PARKINGS",["TYPE","NAME","SUFFIX","NUMBER","HEADING","RADIUS","BIAS_X","BIAS_Z"]),
        (AirportFacilityKind.TaxiName, "TAXI_NAME",32,"N_TAXI_NAMES",["NAME"]),
        (AirportFacilityKind.Frequency, "FREQUENCY",72,"N_FREQUENCIES",["TYPE","FREQUENCY","NAME"]),
        (AirportFacilityKind.Arrival, "ARRIVAL",8,"N_ARRIVALS",["NAME"]),
        (AirportFacilityKind.Departure, "DEPARTURE",8,"N_DEPARTURES",["NAME"]),
        (AirportFacilityKind.Approach, "APPROACH",16,"N_APPROACHES",["TYPE","SUFFIX","RUNWAY_NUMBER","RUNWAY_DESIGNATOR"])
    ];
    internal static IEnumerable<string> DefinitionFields()
    {
        yield return "OPEN AIRPORT"; yield return "ICAO"; yield return "LATITUDE"; yield return "LONGITUDE";
        foreach (var row in Schema) yield return row.Counter;
        foreach (var row in Schema)
        {
            yield return "OPEN " + row.SdkName;
            foreach (var field in row.Fields) yield return field;
            yield return "CLOSE " + row.SdkName;
        }
        yield return "CLOSE AIRPORT";
    }
    private readonly Dictionary<(AirportFacilityKind, int), (uint Parent, uint Count, byte[] Body)> rows = new();
    private readonly HashSet<uint> uniqueIds = [];
    private byte[]? root;
    private uint rootId;
    private bool malformed;
    internal void Add(ReadOnlySpan<byte> frame)
    {
        if (malformed) return;
        // SimConnect.h declares IsListItem DWORD, despite the web reference calling it bool.
        const int offset = 40;
        if (frame.Length < offset || U32(frame,0) != frame.Length || U32(frame,8) != DataMessage ||
            U32(frame,12) != request || U32(frame,28) > 1) { malformed = true; return; }
        var kind = (AirportFacilityKind)U32(frame,24);
        var width = kind == AirportFacilityKind.Airport ? 24 + Schema.Length * 4 :
            Schema.FirstOrDefault(s => s.Kind == kind).Width;
        if (width == 0 || frame.Length != offset + width) { malformed = true; return; }
        var id = U32(frame,16);
        var parent = U32(frame,20);
        if (!uniqueIds.Add(id) || uniqueIds.Count > MaxRows + 1) { malformed = true; return; }
        var index = U32(frame,offset - 8);
        var count = U32(frame,offset - 4);
        var row = frame[offset..].ToArray();
        if (kind == AirportFacilityKind.Airport)
        {
            if (frame[28] != 0 || parent != 0 || root is not null || DisplayText(row[..8]) != icao)
                malformed = true;
            else { root = row; rootId = id; }
        }
        else if (frame[28] != 1 || count is 0 or > MaxRows || index >= count ||
            !rows.TryAdd((kind, (int)index), (parent,count,row))) malformed = true;
    }

    internal AirportFacilityResult Finish(DateTimeOffset now)
    {
        static AirportFacilityResult Incomplete(string detail) => new(AirportFacilityStatus.Incomplete, detail);
        if (malformed || root is null) return Incomplete("Malformed, duplicate, or missing airport packet.");
        var latitude = F64(root,8); var longitude = F64(root,16);
        if (!Coordinates(latitude,longitude)) return Incomplete("Invalid airport reference.");
        var data = new Dictionary<AirportFacilityKind, byte[][]>();
        var total = 0;
        for (var i=0; i<Schema.Length; i++)
        {
            var (kind, name, _, _, _) = Schema[i];
            var count = I32(root,24 + i*4);
            if (count is < 0 or > MaxRows || (total += count) > MaxRows ||
                (i < 5 && count == 0)) return Incomplete($"Invalid or missing {name} count.");
            var group = data[kind] = new byte[count][];
            for (var index=0; index<count; index++)
            {
                if (!rows.TryGetValue((kind,index),out var row) || row.Parent != rootId || row.Count != count)
                    return Incomplete($"Missing or misbound {name} row.");
                group[index] = row.Body;
            }
        }
        if (total != rows.Count || !GeometryValid(data)) return Incomplete("Invalid facility coordinates or topology.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("ATCX_FACILITY_DIAGNOSTIC_V1"u8);
        hash.AppendData(root);
        foreach (var entry in Schema)
            foreach (var row in data[entry.Kind]) hash.AppendData(row);
        return new(AirportFacilityStatus.CapturedUnverified,
            "SimConnect returned a complete diagnostic capture; runway links, package identity, and in-game agreement are unverified.",
            new(icao, latitude, longitude, generation, request, now, Convert.ToHexString(hash.GetHashAndReset()), data));
    }

    private static bool GeometryValid(Dictionary<AirportFacilityKind, byte[][]> d)
    {
        var points = d[AirportFacilityKind.TaxiPoint];
        var parking = d[AirportFacilityKind.TaxiParking];
        return d[AirportFacilityKind.Runway].All(b => Coordinates(F64(b,0),F64(b,8)) &&
            Heading(F32(b,16)) && Positive(F32(b,20)) && Positive(F32(b,24)) &&
            I32(b,28) is >= 0 and <= 44 && I32(b,36) is >= 0 and <= 44 &&
            I32(b,32) is >= 0 and <= 6 && I32(b,40) is >= 0 and <= 6) &&
            points.All(b => I32(b,0) is 0 or 1 or 2 or 4 or 5 or 6 &&
                I32(b,4) is 0 or 1 && Bias(F32(b,8)) && Bias(F32(b,12))) &&
            parking.All(b => I32(b,0) is >= 0 and <= 15 && I32(b,4) is >= 0 and <= 37 &&
                I32(b,8) is >= 0 and <= 37 && Heading(F32(b,16)) &&
                Positive(F32(b,20)) && Bias(F32(b,24)) && Bias(F32(b,28))) &&
            d[AirportFacilityKind.TaxiPath].All(b =>
            {
                var type = I32(b,0); var start = I32(b,4); var end = I32(b,8);
                // Parking edges link a point and a stand (ordered by the SDK layout).
                // Other edges refer only to indexed taxi points. Nothing is routed from this capture.
                return type is >= 0 and <= 8 && start >= 0 && start < points.Length && end >= 0 &&
                    end < (type == 3 ? parking.Length : points.Length) &&
                    (type == 3 || start != end) &&
                    I32(b,20) is >= 0 and <= 44 && I32(b,24) is >= 0 and <= 6 &&
                    (type != 1 || U32(b,12) < d[AirportFacilityKind.TaxiName].Length) &&
                    float.IsFinite(F32(b,16)) && F32(b,16) >= 0;
            });
    }
    private static bool Coordinates(double a,double b) => a is >= -90 and <= 90 && b is >= -180 and <= 180;
    private static bool Heading(float x) => x is >= 0 and <= 360;
    private static bool Positive(float x) => float.IsFinite(x) && x > 0;
    private static bool Bias(float x) => x is >= -100_000 and <= 100_000;
    internal static string DisplayText(byte[] b) => Encoding.Latin1.GetString(b).Split('\0')[0].Trim();
    internal static uint U32(ReadOnlySpan<byte> b,int i) => BinaryPrimitives.ReadUInt32LittleEndian(b[i..]);
    internal static int I32(ReadOnlySpan<byte> b,int i) => BinaryPrimitives.ReadInt32LittleEndian(b[i..]);
    internal static float F32(ReadOnlySpan<byte> b,int i) => BinaryPrimitives.ReadSingleLittleEndian(b[i..]);
    internal static double F64(ReadOnlySpan<byte> b,int i) => BinaryPrimitives.ReadDoubleLittleEndian(b[i..]);
}

// Outcomes for local visual comparison only. No runway status, authority token,
// verified scenery package or operational clearance can be obtained through this API.
public enum FacilityComparison { NotCurrent, IdentityMismatch, ContentMismatch, IncompleteGround, MatchesOperatorReference }

public sealed partial class SimConnectNativeClient
{
    private ActiveSceneryAirportSnapshot? currentFacility;
    private string? comparedPackage;
    private long facilityReceivedAt;
    private static readonly TimeSpan ComparisonWindow = TimeSpan.FromMinutes(5);

    // The operator supplies a previously reviewed reference and the independently
    // observed active package ID/version/order. Neither is read from a capture file.
    // The capture itself must be the exact object just delivered by THIS client.
    public FacilityComparison CompareAirportReference(ActiveSceneryAirportSnapshot snapshot,
        string reviewedIcao, string reviewedPackage, string observedPackage,
        string reviewedFingerprint, string reviewedCounts)
    {
        lock (facilityGate)
        {
            if (!CurrentFacility(snapshot)) return FacilityComparison.NotCurrent;
            var previous = comparedPackage;
            // A mismatched reference consumes this capture. Never re-label it
            // under another scenery package, even if both typed fields agree.
            comparedPackage = null;
            currentFacility = null;
            if (snapshot.Icao != reviewedIcao || reviewedPackage != observedPackage ||
                (previous != null && previous != observedPackage) ||
                !ValidPackage(observedPackage)) return FacilityComparison.IdentityMismatch;
            if (snapshot.Fingerprint != reviewedFingerprint || snapshot.GroundReviewCounts != reviewedCounts)
                return FacilityComparison.ContentMismatch;

            var ground = snapshot.GroundDiagnostics;
            if (ground.HoldPointIndices.Count == 0 || ground.ParkingIndicesWithoutHoldConnection.Count != 0 ||
                ground.RunwayLinks.Any(x => x.RunwayIndex == null) ||
                ground.RunwayLinks.Select(x => x.RunwayIndex).Distinct().Count() != snapshot.Runways.Count ||
                snapshot.Runways.Any(r => r.Primary == 0 || r.Secondary == 0 || r.WidthMetres >= r.LengthMetres) ||
                !snapshot.TaxiPaths.Any(p => p.Type == 1) ||
                snapshot.TaxiPaths.Any(p => (p.Type is 1 or 2 or 3 or 4 && p.WidthMetres <= 0) ||
                    (p.Type == 1 && string.IsNullOrWhiteSpace(snapshot.TaxiNames[(int)p.NameIndex]))))
                return FacilityComparison.IncompleteGround;
            currentFacility = snapshot;
            comparedPackage = observedPackage;
            return FacilityComparison.MatchesOperatorReference;
        }

        static bool ValidPackage(string value)
        {
            if (value is not { Length: > 0 and <= 192 } || value.Any(char.IsControl)) return false;
            var fields = value.Split('|');
            return fields.Length == 3 && fields.All(x => x.Length > 0 && x == x.Trim());
        }
    }

    public bool HasCurrentAirportComparison(ActiveSceneryAirportSnapshot snapshot, string icao, string package)
    {
        lock (facilityGate)
        {
            if (comparedPackage != null && comparedPackage == package && CurrentFacility(snapshot) &&
                snapshot.Icao == icao) return true;
            if (comparedPackage != null) currentFacility = null;
            comparedPackage = null;
            return false;
        }
    }

    public void ClearAirportComparison()
    {
        lock (facilityGate)
        {
            comparedPackage = null;
            currentFacility = null;
        }
    }

    private bool CurrentFacility(ActiveSceneryAirportSnapshot? snapshot)
    {
        if (snapshot == null || !ReferenceEquals(snapshot,currentFacility) || !connected ||
            !loadEvents || stop.IsCancellationRequested || pendingFacility != null ||
            snapshot.Generation != Generation || snapshot.RequestId != facilityRequest) return false;
        if (ComparisonFresh(DateTimeOffset.UtcNow - snapshot.CapturedAtUtc,
            System.Diagnostics.Stopwatch.GetElapsedTime(facilityReceivedAt))) return true;
        currentFacility = null;
        return false;
    }

    internal static bool ComparisonFresh(TimeSpan age, TimeSpan elapsed) =>
        age >= TimeSpan.Zero && age < ComparisonWindow && elapsed >= TimeSpan.Zero && elapsed < ComparisonWindow;

    private sealed class PendingFacility(string icao, long generation, uint request)
    {
        internal readonly string Icao = icao;
        internal readonly uint Request = request;
        internal readonly long Generation = generation;
        internal readonly FacilityCapture Capture = new(icao,generation,request);
        internal readonly long Started = System.Diagnostics.Stopwatch.GetTimestamp();
        internal readonly TaskCompletionSource<AirportFacilityResult> Result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Sent;
    }
    private readonly object facilityGate = new();
    private PendingFacility? pendingFacility;
    private uint facilityRequest = 0x70000000;
    private bool facilityConfigured, facilityUnsupported;

    public Task<AirportFacilityResult> CaptureAirportFacilitiesAsync(string icao)
    {
        icao = icao?.Trim().ToUpperInvariant() ?? "";
        lock (facilityGate)
        {
            InvalidateFacility();
            if (icao.Length != 4 || icao.Any(c => !(c is >= 'A' and <= 'Z' or >= '0' and <= '9')))
                return Task.FromResult(new AirportFacilityResult(AirportFacilityStatus.Incomplete,"Expected one four-character airport ICAO."));
            if (!connected || stop.IsCancellationRequested || facilityRequest == 0x7fffffff)
                return Task.FromResult(new AirportFacilityResult(AirportFacilityStatus.Unsupported,"SimConnect facility capture unavailable."));
            var read = pendingFacility = new(icao,Generation,++facilityRequest);
            return read.Result.Task;
        }
    }

    private void InvalidateFacility()
    {
        lock (facilityGate)
        {
            currentFacility = null;
            comparedPackage = null;
            if (pendingFacility is { } read)
                CompleteFacility(read,new(AirportFacilityStatus.SourceChanged,"Airport or simulator source changed."));
        }
    }

    private void CompleteFacility(PendingFacility read, AirportFacilityResult result)
    {
        pendingFacility = null;
        currentFacility = result.Snapshot;
        comparedPackage = null;
        facilityReceivedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        read.Result.TrySetResult(result);
    }

    private void PumpFacility(IntPtr handle)
    {
        lock (facilityGate)
        {
            if (pendingFacility is not { } read) return;
            if (read.Generation != Generation) { InvalidateFacility(); return; }
            if (System.Diagnostics.Stopwatch.GetElapsedTime(read.Started) >= TimeSpan.FromSeconds(5))
            { CompleteFacility(read,new(AirportFacilityStatus.Timeout,"Facility response timed out; no fallback.")); return; }
            if (read.Sent) return;
            try
            {
                if (facilityUnsupported) throw new NotSupportedException();
                if (!facilityConfigured)
                {
                    foreach (var field in FacilityCapture.DefinitionFields())
                    {
                        if (native.SimConnect_AddToFacilityDefinition(handle,FacilityCapture.Definition,field) < 0)
                            throw new NotSupportedException();
                    }
                    facilityConfigured = true;
                }
                if (native.SimConnect_RequestFacilityData(handle,FacilityCapture.Definition,read.Request,read.Icao,"") < 0)
                { CompleteFacility(read,new(AirportFacilityStatus.Incomplete,"Simulator rejected the airport request.")); return; }
                read.Sent = true;
            }
            catch (Exception error) when (error is EntryPointNotFoundException or NotSupportedException or DllNotFoundException)
            {
                facilityUnsupported = true;
                CompleteFacility(read,new(AirportFacilityStatus.Unsupported,"Native facility API unavailable."));
            }
        }
    }

    private void ReceiveFacility(IntPtr data, uint size, uint message)
    {
        if (size < 16) return;
        lock (facilityGate)
        {
            if (stop.IsCancellationRequested || pendingFacility is not { Sent: true } read || read.Generation != Generation ||
                unchecked((uint)Marshal.ReadInt32(data,12)) != read.Request) return;
            // A frame arriving after the deadline is not proof, even if dispatch was delayed.
            if (System.Diagnostics.Stopwatch.GetElapsedTime(read.Started) >= TimeSpan.FromSeconds(5))
            { CompleteFacility(read,new(AirportFacilityStatus.Timeout,"Facility response timed out; no fallback.")); return; }
            if (message == FacilityCapture.EndMessage)
            {
                if (size != 16 || Marshal.ReadInt32(data,0) != 16)
                    CompleteFacility(read,new(AirportFacilityStatus.Incomplete,"Malformed facility end packet."));
                else CompleteFacility(read,read.Capture.Finish(DateTimeOffset.UtcNow));
            }
            else if (size > 256)
                CompleteFacility(read,new(AirportFacilityStatus.Incomplete,"Unexpected facility packet size."));
            else
            {
                var bytes = new byte[(int)size];
                Marshal.Copy(data,bytes,0,bytes.Length);
                read.Capture.Add(bytes);
            }
        }
    }
}
