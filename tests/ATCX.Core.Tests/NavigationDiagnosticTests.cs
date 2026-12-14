using System.Text.Json;
using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public class NavigationDiagnosticTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(6, false)]
    public void ExportUsesFreshMeasurementsAndExcludesFreeText(int delay, bool fresh)
    {
        var now = DateTimeOffset.UnixEpoch;
        var flight = new FlightIdentity("ZBAD","ZSJN","PRIVATE","A320");
        var inputs = new FlightInputs();
        inputs.Publish(FlightSource.Simulator, new(now,false,4000,800,200), now);
        var gps = SimulatorNavigation.Decode(now,1,2,1,2,"PRIVATE");
        now = now.AddSeconds(delay);
        var observation = inputs.Observe(now);
        var decision = NavigationCompatibility.Assess(flight,null,null,"PRIVATE",false,now,observation.Mode);
        var text = NavigationDiagnostic.Export(now, FlightPhase.Climb, observation, decision,
            FlightPlanFormat.Unknown, false, gps, true, true);
        Assert.DoesNotContain("PRIVATE", text);
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        Assert.Equal(fresh, root.GetProperty("FamilySelected").GetBoolean());
        Assert.Equal(fresh, root.GetProperty("GpsPointCount").ValueKind == JsonValueKind.Number);
        Assert.Equal(fresh, root.GetProperty("AltitudeFeet").ValueKind == JsonValueKind.Number);
        Assert.Equal("PilotReport", root.GetProperty("AircraftCycleSource").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("AircraftCycle").ValueKind);
    }
}
