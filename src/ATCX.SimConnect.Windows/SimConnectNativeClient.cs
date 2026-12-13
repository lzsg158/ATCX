using System.Runtime.InteropServices;

namespace ATCX.SimConnect.Windows;

/// <summary>
/// Minimal native SimConnect connection host for MSFS 2024/2020.
/// All SimConnect calls are serialized on one dedicated worker thread.
/// This class intentionally implements connection/dispatch only; data definitions and
/// event registration are added separately after the native SDK version is verified.
/// </summary>
public sealed class SimConnectNativeClient : IAsyncDisposable
{
    private const uint DispatchPollMilliseconds = 10;
    private const int HResultOk = 0;
    private readonly string clientName;
    private readonly string? dllPath;
    private readonly CancellationTokenSource stop = new();
    private Task? worker;
    private volatile bool connected;
    private volatile string state = "Disconnected";

    public bool IsConnected => connected;
    public string State => state;
    public event EventHandler<string>? StatusChanged;
    public event EventHandler<SimConnectMessageHeader>? MessageReceived;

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
            SetState("Connected; dispatch loop active");

            while (!linked.IsCancellationRequested)
            {
                var dispatchHr = NativeMethods.SimConnect_CallDispatch(handle, DispatchCallback, IntPtr.Zero);
                if (dispatchHr < HResultOk)
                    Marshal.ThrowExceptionForHR(dispatchHr);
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

        [DllImport("SimConnect.dll", EntryPoint = "SimConnect_Close",
            CallingConvention = CallingConvention.StdCall)]
        internal static extern int SimConnect_Close(IntPtr handle);
    }
}
