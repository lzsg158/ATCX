using ATCX.Core.Airports;
using ATCX.SimConnect.Windows;
using Xunit;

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
}
