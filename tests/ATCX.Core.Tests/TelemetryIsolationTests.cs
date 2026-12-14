using ATCX.Core.Airports;
using ATCX.SimConnect.Windows;
using Xunit;
using System.Runtime.InteropServices;

namespace ATCX.Core.Tests;

public class TelemetryIsolationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly double[] Data = [1, 2, 3500, 180, 75, -450, 0, 190];
    // Synthetic test channels only.
    private static readonly double[] Radios = [120, 121, 122, 123, 1, 1, 1, 0];

    [Fact]
    public void MapsFlightAndRadioFieldsSeparately()
    {
        var frame = SimConnectNativeClient.Decode(Data, Radios, Now, Now)!;
        Assert.Equal(3500, frame.AltitudeFeet);
        Assert.Equal(-450, frame.VerticalSpeedFpm);
        Assert.False(frame.OnGround);
        Assert.Equal(190d, frame.GroundSpeedKnots);
        Assert.Equal(123d, frame.Com2StandbyMhz);
        Assert.True(frame.Com1Available);
        Assert.False(frame.Com2Available);
    }

    [Fact]
    public void UnavailableRadioCannotSuppressTelemetry()
    {
        foreach (var radio in new double[]?[] { null, [], [double.NaN,1,1,1,1,1,1,1], Radios })
        {
            var frame = SimConnectNativeClient.Decode(Data, radio, radio == Radios ? Now.AddSeconds(-6) : Now, Now)!;
            Assert.Null(frame.Com1ActiveMhz);
            Assert.False(frame.Com1Available);
            Assert.Equal(3500, frame.AltitudeFeet);
        }
    }

    [Fact]
    public void RejectsTruncatedNonFiniteOrAmbiguousFrames()
    {
        Assert.Null(SimConnectNativeClient.Decode(Data[..6], null, Now, Now));
        foreach (int i in Enumerable.Range(0, Data.Length))
        {
            var copy = Data.ToArray();
            copy[i] = double.NaN;
            Assert.Null(SimConnectNativeClient.Decode(copy, null, Now, Now));
        }
        Assert.Null(SimConnectNativeClient.Decode([1,2,3,4,5,6,7,8], null, Now, Now));
    }

    [Fact]
    public void InvalidAirportAndNavaidRowsDoNotBecomeZeroCoordinates()
    {
        const string csv = "ident,iso_country,latitude_deg,longitude_deg\nA,CN,,1\nB,HK,1,oops\nC,TW,1,Infinity\nD,MO,1,2";
        var dataset = new OurAirportsCsvImporter().Import(new StringReader(csv),
            new StringReader("id"), new StringReader("id"), new StringReader(csv));
        Assert.Equal("D", Assert.Single(dataset.Airports).Ident);
        Assert.Equal("D", Assert.Single(dataset.Navaids).Ident);
    }

    [Fact]
    public async Task NativeOpenFailureIsReportedWithoutLeakingHandle()
    {
        var api = new FakeNativeApi { OpenResult = unchecked((int)0x80004005) };
        var client = new SimConnectNativeClient(api);

        await Assert.ThrowsAsync<COMException>(async () => await client.StartAsync());

        Assert.False(client.IsConnected);
        Assert.Equal(0, api.CloseCalls);
        try { await client.DisposeAsync(); } catch (COMException) { }
    }

    [Fact]
    public async Task RequiredTelemetryRegistrationFailureFailsStartupAndClosesHandle()
    {
        var api = new FakeNativeApi();
        api.FailedDefinitionIds.Add(1);
        var client = new SimConnectNativeClient(api);

        await Assert.ThrowsAsync<COMException>(async () => await client.StartAsync());

        Assert.False(client.IsConnected);
        Assert.Equal(1, api.CloseCalls);
        try { await client.DisposeAsync(); } catch (COMException) { }
    }

    [Fact]
    public async Task OptionalRadioAndTrafficFailuresDoNotBlockRequiredTelemetry()
    {
        var api = new FakeNativeApi();
        api.FailedDefinitionIds.Add(2); // AI traffic
        api.FailedDefinitionIds.Add(3); // COM radio
        api.FailedDefinitionIds.Add(5); // GPS
        var client = new SimConnectNativeClient(api);

        await client.StartAsync();
        Assert.True(client.IsConnected);
        Assert.Contains("COM request=False", client.State);
        Assert.Contains("AI request=False", client.State);

        await Task.WhenAll(client.DisposeAsync().AsTask(), client.DisposeAsync().AsTask());
        Assert.False(client.IsConnected);
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public async Task DisposeBeforeStartIsSafeAndPreventsLaterStart()
    {
        var api = new FakeNativeApi();
        var client = new SimConnectNativeClient(api);

        await client.DisposeAsync();
        await client.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await client.StartAsync());
        Assert.Equal(0, api.CloseCalls);
    }

    [Fact]
    public async Task PreCancelledStartupDoesNotOpenNativeHandle()
    {
        var api = new FakeNativeApi();
        var client = new SimConnectNativeClient(api);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await client.StartAsync(cancellation.Token));
        await client.Completion;

        Assert.Equal(0, api.OpenCalls);
        Assert.Equal(0, api.CloseCalls);
        Assert.False(client.IsConnected);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task ExternalCancellationStopsDispatchAndClosesHandle()
    {
        var api = new FakeNativeApi();
        var client = new SimConnectNativeClient(api);
        using var cancellation = new CancellationTokenSource();

        await client.StartAsync(cancellation.Token);
        cancellation.Cancel();
        await client.Completion;

        Assert.False(client.IsConnected);
        Assert.Equal("Disconnected", client.State);
        Assert.Equal(1, api.CloseCalls);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task DispatchFailureAfterStartupClosesNativeHandleAndMarksDisconnected()
    {
        var api = new FakeNativeApi { DispatchResult = unchecked((int)0x80004005) };
        var client = new SimConnectNativeClient(api);

        await client.StartAsync();
        for (var i = 0; i < 100 && client.IsConnected; i++)
            await Task.Delay(5);

        Assert.False(client.IsConnected);
        Assert.Equal("Disconnected", client.State);
        Assert.Equal(1, api.CloseCalls);
        await Assert.ThrowsAsync<COMException>(async () => await client.DisposeAsync());
    }

    private sealed class FakeNativeApi : ISimConnectNativeApi
    {
        public int OpenResult { get; init; }
        public int DispatchResult { get; init; }
        public HashSet<uint> FailedDefinitionIds { get; } = [];
        public int OpenCalls { get; private set; }
        public int CloseCalls { get; private set; }

        public int SimConnect_Open(out IntPtr handle, string applicationName, IntPtr windowHandle,
            uint userEventWin32, IntPtr eventHandle, uint configIndex)
        {
            OpenCalls++;
            handle = OpenResult < 0 ? IntPtr.Zero : new IntPtr(123);
            return OpenResult;
        }

        public int SimConnect_CallDispatch(IntPtr handle, SimConnectDispatchProc callback, IntPtr context) =>
            DispatchResult;

        public int SimConnect_AddToDataDefinition(IntPtr handle, uint definitionId, string datumName,
            string unitsName, uint datumType, float epsilon, uint datumId) =>
            FailedDefinitionIds.Contains(definitionId) ? unchecked((int)0x80004005) : 0;

        public int SimConnect_RequestDataOnSimObject(IntPtr handle, uint requestId, uint definitionId,
            uint objectId, uint period, uint flags, uint origin, uint interval, uint limit) => 0;

        public int SimConnect_RequestDataOnSimObjectType(IntPtr handle, uint requestId, uint definitionId,
            uint radiusMeters, uint objectType) => 0;

        public int SimConnect_Close(IntPtr handle)
        {
            CloseCalls++;
            return 0;
        }
    }

}
