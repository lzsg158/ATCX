using ATCX.Core.Continuity;
using System.Runtime.InteropServices;

namespace ATCX.SimConnect.Windows;

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
internal delegate void SimConnectDispatchProc(IntPtr data, uint size, IntPtr context);

internal interface ISimConnectNativeApi
{
    int SimConnect_Open(out IntPtr handle, string applicationName, IntPtr windowHandle,
        uint userEventWin32, IntPtr eventHandle, uint configIndex);
    int SimConnect_CallDispatch(IntPtr handle, SimConnectDispatchProc callback, IntPtr context);
    int SimConnect_AddToDataDefinition(IntPtr handle, uint definitionId, string datumName,
        string unitsName, uint datumType, float epsilon, uint datumId);
    int SimConnect_RequestDataOnSimObject(IntPtr handle, uint requestId, uint definitionId,
        uint objectId, uint period, uint flags, uint origin, uint interval, uint limit);
    int SimConnect_RequestDataOnSimObjectType(IntPtr handle, uint requestId, uint definitionId,
        uint radiusMeters, uint objectType);
    int SimConnect_SubscribeToSystemEvent(IntPtr handle, uint eventId, string name) =>
        throw new NotSupportedException();
    int SimConnect_AddToFacilityDefinition(IntPtr handle, uint definitionId, string field) =>
        throw new NotSupportedException();
    int SimConnect_RequestFacilityData(IntPtr handle, uint definitionId, uint requestId, string icao, string region) =>
        throw new NotSupportedException();
    int SimConnect_Close(IntPtr handle);
}

public enum AircraftFamily { Default, FbwA32Nx, Fenix, Pmdg, Unknown }
public enum FbwFlightPhase { Preflight, Takeoff, Climb, Cruise, Descent, Approach, GoAround, Done }

/// <summary>
/// Native SimConnect connection host for MSFS 2024/2020.
/// All SimConnect calls are serialized on one dedicated worker thread.
/// Reads user-aircraft telemetry and periodically snapshots nearby aircraft of unknown origin.
/// </summary>
public sealed partial class SimConnectNativeClient : IAsyncDisposable
{
    private const uint DispatchPollMilliseconds = 10;
    private const int HResultOk = 0;
    private const uint UserObjectId = 0;
    private const uint DefinitionTelemetry = 1;
    private const uint RequestTelemetry = 1;
    private const uint DefinitionTraffic = 2;
    // Definitions 5 and 6 are reserved by the navigation adapter.
    private const uint Identity = 71, AiState = 72;
    private bool aiStateEnabled;
    private readonly Dictionary<uint, (string Label, string State)> states = new();
    private const uint TrafficString128 = 8;
    private uint trafficRequest = 100;
    private bool identityEnabled;
    private DateTimeOffset requestedAt;
    private readonly HashSet<uint> reportedObjects = [];
    private readonly Dictionary<uint, (string Label, string Model)> models = new();
    private (string Label, string Model, DateTimeOffset Stamp)? userIdentity;
    private uint nextEntry = 1;
    private bool completeSequence;
    private bool positionsComplete, metadataChanged;
    private const uint SimConnectObjectTypeAircraft = 2;
    private const uint TrafficSearchRadiusMeters = 200_000;
    private const uint TrafficRefreshMilliseconds = 2_000;
    private const int TrafficDataOffset = 40;
    private const int TrafficStringOffset = TrafficDataOffset + 7 * sizeof(double);
    private const int TrafficString32Bytes = 32;
    private const uint SimConnectPeriodSecond = 4;
    private const uint ReceiveSimObjectData = 8;
    private const uint ReceiveSimObjectDataByType = 9;
    private const int SimObjectDataOffset = 40;
    // MSFS 2024 SDK SIMCONNECT_DATATYPE. Zero is INVALID.
    private const uint Float64 = 4, String32 = 6;
    private const uint Radio = 3;
    private const uint ReceiveFileEvent = 6, AircraftLoaded = 101, FlightLoaded = 102;
    private static long serial;
    private long generation = Interlocked.Increment(ref serial);
    private uint requestOffset;
    private bool renewing, loadEvents, radioRequested;
    private DateTimeOffset? lastPrimary;
    public long Generation => Interlocked.Read(ref generation);
    public event EventHandler? SourceChanged;

    private const uint Title = 6, String128 = 8;
    private bool titleRequested;
    private string? title;
    private DateTimeOffset titleAt;
    private const uint Gps = 5;
    private bool gpsRequested;
    private SimulatorNavigation? gps;
    private const uint FbwPhase = 4;
    private bool phaseRequested;
    private FbwFlightPhase? phaseHint;
    private DateTimeOffset phaseAt;
    public AircraftFamily Family { get; init; } = AircraftFamily.Default;

    internal static AircraftFamily ConfiguredFamily(string? setting) =>
        setting?.Trim().ToUpperInvariant() switch
        {
            null or "" or "DEFAULT" => AircraftFamily.Default,
            "FBW_A32NX" => AircraftFamily.FbwA32Nx,
            "FENIX" => AircraftFamily.Fenix,
            "PMDG" => AircraftFamily.Pmdg,
            _ => AircraftFamily.Unknown
        };

    // TITLE is an inference, never an SDK handshake. Ambiguous titles cannot bind an adapter.
    internal static AircraftFamily DetectFamily(string? title)
    {
        var words = System.Text.RegularExpressions.Regex.Split(title?.ToUpperInvariant() ?? "", "[^A-Z0-9]+");
        var fbw = words.Contains("A32NX") || words.Contains("FLYBYWIRE") && words.Contains("A320NEO");
        var fenix = words.Contains("FENIX") && words.Contains("A320");
        var pmdg = words.Contains("PMDG");
        return (fbw, fenix, pmdg) switch
        {
            (true, false, false) => AircraftFamily.FbwA32Nx,
            (false, true, false) => AircraftFamily.Fenix,
            (false, false, true) => AircraftFamily.Pmdg,
            _ => AircraftFamily.Unknown
        };
    }

    internal static string? SelectFamily(AircraftFamily configured, AircraftFamily detected) =>
        configured != detected ? null : detected switch
        {
            AircraftFamily.FbwA32Nx => "FBW_A32NX",
            AircraftFamily.Fenix => "FENIX",
            AircraftFamily.Pmdg => "PMDG",
            _ => null
        };

    // FlyByWire A32NX developer API. A missing global LVar can read as 0,
    // so the value is never taken as aircraft identification or used to advance a flight.
    internal static FbwFlightPhase? DecodeFbwPhase(double value) =>
        value is >= 0 and <= 7 && value == Math.Truncate(value) ? (FbwFlightPhase)(int)value : null;

    private double[]? radioValues;
    private DateTimeOffset radioAt;
    private static readonly string[] TelemetryVariables =
    {
        "PLANE LATITUDE", "PLANE LONGITUDE", "PLANE ALTITUDE",
        "AIRSPEED INDICATED", "PLANE HEADING DEGREES TRUE", "VERTICAL SPEED",
        "SIM ON GROUND", "GROUND VELOCITY"
    };
    private static readonly string[] RadioVariables =
    {
        "COM ACTIVE FREQUENCY:1", "COM STANDBY FREQUENCY:1",
        "COM ACTIVE FREQUENCY:2", "COM STANDBY FREQUENCY:2",
        "COM SPACING MODE:1", "COM SPACING MODE:2",
        "COM AVAILABLE:1", "COM AVAILABLE:2"
    };
    private readonly string clientName;
    private readonly ISimConnectNativeApi native;
    private readonly CancellationTokenSource stop = new();
    private readonly object lifecycleGate = new();
    private bool disposed;
    private Task? disposeTask;
    private readonly Dictionary<uint, SimConnectTrafficSnapshot> trafficSnapshot = new();
    private DateTimeOffset nextTrafficRequestUtc = DateTimeOffset.MinValue;
    private Task? worker;
    private readonly TaskCompletionSource connectionStarted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool connected;
    private volatile string state = "Disconnected";

    public bool LastTrafficSweepComplete { get; private set; }
    public bool IsConnected => connected;
    public string State => state;
    public Task Completion => worker ?? Task.CompletedTask;
    public event EventHandler<string>? StatusChanged;
    public event EventHandler<SimConnectMessageHeader>? MessageReceived;
    public event EventHandler<SimConnectTelemetrySnapshot>? TelemetryUpdated;
    public event EventHandler<IReadOnlyList<SimConnectTrafficSnapshot>>? TrafficUpdated;

    private static readonly string? configuredDllPath = Environment.GetEnvironmentVariable("ATCX_SIMCONNECT_DLL");

    static SimConnectNativeClient()
    {
        NativeLibrary.SetDllImportResolver(typeof(SimConnectNativeClient).Assembly, ResolveNativeLibrary);
    }

    public SimConnectNativeClient(string clientName = "ATCX", string? dllPath = null)
    {
        native = new NativeMethods();
        Family = ConfiguredFamily(Environment.GetEnvironmentVariable("ATCX_AIRCRAFT_FAMILY"));
        this.clientName = string.IsNullOrWhiteSpace(clientName) ? "ATCX" : clientName;
        if (!string.IsNullOrWhiteSpace(dllPath))
            Environment.SetEnvironmentVariable("ATCX_SIMCONNECT_DLL", dllPath);
    }

    // Internal injection seam: tests exercise lifecycle/error paths without loading SimConnect.dll.
    internal SimConnectNativeClient(ISimConnectNativeApi native, string clientName = "ATCX")
    {
        this.native = native ?? throw new ArgumentNullException(nameof(native));
        this.clientName = string.IsNullOrWhiteSpace(clientName) ? "ATCX" : clientName;
    }

    /// <summary>
    /// Starts the background dispatch loop and completes when the required telemetry
    /// request has been registered, or faults/cancels if connection startup fails.
    /// The dispatch loop continues until disposal or simulator shutdown.
    /// </summary>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (lifecycleGate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(SimConnectNativeClient));
            if (worker is not null) throw new InvalidOperationException("SimConnect client has already been started.");
            worker = Task.Run(() => RunAsync(cancellationToken), CancellationToken.None);
        }
        return connectionStarted.Task.WaitAsync(cancellationToken);
    }

    private async Task RunAsync(CancellationToken externalToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, externalToken);
        IntPtr handle = IntPtr.Zero;
        Exception? startupFailure = null;
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            SetState("Loading SimConnect native library");
            var hr = native.SimConnect_Open(out handle, clientName, IntPtr.Zero, 0, IntPtr.Zero, 0);
            if (hr < HResultOk || handle == IntPtr.Zero)
                Marshal.ThrowExceptionForHR(hr < HResultOk ? hr : unchecked((int)0x80004005));

            var aircraftEvents = TryOptional(() => Subscribe(handle, AircraftLoaded, "AircraftLoaded"), "AircraftLoaded");
            var flightEvents = TryOptional(() => Subscribe(handle, FlightLoaded, "FlightLoaded"), "FlightLoaded");
            loadEvents = aircraftEvents && flightEvents;
            RegisterTelemetry(handle, DefinitionTelemetry, TelemetryVariables);
            if (Family == AircraftFamily.FbwA32Nx)
                phaseRequested = TryOptional(() => RegisterTelemetry(handle, FbwPhase, ["L:A32NX_FMGC_FLIGHT_PHASE"]), "FBW FMGC");
            titleRequested = TryOptional(() => RegisterOptionalFields(handle, Title,
                [("TITLE", "NULL", String128)]), "TITLE");
            gpsRequested = TryOptional(() => RegisterGps(handle), "GPS");
            atmosphereAvailable = loadEvents && titleRequested &&
                TryOptional(() => RegisterAtmosphere(handle), "Local atmosphere");
            var com = radioRequested = TryOptional(() => RegisterTelemetry(handle, Radio, RadioVariables), "COM");
            identityEnabled = TryOptional(() => RegisterIdentity(handle), "ATC identity");
            if (identityEnabled)
                TryOptional(() => Marshal.ThrowExceptionForHR(native.SimConnect_RequestDataOnSimObject(
                    handle, Identity, Identity, UserObjectId, SimConnectPeriodSecond, 0, 0, 0, 0)), "User identity");
            aiStateEnabled = TryOptional(() =>
            {
                Marshal.ThrowExceptionForHR(native.SimConnect_AddToDataDefinition(handle, AiState,
                    "ATC ID", "NULL", String32, 0, 0));
                Marshal.ThrowExceptionForHR(native.SimConnect_AddToDataDefinition(handle, AiState,
                    "AI TRAFFIC STATE", "NULL", String32, 0, 1));
            }, "AI state");
            var traffic = TryOptional(() => RegisterTrafficDefinition(handle), "Nearby aircraft");
            if (traffic) TryOptional(() => RequestTrafficSnapshot(handle), "AI");
            nextTrafficRequestUtc = DateTimeOffset.UtcNow.AddMilliseconds(TrafficRefreshMilliseconds);
            connected = true;
            SetState($"Connected; telemetry requested, COM request={com}, AI request={traffic}");
            connectionStarted.TrySetResult();

            while (!linked.IsCancellationRequested)
            {
                ExpireSource(DateTimeOffset.UtcNow);
                if (renewing) RenewRequests(handle);
                PumpFacility(handle);
                var dispatchHr = native.SimConnect_CallDispatch(handle, DispatchCallback, IntPtr.Zero);
                if (dispatchHr < HResultOk)
                    Marshal.ThrowExceptionForHR(dispatchHr);
                if (!linked.IsCancellationRequested) PumpAtmosphere(handle);
                if (positionsComplete && metadataChanged)
                {
                    metadataChanged = false;
                    TrafficUpdated?.Invoke(this, trafficSnapshot.Values.ToArray());
                }
                if (DateTimeOffset.UtcNow >= nextTrafficRequestUtc)
                {
                    if (traffic) TryOptional(() => RequestTrafficSnapshot(handle), "AI");
                    nextTrafficRequestUtc = DateTimeOffset.UtcNow.AddMilliseconds(TrafficRefreshMilliseconds);
                }
                await Task.Delay((int)DispatchPollMilliseconds, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            connectionStarted.TrySetCanceled(linked.Token);
            SetState("Disconnecting");
        }
        catch (DllNotFoundException ex)
        {
            startupFailure = ex;
            SetState("SimConnect native DLL not found: " + ex.Message);
            throw;
        }
        catch (Exception ex)
        {
            startupFailure = ex;
            SetState("Connection error: " + ex.Message);
            throw;
        }
        finally
        {
            if (handle != IntPtr.Zero)
            {
                try { native.SimConnect_Close(handle); }
                catch { /* Preserve the original connection/dispatch failure. */ }
            }
            connected = false;
            ClearAtmosphere();
            InvalidateFacility();
            SetState("Disconnected");
            if (!connectionStarted.Task.IsCompleted)
                connectionStarted.TrySetException(startupFailure ??
                    new InvalidOperationException("SimConnect stopped before startup completed."));
        }
    }

    private void Subscribe(IntPtr handle, uint id, string name)
    {
        var hr = native.SimConnect_SubscribeToSystemEvent(handle, id, name);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    private void ExpireSource(DateTimeOffset now)
    {
        if (lastPrimary is { } at && (now - at).TotalSeconds is < 0 or > 5 ||
            title != null && (now - titleAt).TotalSeconds is < 0 or > 5)
            InvalidateSource();
    }

    private void InvalidateSource()
    {
        ClearAtmosphere();
        title = null;
        gps = null;
        phaseHint = null;
        radioValues = null;
        userIdentity = null;
        lastPrimary = null;
        // A load can arrive halfway through a sweep. Fence even an old empty END
        // before a new request is sent; preserve the monotonically changing ID.
        requestedAt = DateTimeOffset.MinValue;
        nextTrafficRequestUtc = DateTimeOffset.MinValue;
        LastTrafficSweepComplete = positionsComplete = metadataChanged = false;
        reportedObjects.Clear();
        trafficSnapshot.Clear();
        models.Clear();
        states.Clear();
        if (renewing) return;
        renewing = true;
        Interlocked.Exchange(ref generation, Interlocked.Increment(ref serial));
        InvalidateFacility();
        SourceChanged?.Invoke(this, EventArgs.Empty);
    }

    // Change request IDs as well as clearing values. Frames queued before the load
    // must not be stamped with the new aircraft generation. Nearby traffic renews separately.
    private void RenewRequests(IntPtr handle)
    {
        var previous = requestOffset;
        requestOffset = checked(previous + 16);
        void Renew(uint definition)
        {
            native.SimConnect_RequestDataOnSimObject(handle, previous + definition, definition,
                UserObjectId, 0, 0, 0, 0, 0);
            int hr = native.SimConnect_RequestDataOnSimObject(handle, requestOffset + definition,
                definition, UserObjectId, SimConnectPeriodSecond, 0, 0, 0, 0);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }
        if (titleRequested) titleRequested = TryOptional(() => Renew(Title), "TITLE");
        Renew(DefinitionTelemetry);
        if (gpsRequested) gpsRequested = TryOptional(() => Renew(Gps), "GPS");
        if (phaseRequested) phaseRequested = TryOptional(() => Renew(FbwPhase), "FBW FMGC");
        if (radioRequested) radioRequested = TryOptional(() => Renew(Radio), "COM");
        if (identityEnabled) identityEnabled = TryOptional(() => Renew(Identity), "ATC identity");
        renewing = false;
    }

    private bool TryOptional(Action action, string name)
    {
        try { action(); return true; }
        catch (Exception ex)
        {
            SetState($"{name} unavailable ({ex.GetType().Name}); continuing");
            return false;
        }
    }

    private void DispatchCallback(IntPtr data, uint size, IntPtr context)
    {
        // Managed subscriber failures must never unwind through the native callback.
        try { DispatchData(data, size); }
        catch (Exception ex) { SetState($"Skipped update ({ex.GetType().Name})"); }
    }

    private void DispatchData(IntPtr data, uint size)
    {
        if (data == IntPtr.Zero || size < Marshal.SizeOf<SimConnectMessageHeader>()) return;
        var header = Marshal.PtrToStructure<SimConnectMessageHeader>(data);
        if (header.MessageId == 3) // SIMCONNECT_RECV_ID_QUIT
        {
            stop.Cancel();
            InvalidateFacility();
        }
        if (header.MessageId == 1) SetState("SimConnect reported a request exception");
        if (header.MessageId is FacilityCapture.DataMessage or FacilityCapture.EndMessage)
        {
            ReceiveFacility(data, size, header.MessageId);
            return;
        }
        MessageReceived?.Invoke(this, header);
        if (header.MessageId == ReceiveFileEvent && size >= 24 &&
            (uint)Marshal.ReadInt32(data, 16) is AircraftLoaded or FlightLoaded)
        {
            InvalidateSource();
            return;
        }
        if (header.MessageId != ReceiveSimObjectData && header.MessageId != ReceiveSimObjectDataByType) return;
        if (size < SimObjectDataOffset) return;
        var requestId = unchecked((uint)Marshal.ReadInt32(data, 12));
        if (header.MessageId == ReceiveSimObjectDataByType)
        {
            // Different request IDs for each sweep prevent queued replies from renewing an old position.
            if (!ATCX.Core.Acc.TrafficAttribution.Fresh(requestedAt, DateTimeOffset.UtcNow)) return;
            var definition = unchecked((uint)Marshal.ReadInt32(data, 20));
            if (requestId == trafficRequest && definition == DefinitionTraffic) DispatchTrafficData(data, size);
            else if (aiStateEnabled && requestId == trafficRequest + 2 && definition == AiState)
                DispatchAiState(data, size);
            else if (identityEnabled && definition == Identity && requestId == trafficRequest + 1) DispatchIdentity(data, size, false);
            return;
        }
        if (header.MessageId != ReceiveSimObjectData) return;
        ExpireSource(DateTimeOffset.UtcNow);
        if (pendingAtmosphere?.Id == requestId)
        {
            ReceiveAtmosphere(data, size, requestId);
            return;
        }
        if (renewing || requestId < requestOffset) return;
        requestId -= requestOffset;
        if (Marshal.ReadInt32(data, 20) != requestId) return;
        if (requestId == Title && titleRequested)
        {
            var next = size >= SimObjectDataOffset + 128 && Marshal.ReadInt32(data, 20) == Title &&
                Marshal.ReadInt32(data, 36) == 1 ? ReadString(data, SimObjectDataOffset, 128) : null;
            if (string.IsNullOrWhiteSpace(next)) next = null;
            if (next != title && title != null)
            {
                InvalidateSource();
                return;
            }
            if (next != title) { phaseHint = null; gps = null; }
            title = next;
            titleAt = DateTimeOffset.UtcNow;
            return;
        }
        if (requestId == Gps && gpsRequested && title != null)
        {
            gps = null;
            const int bytes = 4 * sizeof(double) + 32;
            if (size < SimObjectDataOffset + bytes || Marshal.ReadInt32(data, 20) != Gps ||
                Marshal.ReadInt32(data, 36) != 5) return;
            var valuesGps = new double[4];
            Marshal.Copy(IntPtr.Add(data, SimObjectDataOffset), valuesGps, 0, 4);
            var ident = ReadString(data, SimObjectDataOffset + 4 * sizeof(double), 32);
            gps = SimulatorNavigation.Decode(DateTimeOffset.UtcNow, valuesGps[0], valuesGps[1],
                valuesGps[2], valuesGps[3], ident);
            return;
        }
        if (identityEnabled && requestId == Identity)
        {
            DispatchIdentity(data, size, true);
            return;
        }
        if (requestId == FbwPhase && phaseRequested && DetectFamily(title) == AircraftFamily.FbwA32Nx)
        {
            phaseHint = size < SimObjectDataOffset + sizeof(double) || Marshal.ReadInt32(data, 36) != 1
                ? null : DecodeFbwPhase(Marshal.PtrToStructure<double>(IntPtr.Add(data, SimObjectDataOffset)));
            phaseAt = DateTimeOffset.UtcNow;
            return;
        }
        if (requestId != RequestTelemetry && requestId != Radio) return;
        var count = requestId == Radio ? RadioVariables.Length : TelemetryVariables.Length;
        if (size < SimObjectDataOffset + count * sizeof(double) || Marshal.ReadInt32(data, 36) != count) return;
        var values = new double[count];
        Marshal.Copy(IntPtr.Add(data, SimObjectDataOffset), values, 0, count);
        var now = DateTimeOffset.UtcNow;
        if (requestId == Radio)
        {
            radioValues = values;
            radioAt = now;
            return;
        }
        var snapshot = Decode(values, radioValues, radioAt, now);
        if (snapshot is null) return;
        lastPrimary = now;
        var currentTitle = (now - titleAt).TotalSeconds is >= 0 and <= 5 ? title : null;
        var detected = DetectFamily(currentTitle);
        snapshot = snapshot with { Generation = Generation, LoadEventsAvailable = loadEvents, DetectedFamily = detected,
            SelectedFamilyId = loadEvents ? SelectFamily(Family, detected) : null, AircraftTitle = currentTitle };
        if (loadEvents && detected == AircraftFamily.FbwA32Nx &&
            phaseHint is not null && (now - phaseAt).TotalSeconds is >= 0 and <= 5)
            snapshot = snapshot with { FbwPhaseHint = phaseHint };
        if (loadEvents && currentTitle != null && gps?.Fresh(now) == true) snapshot = snapshot with { Gps = gps };
        if (userIdentity is { } user && ATCX.Core.Acc.TrafficAttribution.Fresh(user.Stamp, now))
            snapshot = snapshot with { AircraftModel = user.Model, AtcId = user.Label };
        TelemetryUpdated?.Invoke(this, snapshot);
    }

    internal static SimConnectTelemetrySnapshot? Decode(double[] values, double[]? radio,
        DateTimeOffset receivedRadio, DateTimeOffset now)
    {
        if (values.Length != TelemetryVariables.Length || !values.All(double.IsFinite) ||
            values[0] is < -90 or > 90 || values[1] is < -180 or > 180 ||
            values[4] is < 0 or > 360 || values[6] is not (0 or 1 or -1) || values[7] < 0)
            return null;
        if (radio is null || radio.Length != RadioVariables.Length || !radio.All(double.IsFinite) ||
            (now - receivedRadio).TotalSeconds is < 0 or > 5) radio = null;
        return new SimConnectTelemetrySnapshot(
            values[0], values[1], values[2], values[3], values[4], values[5],
            radio?[0], radio?[1], radio?[2], radio?[3],
            (int)(radio?[4] ?? 0), (int)(radio?[5] ?? 0), radio?[6] > 0, radio?[7] > 0, now,
            values[6] != 0, values[7]);
    }

    private static string? ReadString(IntPtr data, int offset, int length)
    {
        var bytes = new byte[length];
        Marshal.Copy(IntPtr.Add(data, offset), bytes, 0, length);
        int end = Array.IndexOf(bytes, (byte)0);
        return end <= 0 ? null : System.Text.Encoding.ASCII.GetString(bytes, 0, end);
    }

    private void RegisterGps(IntPtr handle) => RegisterOptionalFields(handle, Gps,
        [("GPS IS ACTIVE FLIGHT PLAN", "Bool", Float64), ("GPS FLIGHT PLAN WP COUNT", "number", Float64),
         ("GPS WP NEXT LAT", "degrees", Float64), ("GPS WP NEXT LON", "degrees", Float64),
         ("GPS WP NEXT ID", "NULL", String32)]);

    private void RegisterOptionalFields(IntPtr handle, uint id, (string Name, string Units, uint Type)[] fields)
    {
        for (uint i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            var hr = native.SimConnect_AddToDataDefinition(handle, id, f.Name, f.Units, f.Type, 0, i);
            if (hr < HResultOk) Marshal.ThrowExceptionForHR(hr);
        }
        var result = native.SimConnect_RequestDataOnSimObject(handle, id, id, UserObjectId,
            SimConnectPeriodSecond, 0, 0, 0, 0);
        if (result < HResultOk) Marshal.ThrowExceptionForHR(result);
    }

    private void RegisterTrafficDefinition(IntPtr handle)
    {
        var fields = new (string Name, string Units, uint Type)[]
        {
            ("PLANE LATITUDE", "degrees", Float64),
            ("PLANE LONGITUDE", "degrees", Float64),
            ("PLANE ALTITUDE", "feet", Float64),
            ("GROUND VELOCITY", "knots", Float64),
            ("PLANE HEADING DEGREES TRUE", "degrees", Float64),
            ("VERTICAL SPEED", "feet per minute", Float64),
            ("IS USER SIM", "Bool", Float64),
            ("ATC ID", "NULL", String32)
        };
        for (uint i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var hr = native.SimConnect_AddToDataDefinition(handle, DefinitionTraffic,
                field.Name, field.Units, field.Type, 0, i);
            if (hr < HResultOk) Marshal.ThrowExceptionForHR(hr);
        }
    }

    private void RegisterIdentity(IntPtr handle)
    {
        Marshal.ThrowExceptionForHR(native.SimConnect_AddToDataDefinition(handle, Identity,
            "ATC ID", "NULL", String32, 0, 0));
        Marshal.ThrowExceptionForHR(native.SimConnect_AddToDataDefinition(handle, Identity,
            "ATC MODEL", "NULL", TrafficString128, 0, 1));
    }

    private void RequestTrafficSnapshot(IntPtr handle)
    {
        requestedAt = DateTimeOffset.UtcNow;
        foreach (var (id, row) in trafficSnapshot.ToArray())
            if (!ATCX.Core.Acc.TrafficAttribution.Fresh(row.ReceivedAtUtc, requestedAt)) trafficSnapshot.Remove(id);
        trafficRequest = trafficRequest >= uint.MaxValue - 5 ? 100 : trafficRequest + 3;
        LastTrafficSweepComplete = positionsComplete = metadataChanged = false;
        reportedObjects.Clear();
        models.Clear();
        states.Clear();
        nextEntry = 1;
        completeSequence = true;
        if (identityEnabled)
            TryOptional(() => Marshal.ThrowExceptionForHR(native.SimConnect_RequestDataOnSimObjectType(handle,
                trafficRequest + 1, Identity, TrafficSearchRadiusMeters, SimConnectObjectTypeAircraft)), "Traffic model");
        if (aiStateEnabled)
            TryOptional(() => Marshal.ThrowExceptionForHR(native.SimConnect_RequestDataOnSimObjectType(handle,
                trafficRequest + 2, AiState, TrafficSearchRadiusMeters, SimConnectObjectTypeAircraft)), "AI state");
        var hr = native.SimConnect_RequestDataOnSimObjectType(handle, trafficRequest,
            DefinitionTraffic, TrafficSearchRadiusMeters, SimConnectObjectTypeAircraft);
        if (hr < HResultOk)
        {
            trafficSnapshot.Clear();
            TrafficUpdated?.Invoke(this, []);
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    private static string ReadText(IntPtr data, int offset, int count)
    {
        var bytes = new byte[count];
        Marshal.Copy(IntPtr.Add(data, offset), bytes, 0, count);
        var end = Array.IndexOf(bytes, (byte)0);
        return System.Text.Encoding.ASCII.GetString(bytes, 0, end < 0 ? count : end).Trim();
    }

    private void DispatchIdentity(IntPtr data, uint size, bool user)
    {
        if (size < TrafficDataOffset + TrafficString32Bytes + 128) return;
        var label = ReadText(data, TrafficDataOffset, TrafficString32Bytes);
        var model = ReadText(data, TrafficDataOffset + TrafficString32Bytes, 128);
        if (user)
        {
            userIdentity = (label, model, DateTimeOffset.UtcNow);
            return;
        }
        var id = unchecked((uint)Marshal.ReadInt32(data, 16));
        if (id == UserObjectId || model.Length == 0) return;
        models[id] = (label, model);
        if (trafficSnapshot.TryGetValue(id, out var row) && row.ReceivedAtUtc == requestedAt && row.Callsign == label)
        {
            trafficSnapshot[id] = row with { AircraftModel = model };
            metadataChanged = true;
        }
    }

    // Optional, sweep-local evidence. Neither an object number nor an ATC label
    // alone distinguishes an AI flight from another injected aircraft.
    private void DispatchAiState(IntPtr data, uint size)
    {
        if (size < TrafficDataOffset + 2 * TrafficString32Bytes) return;
        var id = unchecked((uint)Marshal.ReadInt32(data, 16));
        var label = ReadText(data, TrafficDataOffset, TrafficString32Bytes);
        var state = ReadText(data, TrafficDataOffset + TrafficString32Bytes, TrafficString32Bytes);
        if (id == UserObjectId || label.Length == 0 || !KnownAiState(state)) return;
        states[id] = (label, state);
        if (trafficSnapshot.TryGetValue(id, out var row) && row.ReceivedAtUtc == requestedAt && row.Callsign == label)
        {
            trafficSnapshot[id] = row with { AiTrafficState = state };
            metadataChanged = true;
        }
    }

    internal static bool KnownAiState(string state) => ATCX.Core.Traffic.TrafficSample.KnownAiState(state);

    private void DispatchTrafficData(IntPtr data, uint size)
    {
        var entry = unchecked((uint)Marshal.ReadInt32(data, 28));
        var total = unchecked((uint)Marshal.ReadInt32(data, 32));
        if (entry == 0 && total == 0)
        {
            LastTrafficSweepComplete = true;
            trafficSnapshot.Clear();
            TrafficUpdated?.Invoke(this, []);
            return;
        }
        if (entry == 0 || entry > total) return;
        completeSequence &= entry == nextEntry++;
        var id = unchecked((uint)Marshal.ReadInt32(data, 16));
        var row = DecodeTraffic(data, size, id, requestedAt);
        if (row == null && id != UserObjectId &&
            (size < TrafficStringOffset + TrafficString32Bytes ||
             Marshal.PtrToStructure<double>(IntPtr.Add(data, TrafficDataOffset + 6 * sizeof(double))) == 0))
            completeSequence = false;
        if (row != null)
        {
            completeSequence &= reportedObjects.Add(id);
            if (models.TryGetValue(id, out var metadata) && metadata.Label == row.Callsign)
                row = row with { AircraftModel = metadata.Model };
            if (states.TryGetValue(id, out var ai) && ai.Label == row.Callsign)
                row = row with { AiTrafficState = ai.State };
            trafficSnapshot[id] = row;
        }
        if (entry != total) return;
        LastTrafficSweepComplete = completeSequence;
        positionsComplete = true;
        metadataChanged = false;
        if (completeSequence)
            foreach (var missing in trafficSnapshot.Keys.Where(k => !reportedObjects.Contains(k)).ToArray())
                trafficSnapshot.Remove(missing);
        TrafficUpdated?.Invoke(this, trafficSnapshot.Values.ToArray());
    }

    private static SimConnectTrafficSnapshot? DecodeTraffic(IntPtr data, uint size, uint id, DateTimeOffset stamp)
    {
        if (size < TrafficStringOffset + TrafficString32Bytes || id == UserObjectId) return null;
        var values = new double[7];
        Marshal.Copy(IntPtr.Add(data, TrafficDataOffset), values, 0, values.Length);
        if (!values.All(double.IsFinite) || values[0] is < -90 or > 90 || values[1] is < -180 or > 180 ||
            values[3] < 0 || values[4] is < 0 or >= 360 || values[6] != 0) return null;
        var label = ReadText(data, TrafficStringOffset, TrafficString32Bytes);
        if (label.Length == 0) label = $"OBJ-{id}";
        return new(id, $"SIM-{id}", label, values[0], values[1], values[2], values[3], values[4], values[5], stamp);
    }

    private void RegisterTelemetry(IntPtr handle, uint id, string[] fields)
    {
        for (uint i = 0; i < fields.Length; i++)
        {
            var units = id == FbwPhase ? "number" : id == Radio ? (i < 4 ? "MHz" : "number") : i switch
            {
                0 or 1 or 4 => "degrees",
                2 => "feet",
                3 or 7 => "knots",
                5 => "feet per minute",
                _ => "Bool"
            };
            var hr = native.SimConnect_AddToDataDefinition(handle, id,
                fields[i], units, Float64, 0, i);
            if (hr < HResultOk) Marshal.ThrowExceptionForHR(hr);
        }
        var requestHr = native.SimConnect_RequestDataOnSimObject(handle, id,
            id, UserObjectId, SimConnectPeriodSecond, 0, 0, 0, 0);
        if (requestHr < HResultOk) Marshal.ThrowExceptionForHR(requestHr);
    }

    private void SetState(string value)
    {
        state = value;
        try { StatusChanged?.Invoke(this, value); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, System.Reflection.Assembly assembly,
        DllImportSearchPath? searchPath)
    {
        if (!libraryName.Equals("SimConnect.dll", StringComparison.OrdinalIgnoreCase) &&
            !libraryName.Equals("SimConnect", StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;

        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("ATCX_SIMCONNECT_DLL") ?? configuredDllPath,
            Path.Combine(AppContext.BaseDirectory, "SimConnect.dll"),
            Path.Combine(AppContext.BaseDirectory, "vendor", "SimConnect.dll")
        };
        foreach (var candidate in candidates)
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                return NativeLibrary.Load(candidate);
        return IntPtr.Zero;
    }

    public ValueTask DisposeAsync()
    {
        lock (lifecycleGate)
        {
            if (disposeTask is null)
            {
                disposed = true;
                stop.Cancel();
                disposeTask = DisposeCoreAsync(worker);
            }
            return new ValueTask(disposeTask);
        }
    }

    private async Task DisposeCoreAsync(Task? runningWorker)
    {
        try
        {
            if (runningWorker is not null)
            {
                try { await runningWorker.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
        finally { stop.Dispose(); }
    }

    public sealed record SimConnectTrafficSnapshot(
        uint ObjectId, string TrackId, string Callsign, double LatitudeDegrees,
        double LongitudeDegrees, double AltitudeFeet, double GroundSpeedKnots,
        double TrueHeadingDegrees, double VerticalSpeedFpm, DateTimeOffset ReceivedAtUtc)
    {
        public string? AiTrafficState { get; init; }
        public string? AircraftModel { get; init; }
    }

    public sealed record SimConnectTelemetrySnapshot(
        double LatitudeDegrees, double LongitudeDegrees, double AltitudeFeet,
        double IndicatedAirspeedKnots, double TrueHeadingDegrees, double VerticalSpeedFpm,
        double? Com1ActiveMhz, double? Com1StandbyMhz,
        double? Com2ActiveMhz, double? Com2StandbyMhz,
        int Com1SpacingMode, int Com2SpacingMode, bool Com1Available, bool Com2Available,
        DateTimeOffset ReceivedAtUtc, bool? OnGround = null, double? GroundSpeedKnots = null)
    {
        public long Generation { get; init; }
        public bool LoadEventsAvailable { get; init; }
        public string? AircraftTitle { get; init; }
        public AircraftFamily DetectedFamily { get; init; } = AircraftFamily.Unknown;
        public string? SelectedFamilyId { get; init; }
        public SimulatorNavigation? Gps { get; init; }
        public string? AtcId { get; init; }
        public string? AircraftModel { get; init; }
        public FbwFlightPhase? FbwPhaseHint { get; init; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public readonly struct SimConnectMessageHeader
    {
        public readonly uint Size;
        public readonly uint Version;
        public readonly uint MessageId;
    }

    private sealed class NativeMethods : ISimConnectNativeApi
    {
        public int SimConnect_Open(out IntPtr handle, string applicationName, IntPtr windowHandle,
            uint userEventWin32, IntPtr eventHandle, uint configIndex) =>
            NativeMethodsPInvoke.SimConnect_Open(out handle, applicationName, windowHandle,
                userEventWin32, eventHandle, configIndex);

        public int SimConnect_CallDispatch(IntPtr handle, SimConnectDispatchProc callback, IntPtr context) =>
            NativeMethodsPInvoke.SimConnect_CallDispatch(handle, callback, context);

        public int SimConnect_AddToDataDefinition(IntPtr handle, uint definitionId, string datumName,
            string unitsName, uint datumType, float epsilon, uint datumId) =>
            NativeMethodsPInvoke.SimConnect_AddToDataDefinition(handle, definitionId, datumName,
                unitsName, datumType, epsilon, datumId);

        public int SimConnect_RequestDataOnSimObject(IntPtr handle, uint requestId, uint definitionId,
            uint objectId, uint period, uint flags, uint origin, uint interval, uint limit) =>
            NativeMethodsPInvoke.SimConnect_RequestDataOnSimObject(handle, requestId, definitionId,
                objectId, period, flags, origin, interval, limit);

        public int SimConnect_RequestDataOnSimObjectType(IntPtr handle, uint requestId, uint definitionId,
            uint radiusMeters, uint objectType) =>
            NativeMethodsPInvoke.SimConnect_RequestDataOnSimObjectType(handle, requestId, definitionId,
                radiusMeters, objectType);

        public int SimConnect_SubscribeToSystemEvent(IntPtr handle, uint eventId, string name) =>
            NativeMethodsPInvoke.SimConnect_SubscribeToSystemEvent(handle, eventId, name);

        public int SimConnect_AddToFacilityDefinition(IntPtr handle, uint definitionId, string field) =>
            NativeMethodsPInvoke.SimConnect_AddToFacilityDefinition(handle, definitionId, field);

        public int SimConnect_RequestFacilityData(IntPtr handle, uint definitionId, uint requestId, string icao, string region) =>
            NativeMethodsPInvoke.SimConnect_RequestFacilityData(handle, definitionId, requestId, icao, region);

        public int SimConnect_Close(IntPtr handle) => NativeMethodsPInvoke.SimConnect_Close(handle);
    }

    private static class NativeMethodsPInvoke
    {
        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_Open", CharSet = CharSet.Ansi,
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_Open(out IntPtr handle, string applicationName,
            IntPtr windowHandle, uint userEventWin32, IntPtr eventHandle, uint configIndex);

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_CallDispatch",
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_CallDispatch(IntPtr handle, SimConnectDispatchProc callback, IntPtr context);

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_AddToDataDefinition", CharSet = CharSet.Ansi,
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_AddToDataDefinition(IntPtr handle, uint definitionId,
            string datumName, string unitsName, uint datumType, float epsilon, uint datumId);

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_RequestDataOnSimObject",
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_RequestDataOnSimObject(IntPtr handle, uint requestId,
            uint definitionId, uint objectId, uint period, uint flags, uint origin, uint interval, uint limit);

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_RequestDataOnSimObjectType",
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_RequestDataOnSimObjectType(IntPtr handle, uint requestId,
            uint definitionId, uint radiusMeters, uint objectType);

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_SubscribeToSystemEvent", CharSet = CharSet.Ansi,
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_SubscribeToSystemEvent(IntPtr handle, uint eventId, string name);

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_AddToFacilityDefinition", CharSet = CharSet.Ansi,
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_AddToFacilityDefinition(IntPtr handle, uint definitionId, string field);
        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_RequestFacilityData", CharSet = CharSet.Ansi,
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_RequestFacilityData(IntPtr handle, uint definitionId, uint requestId, string icao, string region);

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_Close",
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_Close(IntPtr handle);
    }
}
