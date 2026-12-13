using System.Runtime.InteropServices;

namespace ATCX.SimConnect.Windows;

/// <summary>
/// Native SimConnect connection host for MSFS 2024/2020.
/// All SimConnect calls are serialized on one dedicated worker thread.
/// Reads user-aircraft telemetry and periodically snapshots nearby AI aircraft.
/// </summary>
public sealed class SimConnectNativeClient : IAsyncDisposable
{
    private const uint DispatchPollMilliseconds = 10;
    private const int HResultOk = 0;
    private const uint UserObjectId = 0;
    private const uint DefinitionTelemetry = 1;
    private const uint RequestTelemetry = 1;
    private const uint DefinitionTraffic = 2;
    private const uint RequestTraffic = 2;
    private const uint SimConnectObjectTypeAircraft = 2;
    private const uint TrafficSearchRadiusMeters = 200_000;
    private const uint TrafficRefreshMilliseconds = 2_000;
    private const int TrafficDataOffset = 40;
    private const int TrafficStringOffset = TrafficDataOffset + 6 * sizeof(double);
    private const int TrafficString32Bytes = 32;
    private const uint SimConnectPeriodSecond = 4;
    private const uint ReceiveSimObjectData = 8;
    private const uint ReceiveSimObjectDataByType = 9;
    private const int SimObjectDataOffset = 40;
    private static readonly string[] TelemetryVariables =
    {
        "PLANE LATITUDE", "PLANE LONGITUDE", "PLANE ALTITUDE",
        "AIRSPEED INDICATED", "PLANE HEADING DEGREES TRUE", "VERTICAL SPEED",
        "COM ACTIVE FREQUENCY:1", "COM STANDBY FREQUENCY:1",
        "COM ACTIVE FREQUENCY:2", "COM STANDBY FREQUENCY:2",
        "COM SPACING MODE:1", "COM SPACING MODE:2",
        "COM AVAILABLE:1", "COM AVAILABLE:2"
    };
    private readonly string clientName;
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<uint, SimConnectTrafficSnapshot> trafficSnapshot = new();
    private DateTimeOffset nextTrafficRequestUtc = DateTimeOffset.MinValue;
    private Task? worker;
    private volatile bool connected;
    private volatile string state = "Disconnected";

    public bool IsConnected => connected;
    public string State => state;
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
        this.clientName = string.IsNullOrWhiteSpace(clientName) ? "ATCX" : clientName;
        if (!string.IsNullOrWhiteSpace(dllPath))
            Environment.SetEnvironmentVariable("ATCX_SIMCONNECT_DLL", dllPath);
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (worker is not null) throw new InvalidOperationException("SimConnect client has already been started.");
        worker = Task.Run(() => RunAsync(cancellationToken), CancellationToken.None);
        return Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken externalToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, externalToken);
        IntPtr handle = IntPtr.Zero;
        try
        {
            SetState("Loading SimConnect native library");
            var hr = NativeMethods.SimConnect_Open(out handle, clientName, IntPtr.Zero, 0, IntPtr.Zero, 0);
            if (hr < HResultOk || handle == IntPtr.Zero)
                Marshal.ThrowExceptionForHR(hr < HResultOk ? hr : unchecked((int)0x80004005));

            connected = true;
            RegisterTelemetry(handle);
            RegisterTrafficDefinition(handle);
            RequestTrafficSnapshot(handle);
            nextTrafficRequestUtc = DateTimeOffset.UtcNow.AddMilliseconds(TrafficRefreshMilliseconds);
            SetState("Connected; user telemetry and nearby AI traffic requests active");

            while (!linked.IsCancellationRequested)
            {
                var dispatchHr = NativeMethods.SimConnect_CallDispatch(handle, DispatchCallback, IntPtr.Zero);
                if (dispatchHr < HResultOk)
                    Marshal.ThrowExceptionForHR(dispatchHr);
                if (DateTimeOffset.UtcNow >= nextTrafficRequestUtc)
                {
                    RequestTrafficSnapshot(handle);
                    nextTrafficRequestUtc = DateTimeOffset.UtcNow.AddMilliseconds(TrafficRefreshMilliseconds);
                }
                await Task.Delay((int)DispatchPollMilliseconds, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            SetState("Disconnecting");
        }
        catch (DllNotFoundException ex)
        {
            SetState("SimConnect native DLL not found: " + ex.Message);
            throw;
        }
        catch (Exception ex)
        {
            SetState("Connection error: " + ex.Message);
            throw;
        }
        finally
        {
            connected = false;
            if (handle != IntPtr.Zero)
            {
                try { NativeMethods.SimConnect_Close(handle); }
                catch { /* Preserve the original connection/dispatch failure. */ }
            }
            SetState("Disconnected");
        }
    }

    private void DispatchCallback(IntPtr data, uint size, IntPtr context)
    {
        if (data == IntPtr.Zero || size < Marshal.SizeOf<SimConnectMessageHeader>()) return;
        var header = Marshal.PtrToStructure<SimConnectMessageHeader>(data);
        MessageReceived?.Invoke(this, header);
        if (header.MessageId != ReceiveSimObjectData && header.MessageId != ReceiveSimObjectDataByType) return;
        if (size < SimObjectDataOffset) return;
        var requestId = unchecked((uint)Marshal.ReadInt32(data, 12));
        if (requestId == RequestTraffic && header.MessageId == ReceiveSimObjectDataByType)
        {
            DispatchTrafficData(data, size);
            return;
        }
        if (requestId != RequestTelemetry || header.MessageId != ReceiveSimObjectData ||
            size < SimObjectDataOffset + TelemetryVariables.Length * sizeof(double)) return;
        var values = new double[TelemetryVariables.Length];
        for (var i = 0; i < values.Length; i++)
            values[i] = Marshal.PtrToStructure<double>(IntPtr.Add(data, SimObjectDataOffset + i * sizeof(double)));
        TelemetryUpdated?.Invoke(this, new SimConnectTelemetrySnapshot(
            values[0], values[1], values[2], values[3], values[4], values[5],
            values[6], values[7], values[8], values[9],
            (int)values[10], (int)values[11], values[12] > 0, values[13] > 0, DateTimeOffset.UtcNow));
    }

    private static void RegisterTrafficDefinition(IntPtr handle)
    {
        var fields = new (string Name, string Units, uint Type)[]
        {
            ("PLANE LATITUDE", "degrees", 0),
            ("PLANE LONGITUDE", "degrees", 0),
            ("PLANE ALTITUDE", "feet", 0),
            ("GROUND VELOCITY", "knots", 0),
            ("PLANE HEADING DEGREES TRUE", "degrees", 0),
            ("VERTICAL SPEED", "feet per minute", 0),
            ("ATC ID", "NULL", 6)
        };
        for (uint i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var hr = NativeMethods.SimConnect_AddToDataDefinition(handle, DefinitionTraffic,
                field.Name, field.Units, field.Type, 0, i);
            if (hr < HResultOk) Marshal.ThrowExceptionForHR(hr);
        }
    }

    private void RequestTrafficSnapshot(IntPtr handle)
    {
        var expiry = DateTimeOffset.UtcNow.AddSeconds(-6);
        foreach (var staleId in trafficSnapshot.Where(x => x.Value.ReceivedAtUtc < expiry).Select(x => x.Key).ToArray())
            trafficSnapshot.Remove(staleId);
        TrafficUpdated?.Invoke(this, trafficSnapshot.Values.ToArray());
        var hr = NativeMethods.SimConnect_RequestDataOnSimObjectType(handle, RequestTraffic,
            DefinitionTraffic, TrafficSearchRadiusMeters, SimConnectObjectTypeAircraft);
        if (hr < HResultOk) Marshal.ThrowExceptionForHR(hr);
    }

    private void DispatchTrafficData(IntPtr data, uint size)
    {
        const int requiredSize = TrafficStringOffset + TrafficString32Bytes;
        if (size < requiredSize) return;
        var objectId = unchecked((uint)Marshal.ReadInt32(data, 16));
        if (objectId == UserObjectId) return;
        var values = new double[6];
        for (var i = 0; i < values.Length; i++)
            values[i] = Marshal.PtrToStructure<double>(IntPtr.Add(data, TrafficDataOffset + i * sizeof(double)));
        if (!double.IsFinite(values[0]) || values[0] is < -90 or > 90 ||
            !double.IsFinite(values[1]) || values[1] is < -180 or > 180) return;
        var verticalSpeedFpm = values[5];
        if (!double.IsFinite(verticalSpeedFpm)) return;
        var callSignBytes = new byte[TrafficString32Bytes];
        Marshal.Copy(IntPtr.Add(data, TrafficStringOffset), callSignBytes, 0, callSignBytes.Length);
        var terminator = Array.IndexOf(callSignBytes, (byte)0);
        var callSign = System.Text.Encoding.ASCII.GetString(callSignBytes, 0, terminator < 0 ? callSignBytes.Length : terminator).Trim();
        if (string.IsNullOrWhiteSpace(callSign)) callSign = $"AI-{objectId}";
        var track = new SimConnectTrafficSnapshot(objectId, $"MSFS-AI-{objectId}", callSign,
            values[0], values[1], values[2], values[3], values[4], verticalSpeedFpm, DateTimeOffset.UtcNow);
        trafficSnapshot[objectId] = track;

        var entryNumber = unchecked((uint)Marshal.ReadInt32(data, 28));
        var totalEntries = unchecked((uint)Marshal.ReadInt32(data, 32));
        if (totalEntries > 0 && entryNumber >= totalEntries)
        {
            var current = trafficSnapshot.Values.ToArray();
            TrafficUpdated?.Invoke(this, current);
        }
    }

    private static void RegisterTelemetry(IntPtr handle)
    {
        for (uint i = 0; i < TelemetryVariables.Length; i++)
        {
            var hr = NativeMethods.SimConnect_AddToDataDefinition(handle, DefinitionTelemetry,
                TelemetryVariables[i], i switch
                {
                    0 or 1 or 4 => "degrees",
                    2 => "feet",
                    3 => "knots",
                    5 => "feet per minute",
                    6 or 7 or 8 or 9 => "MHz",
                    _ => "number"
                }, 0, 0, i);
            if (hr < HResultOk) Marshal.ThrowExceptionForHR(hr);
        }
        var requestHr = NativeMethods.SimConnect_RequestDataOnSimObject(handle, RequestTelemetry,
            DefinitionTelemetry, UserObjectId, SimConnectPeriodSecond, 0, 0, 0, 0);
        if (requestHr < HResultOk) Marshal.ThrowExceptionForHR(requestHr);
    }

    private void SetState(string value)
    {
        state = value;
        StatusChanged?.Invoke(this, value);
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

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        if (worker is not null)
        {
            try { await worker.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        stop.Dispose();
    }

    public sealed record SimConnectTrafficSnapshot(
        uint ObjectId, string TrackId, string Callsign, double LatitudeDegrees,
        double LongitudeDegrees, double AltitudeFeet, double GroundSpeedKnots,
        double TrueHeadingDegrees, double VerticalSpeedFpm, DateTimeOffset ReceivedAtUtc);

    public sealed record SimConnectTelemetrySnapshot(
        double LatitudeDegrees, double LongitudeDegrees, double AltitudeFeet,
        double IndicatedAirspeedKnots, double TrueHeadingDegrees, double VerticalSpeedFpm,
        double? Com1ActiveMhz, double? Com1StandbyMhz,
        double? Com2ActiveMhz, double? Com2StandbyMhz,
        int Com1SpacingMode, int Com2SpacingMode, bool Com1Available, bool Com2Available,
        DateTimeOffset ReceivedAtUtc);

    [StructLayout(LayoutKind.Sequential)]
    public readonly struct SimConnectMessageHeader
    {
        public readonly uint Size;
        public readonly uint Version;
        public readonly uint MessageId;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DispatchProc(IntPtr data, uint size, IntPtr context);

    private static class NativeMethods
    {
        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_Open", CharSet = CharSet.Ansi,
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_Open(out IntPtr handle, string applicationName,
            IntPtr windowHandle, uint userEventWin32, IntPtr eventHandle, uint configIndex);

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_CallDispatch",
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_CallDispatch(IntPtr handle, DispatchProc callback, IntPtr context);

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

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_Close",
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_Close(IntPtr handle);
    }
}
