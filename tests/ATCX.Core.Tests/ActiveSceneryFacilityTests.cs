using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using ATCX.Core.Airports;
using ATCX.SimConnect.Windows;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ActiveSceneryFacilityTests
{
    private static void U(byte[] b,int i,uint x) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i),x);
    private static void F(byte[] b,int i,float x) => BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(i),x);
    private static void D(byte[] b,int i,double x) => BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(i),x);
    private static byte[] Frame(uint request,uint id,uint parent,uint kind,uint index,uint count,byte[] data)
    {
        var frame = new byte[40+data.Length];
        U(frame,0,(uint)frame.Length); U(frame,8,29); U(frame,12,request); U(frame,16,id);
        U(frame,20,parent); U(frame,24,kind); U(frame,28,kind==0?0u:1u);
        U(frame,32,index); U(frame,36,count); data.CopyTo(frame,40);
        return frame;
    }
    private static byte[] End(uint request)
    {
        var end = new byte[16]; U(end,0,16); U(end,8,30); U(end,12,request); return end;
    }
    private static byte[][] Frames(uint request=79,string icao="ZBAD",float bias=40)
    {
        var root = new byte[60]; Encoding.ASCII.GetBytes(icao).CopyTo(root,0); D(root,8,39.5); D(root,16,116.4);
        var counts = new uint[]{1,2,2,1,1,1,1,1,1};
        for (var i=0;i<counts.Length;i++) U(root,24+i*4,counts[i]);
        var runway=new byte[44]; D(runway,0,39.5); D(runway,8,116.4); F(runway,16,185); F(runway,20,3500);
        F(runway,24,60); U(runway,28,18); U(runway,32,1); U(runway,36,36); U(runway,40,2);
        var normal=new byte[16]; U(normal,0,1); F(normal,8,20);
        var hold=new byte[16]; U(hold,0,2); F(hold,8,bias);
        var taxi=new byte[28]; U(taxi,0,1); U(taxi,8,1); F(taxi,16,20);
        var apron=new byte[28]; U(apron,0,3); U(apron,4,1); F(apron,16,16);
        var parking=new byte[32]; U(parking,0,8); U(parking,4,10); U(parking,12,5); F(parking,20,20);
        var name=new byte[32]; name[0]=(byte)'A';
        var frequency=new byte[72]; U(frequency,0,6); U(frequency,4,118100000);
        var arrival=new byte[8]; arrival[0]=(byte)'A';
        var departure=new byte[8]; departure[0]=(byte)'D';
        var approach=new byte[16]; U(approach,0,4); U(approach,8,18);
        return [
            Frame(request,10,0,0,0,0,root), Frame(request,11,10,1,0,1,runway),
            Frame(request,12,10,14,0,2,normal), Frame(request,13,10,14,1,2,hold),
            Frame(request,14,10,16,0,2,taxi), Frame(request,15,10,16,1,2,apron),
            Frame(request,16,10,15,0,1,parking), Frame(request,17,10,17,0,1,name),
            Frame(request,18,10,3,0,1,frequency), Frame(request,19,10,11,0,1,arrival),
            Frame(request,20,10,10,0,1,departure), Frame(request,21,10,5,0,1,approach)
        ];
    }
    private static AirportFacilityResult Read(byte[][] frames, long generation=9)
    {
        var capture=new FacilityCapture("ZBAD",generation,79);
        foreach(var frame in frames) capture.Add(frame);
        return capture.Finish(DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void TypedSnapshotHasNoVerificationOrCsvConversion()
    {
        var snapshot=Assert.IsType<ActiveSceneryAirportSnapshot>(Read(Frames().Reverse().ToArray()).Snapshot);
        Assert.Equal("ZBAD",snapshot.Icao); Assert.Equal(9,snapshot.Generation);
        Assert.Equal(18,Assert.Single(snapshot.Runways).Primary);
        Assert.Equal(40,Assert.Single(snapshot.TaxiPoints, p=>p.IsHoldShort).BiasXMetres);
        Assert.Equal(5u,Assert.Single(snapshot.Parking).Number);
        Assert.Equal(118100000,Assert.Single(snapshot.Frequencies).Hertz);
        Assert.Single(snapshot.Arrivals); Assert.Single(snapshot.Departures); Assert.Single(snapshot.Approaches);
        Assert.False(snapshot.OperationallyVerified);
        Assert.Null(snapshot.VerifiedSceneryPackage);
        Assert.Empty(typeof(ActiveSceneryAirportSnapshot).GetConstructors());
        var rows=Assert.IsAssignableFrom<IList<AirportFacilityPoint>>(snapshot.TaxiPoints);
        Assert.Throws<NotSupportedException>(()=>rows[0]=new(2,0,4,4));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("missing-path")]
    [InlineData("missing-hold-row")]
    [InlineData("path-number")]
    [InlineData("path-designator")]
    [InlineData("parking-name")]
    [InlineData("parking-suffix")]
    [InlineData("count")]
    [InlineData("parent")]
    [InlineData("duplicate")]
    [InlineData("wrong-airport")]
    [InlineData("truncated")]
    [InlineData("wrong-abi")]
    [InlineData("points")]
    [InlineData("parking")]
    [InlineData("nan")]
    [InlineData("huge")]
    public void MalformedNeverCreatesSnapshot(string error)
    {
        var f=Frames();
        switch(error)
        {
            case "missing-path": f=f.Where((_,i)=>i!=4).ToArray(); break;
            case "missing-hold-row": f=f.Where((_,i)=>i!=3).ToArray(); break;
            case "path-number": U(f[4],60,45); break;
            case "path-designator": U(f[4],64,7); break;
            case "parking-name": U(f[6],44,38); break;
            case "parking-suffix": U(f[6],48,uint.MaxValue); break;
            case "missing": f=f[..^1]; break;
            case "count": U(f[2],36,1); break;
            case "parent": U(f[2],20,99); break;
            case "duplicate": f=[..f,f[2]]; break;
            case "wrong-airport": f=Frames(79,"ZSJN"); break;
            case "truncated": f[2]=f[2][..^1]; break;
            case "wrong-abi": f[2]=f[2][..^3]; U(f[2],0,(uint)f[2].Length); break;
            case "points": U(f[4],48,88); break;
            case "parking": U(f[5],48,88); break;
            case "nan": F(f[3],48,float.NaN); break;
            case "huge": U(f[0],64,1_000_000); break;
        }
        var result=Read(f);
        Assert.Equal(AirportFacilityStatus.Incomplete,result.Status);
        Assert.Null(result.Snapshot);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(4, true)]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    public void ParkingConnectivityUsesOnlyTaxiAndPath(int type, bool connected)
    {
        var f = Frames();
        U(f[5],44,0); // Stand 0 -> normal point 0; only path 0 leads to hold point 1.
        U(f[4],40,(uint)type);
        var snapshot = Read(f.Reverse().ToArray()).Snapshot!;
        var report = snapshot.GroundDiagnostics;
        Assert.Equal(1, Assert.Single(report.HoldPointIndices));
        Assert.Equal(connected, report.ParkingIndicesWithoutHoldConnection.Count == 0);
        if (!connected) Assert.Equal(0, Assert.Single(report.ParkingIndicesWithoutHoldConnection));
        Assert.False(snapshot.OperationallyVerified);
    }

    [Fact]
    public void MissingHoldOrZeroWidthNeverProducesConnectivityOrApproval()
    {
        var f = Frames();
        U(f[5],44,0);
        F(f[4],56,0);
        var first = Read(f).Snapshot!;
        Assert.Single(first.GroundDiagnostics.ParkingIndicesWithoutHoldConnection);
        F(f[4],56,20); U(f[3],40,1);
        var second = Read(f).Snapshot!;
        Assert.Empty(second.GroundDiagnostics.HoldPointIndices);
        Assert.Single(second.GroundDiagnostics.ParkingIndicesWithoutHoldConnection);
        Assert.False(second.OperationallyVerified);
        Assert.Single(first.GroundDiagnostics.HoldPointIndices);
    }

    [Theory]
    [InlineData(18, 1, 0)]
    [InlineData(36, 2, 0)]
    [InlineData(18, 2, null)]
    [InlineData(0, 0, null)]
    [InlineData(17, 1, null)]
    public void OnlyUniqueExplicitRunwayEndsLinkToTheCurrentCapture(int number, int designator, int? expected)
    {
        var f = Frames();
        U(f[4],40,2); U(f[4],60,(uint)number); U(f[4],64,(uint)designator);
        var snapshot = Read(f).Snapshot!;
        var link = Assert.Single(snapshot.GroundDiagnostics.RunwayLinks);
        Assert.Equal(0, link.PathIndex);
        Assert.Equal(expected, link.RunwayIndex);
        Assert.False(snapshot.OperationallyVerified);
        Assert.Null(snapshot.VerifiedSceneryPackage);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(snapshot);
        Assert.Equal(0,json.GetProperty("GroundDiagnostics").GetProperty("RunwayLinks")[0].GetProperty("PathIndex").GetInt32());
    }

    [Theory]
    [InlineData(37, 4)]
    [InlineData(44, 5)]
    [InlineData(44, 6)]
    public void CompassRunwaysWaterAndLetterDesignatorsAndGateZRemainDiagnostic(int number, int designator)
    {
        var f = Frames();
        U(f[1],68,(uint)number); U(f[1],72,(uint)designator);
        U(f[4],40,2); U(f[4],60,(uint)number); U(f[4],64,(uint)designator);
        U(f[6],40,15); U(f[6],44,37); U(f[6],48,37);
        var result = Read(f);
        Assert.Equal(AirportFacilityStatus.CapturedUnverified,result.Status);
        var capture = Assert.IsType<ActiveSceneryAirportSnapshot>(result.Snapshot);
        Assert.Equal(0,Assert.Single(capture.GroundDiagnostics.RunwayLinks).RunwayIndex);
        Assert.Equal(37,Assert.Single(capture.Parking).Suffix);
        Assert.False(capture.OperationallyVerified);
    }

    [Fact]
    public void DuplicateRunwayNamesDoNotResolveByProximityOrPacketOrder()
    {
        var f = Frames();
        U(f[4],40,2); U(f[4],60,18); U(f[4],64,1);
        U(f[0],64,2); U(f[1],36,2);
        var duplicate = Frame(79,22,10,1,1,2,f[1][40..]);
        D(duplicate,40,39.51);
        var capture = Read([duplicate, ..f]).Snapshot!;
        Assert.Null(Assert.Single(capture.GroundDiagnostics.RunwayLinks).RunwayIndex);
        Assert.False(capture.OperationallyVerified);
    }

    [Fact]
    public void ContradictoryLegacyCsvDoesNotAlterCaptureOrRescueMissingRows()
    {
        static NationalAirportDataset Legacy(string lat,string rwy,string frequency) => new OurAirportsCsvImporter().Import(
            new StringReader($"ident,name,type,iso_country,latitude_deg,longitude_deg,taxi_path,parking\nZBAD,Directory,large_airport,CN,{lat},115,A9,19"),
            new StringReader($"airport_ident,le_ident,he_ident\nZBAD,{rwy},36"),
            new StringReader($"airport_ident,type,frequency_mhz\nZBAD,TWR,{frequency}"),
            new StringReader("ident,iso_country"));
        var old=Legacy("20","08","130.0");
        var changed=Legacy("45","27","122.0");
        Assert.NotEqual(old.Airports.Single().Position,changed.Airports.Single().Position);
        Assert.NotEqual(old.Runways.Single(),changed.Runways.Single());
        Assert.NotEqual(old.Frequencies.Single(),changed.Frequencies.Single());
        var baseline=Read(Frames()).Snapshot!;
        Assert.Equal(baseline.Fingerprint,Read(Frames().Reverse().ToArray(),12).Snapshot!.Fingerprint);
        Assert.NotEqual(baseline.Fingerprint,Read(Frames(bias:80)).Snapshot!.Fingerprint);
        Assert.Null(Read(Frames()[..4]).Snapshot);
    }

    [Fact]
    public async Task SimConnectDispatchSeparatesAirportAbaAndSourceReload()
    {
        var native=new FakeNative();
        await using var client=new SimConnectNativeClient(native);
        await client.StartAsync();
        var a1=client.CaptureAirportFacilitiesAsync("ZBAD");
        var req1=await native.Ticket();
        var b=client.CaptureAirportFacilitiesAsync("ZSJN");
        var req2=await native.Ticket();
        var a2=client.CaptureAirportFacilitiesAsync("ZBAD");
        var req3=await native.Ticket();
        Assert.Equal(AirportFacilityStatus.SourceChanged,(await a1).Status);
        Assert.Equal(AirportFacilityStatus.SourceChanged,(await b).Status);
        Assert.Equal(3,new[]{req1,req2,req3}.Distinct().Count());
        native.Emit(Frames(req1)); native.Emit([End(req1)]);
        native.Emit(Frames(req2,"ZSJN")); native.Emit([End(req2)]);
        native.Emit(Frames(req3,bias:75)); native.Emit([End(req3)]);
        var accepted=(await a2.WaitAsync(TimeSpan.FromSeconds(6))).Snapshot!;
        Assert.Equal(req3,accepted.RequestId);
        Assert.Equal(75,accepted.TaxiPoints[1].BiasXMetres);
        var reload=new byte[24]; U(reload,0,24); U(reload,8,6); U(reload,16,102);
        var old=client.CaptureAirportFacilitiesAsync("ZSJN");
        var req4=await native.Ticket();
        native.Emit([reload, ..Frames(req4,"ZSJN"),End(req4)]);
        Assert.Equal(AirportFacilityStatus.SourceChanged,(await old.WaitAsync(TimeSpan.FromSeconds(6))).Status);
        Assert.NotEqual(accepted.Generation,client.Generation);
        Assert.Single(native.Fields, f=>f=="OPEN AIRPORT");
        Assert.Single(native.Fields, f=>f=="CLOSE AIRPORT");
    }

    [Fact]
    public async Task PartialDataAndDisconnectDoNotYieldSnapshots()
    {
        var native=new FakeNative();
        await using var client=new SimConnectNativeClient(native);
        await client.StartAsync();
        var pending=client.CaptureAirportFacilitiesAsync("ZBAD");
        var req=await native.Ticket();
        native.Emit([..Frames(req)[..4],End(req)]);
        Assert.Equal(AirportFacilityStatus.Incomplete,(await pending.WaitAsync(TimeSpan.FromSeconds(6))).Status);
        var disconnected=client.CaptureAirportFacilitiesAsync("ZSJN");
        await native.Ticket();
        await client.DisposeAsync();
        var result=await disconnected.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.Equal(AirportFacilityStatus.SourceChanged,result.Status);
        Assert.Null(result.Snapshot);
    }

    [Fact]
    public async Task TimeoutRetiresRequestBeforeLateEnd()
    {
        var native=new FakeNative();
        await using var client=new SimConnectNativeClient(native);
        await client.StartAsync();
        var pending=client.CaptureAirportFacilitiesAsync("ZBAD");
        var old=await native.Ticket();
        native.Emit(Frames(old));
        var timedOut=await pending.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(AirportFacilityStatus.Timeout,timedOut.Status);
        Assert.Null(timedOut.Snapshot);
        var next=client.CaptureAirportFacilitiesAsync("ZBAD");
        var request=await native.Ticket();
        native.Emit([End(old), ..Frames(request), End(request)]);
        Assert.Equal(request,(await next.WaitAsync(TimeSpan.FromSeconds(6))).Snapshot!.RequestId);
    }

    [Fact]
    public async Task QuitBeforeFacilityEndNeverPublishesCapture()
    {
        var native=new FakeNative();
        await using var client=new SimConnectNativeClient(native);
        await client.StartAsync();
        var pending=client.CaptureAirportFacilitiesAsync("ZBAD");
        var id=await native.Ticket();
        var quit=new byte[12];U(quit,0,12);U(quit,8,3);
        native.Emit([..Frames(id),quit,End(id)]);
        var result=await pending.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.Equal(AirportFacilityStatus.SourceChanged,result.Status);
        Assert.Null(result.Snapshot);
    }

    private const string Pack = "TEST-SCENERY|1.0|10";
    private const string Counts = "1/2/3/1/1";

    private static byte[][] ReviewedRows(uint request)
    {
        var f = Frames(request);
        U(f[0],72,3); // airport N_TAXI_PATHS
        U(f[4],36,3); U(f[5],36,3);
        var runway = f[4][40..];
        U(runway,0,2); U(runway,20,18); U(runway,24,1);
        return [..f,Frame(request,22,10,16,2,3,runway)];
    }

    private static async Task<ActiveSceneryAirportSnapshot> Acquire(SimConnectNativeClient client,
        FakeNative native, Action<byte[][]>? alter = null)
    {
        var pending = client.CaptureAirportFacilitiesAsync("ZBAD");
        var request = await native.Ticket();
        var f = ReviewedRows(request);
        alter?.Invoke(f);
        native.Emit([..f,End(request)]);
        return Assert.IsType<ActiveSceneryAirportSnapshot>((await pending.WaitAsync(TimeSpan.FromSeconds(6))).Snapshot);
    }

    [Fact]
    public async Task LocalComparisonRequiresThisClientAndThisRequestEvenForIdenticalContents()
    {
        var native = new FakeNative();
        await using var client = new SimConnectNativeClient(native);
        await client.StartAsync();
        var first = await Acquire(client,native);
        var expected = Read(ReviewedRows(79)).Snapshot!;
        FacilityComparison Compare(ActiveSceneryAirportSnapshot capture) =>
            client.CompareAirportReference(capture,"ZBAD",Pack,Pack,expected.Fingerprint,Counts);
        Assert.Equal(Counts,first.GroundReviewCounts);
        Assert.Equal(FacilityComparison.NotCurrent,Compare(expected));
        Assert.Equal(FacilityComparison.MatchesOperatorReference,Compare(first));
        Assert.True(client.HasCurrentAirportComparison(first,"ZBAD",Pack));
        Assert.False(first.OperationallyVerified);
        Assert.Null(first.VerifiedSceneryPackage);
        var second = await Acquire(client,native);
        Assert.Equal(first.Fingerprint,second.Fingerprint);
        Assert.NotEqual(first.RequestId,second.RequestId);
        Assert.False(client.HasCurrentAirportComparison(first,"ZBAD",Pack));
        Assert.Equal(FacilityComparison.NotCurrent,Compare(first));
        Assert.Equal(FacilityComparison.MatchesOperatorReference,Compare(second));
        Assert.False(client.HasCurrentAirportComparison(second,"ZBAD",Pack+"1"));
        Assert.False(client.HasCurrentAirportComparison(second,"ZBAD",Pack));
        Assert.Equal(FacilityComparison.NotCurrent,Compare(second));

        var foreign = new FakeNative();
        await using var other = new SimConnectNativeClient(foreign);
        await other.StartAsync();
        var elsewhere = await Acquire(other,foreign);
        var third = await Acquire(client,native);
        Assert.Equal(third.Fingerprint,elsewhere.Fingerprint);
        Assert.Equal(FacilityComparison.NotCurrent,Compare(elsewhere));
        Assert.Equal(FacilityComparison.MatchesOperatorReference,Compare(third));
        client.ClearAirportComparison();
        Assert.Equal(FacilityComparison.NotCurrent,Compare(third));
    }

    [Theory]
    [InlineData("airport",FacilityComparison.IdentityMismatch)]
    [InlineData("version",FacilityComparison.IdentityMismatch)]
    [InlineData("priority",FacilityComparison.IdentityMismatch)]
    [InlineData("relabel",FacilityComparison.IdentityMismatch)]
    [InlineData("blank",FacilityComparison.IdentityMismatch)]
    [InlineData("counts",FacilityComparison.ContentMismatch)]
    [InlineData("sha",FacilityComparison.ContentMismatch)]
    [InlineData("width",FacilityComparison.ContentMismatch)]
    [InlineData("parking",FacilityComparison.ContentMismatch)]
    public async Task EarlierMatchIsRevokedByReferenceMismatch(string issue, FacilityComparison expected)
    {
        var native = new FakeNative();
        await using var client = new SimConnectNativeClient(native);
        await client.StartAsync();
        var capture = await Acquire(client,native);
        Assert.Equal(FacilityComparison.MatchesOperatorReference,
            client.CompareAirportReference(capture,"ZBAD",Pack,Pack,capture.Fingerprint,Counts));
        var rows = ReviewedRows(79);
        if (issue == "width") F(rows[1],64,70);
        if (issue == "parking") F(rows[6],64,35);
        var fingerprint = issue == "sha" ? new string('0',64) : Read(rows).Snapshot!.Fingerprint;
        var identity = issue switch { "blank" => "TEST-SCENERY||", "relabel" => "OTHER|1.0|10", _ => Pack };
        var current = issue switch { "version" => "TEST-SCENERY|2.0|10", "priority" => "TEST-SCENERY|1.0|11", _ => identity };
        Assert.Equal(expected,client.CompareAirportReference(capture,
            issue == "airport" ? "ZSJN" : "ZBAD",identity,current,fingerprint,issue == "counts" ? "1/2/3/1/0" : Counts));
        Assert.False(client.HasCurrentAirportComparison(capture,"ZBAD",Pack));
        Assert.Equal(FacilityComparison.NotCurrent,client.CompareAirportReference(capture,
            "ZBAD",Pack,Pack,capture.Fingerprint,Counts));
    }

    [Theory]
    [InlineData(0,0,true)]
    [InlineData(299,299,true)]
    [InlineData(-1,20,false)]
    [InlineData(300,299,false)]
    [InlineData(299,300,false)]
    public void OperatorMatchExpiresOnEitherClock(int age, int elapsed, bool expected) =>
        Assert.Equal(expected,SimConnectNativeClient.ComparisonFresh(TimeSpan.FromSeconds(age),TimeSpan.FromSeconds(elapsed)));

    [Theory]
    [InlineData("unlinked-runway")]
    [InlineData("no-hold")]
    [InlineData("disconnected-stand")]
    [InlineData("collapsed-width")]
    [InlineData("unnamed-taxi")]
    public async Task MatchingDigestCannotPromoteIncompleteGroundEvidence(string issue)
    {
        var native = new FakeNative();
        await using var client = new SimConnectNativeClient(native);
        await client.StartAsync();
        var capture = await Acquire(client,native,f =>
        {
            switch (issue)
            {
                case "unlinked-runway": U(f[^1],60,12); break;
                case "no-hold": U(f[3],40,1); break;
                case "disconnected-stand": F(f[5],56,0); break;
                case "collapsed-width": F(f[4],56,0); break;
                case "unnamed-taxi": f[7][40] = 0; break;
            }
        });
        Assert.Equal(FacilityComparison.IncompleteGround,client.CompareAirportReference(capture,
            "ZBAD",Pack,Pack,capture.Fingerprint,capture.GroundReviewCounts));
        Assert.False(client.HasCurrentAirportComparison(capture,"ZBAD",Pack));
        Assert.False(capture.OperationallyVerified);
    }

    [Theory]
    [InlineData("reload")]
    [InlineData("disconnect")]
    [InlineData("invalid-request")]
    public async Task SessionInvalidationRetiresAnyComparison(string issue)
    {
        var native = new FakeNative();
        await using var client = new SimConnectNativeClient(native);
        await client.StartAsync();
        var capture = await Acquire(client,native);
        Assert.Equal(FacilityComparison.MatchesOperatorReference,
            client.CompareAirportReference(capture,"ZBAD",Pack,Pack,capture.Fingerprint,Counts));
        if (issue == "reload")
        {
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            client.SourceChanged += (_,_) => changed.TrySetResult();
            var reload = new byte[24]; U(reload,0,24); U(reload,8,6); U(reload,16,102);
            native.Emit([reload]);
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(6));
        }
        else if (issue == "disconnect") await client.DisposeAsync();
        else Assert.Null((await client.CaptureAirportFacilitiesAsync("?")).Snapshot);
        Assert.False(client.HasCurrentAirportComparison(capture,"ZBAD",Pack));
        Assert.Equal(FacilityComparison.NotCurrent,
            client.CompareAirportReference(capture,"ZBAD",Pack,Pack,capture.Fingerprint,Counts));
    }

    private sealed class FakeNative : ISimConnectNativeApi
    {
        private readonly ConcurrentQueue<byte[]> frames=new();
        private readonly System.Threading.Channels.Channel<uint> ids=System.Threading.Channels.Channel.CreateUnbounded<uint>();
        internal readonly List<string> Fields=[];
        internal async Task<uint> Ticket() => await ids.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(6));
        internal void Emit(byte[][] packets) { foreach(var packet in packets) frames.Enqueue(packet); }
        public int SimConnect_Open(out IntPtr handle,string name,IntPtr window,uint ev,IntPtr handleEvent,uint config)
        { handle=(IntPtr)1; return 0; }
        public int SimConnect_CallDispatch(IntPtr handle,SimConnectDispatchProc callback,IntPtr context)
        {
            while(frames.TryDequeue(out var frame))
            {
                var ptr=Marshal.AllocHGlobal(frame.Length);
                try { Marshal.Copy(frame,0,ptr,frame.Length); callback(ptr,(uint)frame.Length,context); }
                finally { Marshal.FreeHGlobal(ptr); }
            }
            return 0;
        }
        public int SimConnect_AddToDataDefinition(IntPtr h,uint id,string datum,string unit,uint type,float e,uint d)=>0;
        public int SimConnect_RequestDataOnSimObject(IntPtr h,uint r,uint d,uint obj,uint p,uint f,uint o,uint i,uint l)=>0;
        public int SimConnect_RequestDataOnSimObjectType(IntPtr h,uint r,uint d,uint radius,uint obj)=>0;
        public int SimConnect_SubscribeToSystemEvent(IntPtr h,uint id,string name)=>0;
        public int SimConnect_AddToFacilityDefinition(IntPtr h,uint d,string field){Fields.Add(field); return 0;}
        public int SimConnect_RequestFacilityData(IntPtr h,uint d,uint r,string icao,string region)
        { ids.Writer.TryWrite(r); return 0; }
        public int SimConnect_Close(IntPtr h)=>0;
    }
}
