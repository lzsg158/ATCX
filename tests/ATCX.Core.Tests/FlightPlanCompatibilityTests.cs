using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public class FlightPlanCompatibilityTests
{
    private static readonly FlightIdentity Case = new("ZBAD", "ZSJN", "CCA1234", "A320");

    [Fact]
    public void ParsesSimBriefJsonV2WithParamsAiracAndArrayNavlog()
    {
        var result = FlightPlanCompatibility.Parse("""
            {
              "params": { "airac": "2610" },
              "origin": { "icao_code": "ZBAD" },
              "destination": { "icao_code": "ZSJN" },
              "atc": { "callsign": "CCA1234" },
              "aircraft": { "icao_code": "A320" },
              "navlog": [
                { "ident": "FIXA", "type": "wpt" },
                { "ident": "FIXB", "type": "vor" }
              ]
            }
            """);

        Assert.True(result.IsValid);
        Assert.Equal(FlightPlanFormat.JsonV2, result.Format);
        Assert.Equal(NavigationMode.MatchingLabels,
            (result.Navigation with { AircraftCycle = "2610" }).Compare(Case));
        Assert.Equal("CCA1234", result.Callsign);
        Assert.Equal("A320", result.Aircraft);
        Assert.True(result.HasNavlog);
        Assert.Equal(new[] { "FIXA", "FIXB" }, result.FixIdents);
    }

    [Fact]
    public void ParsesLegacyJsonWithDifferentPropertyNamesAndFixWrapper()
    {
        var result = FlightPlanCompatibility.Parse("""
            {
              "OFP": {
                "General": { "AIRAC": 2001 },
                "Origin": { "ICAO": "ZBAD" },
                "Destination": { "ICAO": "ZSJN" },
                "ATC": { "Callsign": "CCA1234" },
                "Aircraft": { "Type": "A320" },
                "Navlog": { "Fix": [{ "Ident": "FIX1" }] }
              }
            }
            """);

        Assert.True(result.IsValid);
        Assert.Equal(FlightPlanFormat.JsonLegacy, result.Format);
        Assert.Equal("2001", result.Navigation.PlanCycle);
        Assert.Equal(NavigationMode.MatchingLabels,
            (result.Navigation with { AircraftCycle = "2001" }).Compare(Case));
        Assert.Equal(new[] { "FIX1" }, result.FixIdents);
    }

    [Fact]
    public void ParsesLegacyJsonWithoutCycleAndWithoutNavlogAsPartialEvidence()
    {
        var result = FlightPlanCompatibility.Parse("""
            {
              "origin": { "icao": "ZBAD" },
              "destination": { "icao": "ZSJN" },
              "general": { "route": "DCT" }
            }
            """);

        Assert.True(result.IsValid);
        Assert.Equal(FlightPlanFormat.JsonLegacy, result.Format);
        Assert.Null(result.Navigation.PlanCycle);
        Assert.False(result.HasNavlog);
        Assert.Empty(result.FixIdents);
        Assert.Equal(NavigationMode.Unavailable, result.Navigation.Compare(Case));
    }

    [Fact]
    public void ParsesSimBriefXmlAndNavlogFixElements()
    {
        var result = FlightPlanCompatibility.Parse("""
            <?xml version="1.0"?>
            <OFP>
              <params><airac>2610</airac></params>
              <origin><icao_code>ZBAD</icao_code></origin>
              <destination><icao_code>ZSJN</icao_code></destination>
              <atc><callsign>CCA1234</callsign></atc>
              <aircraft><icao_code>A320</icao_code></aircraft>
              <navlog>
                <fix><ident>FIXA</ident></fix>
                <fix><ident>FIXB</ident></fix>
              </navlog>
            </OFP>
            """);

        Assert.True(result.IsValid);
        Assert.Equal(FlightPlanFormat.Xml, result.Format);
        Assert.Equal("ZBAD", result.Navigation.Origin);
        Assert.Equal("ZSJN", result.Navigation.Destination);
        Assert.Equal("2610", result.Navigation.PlanCycle);
        Assert.Equal(new[] { "FIXA", "FIXB" }, result.FixIdents);
    }

    [Fact]
    public void MalformedAndUnsafeDocumentsFailClosedWithoutThrowing()
    {
        foreach (var content in new[] { "{", "[]", "<OFP>", "<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///etc/passwd'>]><OFP>&e;</OFP>" })
        {
            var result = FlightPlanCompatibility.Parse(content);
            Assert.False(result.IsValid);
            Assert.Null(result.Navigation.Origin);
            Assert.Null(result.Navigation.Destination);
        }
    }

    [Fact]
    public void OldCycleXmlPlanDoesNotStopFullPilotReportedFlight()
    {
        const string xml = """
            <OFP>
              <params><airac>2001</airac></params>
              <origin><icao>ZBAD</icao></origin>
              <destination><icao>ZSJN</icao></destination>
              <navlog />
            </OFP>
            """;
        var imported = FlightPlanCompatibility.Parse(xml);
        Assert.True(imported.IsValid);
        var engine = new FlightContinuityEngine(Case)
        {
            Navigation = imported.Navigation with { AircraftCycle = "2610" }
        };
        var dialogue = new FlightDialogue(engine);
        var reports = new[]
        {
            ("pushing back", FlightPhase.Pushback),
            ("taxiing out", FlightPhase.TaxiOut),
            ("rolling", FlightPhase.Takeoff),
            ("airborne", FlightPhase.Climb),
            ("established in cruise", FlightPhase.Cruise),
            ("descending", FlightPhase.Descent),
            ("on approach", FlightPhase.Approach),
            ("on final", FlightPhase.Final),
            ("touchdown", FlightPhase.Landing),
            ("runway vacated", FlightPhase.TaxiIn),
            ("parked", FlightPhase.Parked)
        };

        var at = DateTimeOffset.UnixEpoch;
        foreach (var (report, expected) in reports)
        {
            at = at.AddMinutes(1);
            var contact = dialogue.Receive(report, Language.InternationalEnglish, at);
            Assert.Equal(expected, contact.Phase);
            Assert.Equal(NavigationMode.Mismatch, contact.Navigation);
            Assert.False(contact.IsOperationalClearance);
        }
        Assert.Equal(FlightPhase.Parked, engine.Phase);
    }

    [Fact]
    public void RejectsOversizedPlanBeforeParsing()
    {
        var result = FlightPlanCompatibility.Parse(new string(' ', 8 * 1024 * 1024 + 1));
        Assert.False(result.IsValid);
        Assert.Equal(FlightPlanFormat.Unknown, result.Format);
        Assert.Contains("8 MB", result.Error);
    }

    [Fact]
    public void EmptyAndMalformedNavlogNeverInventFixesOrBlockPlanIdentity()
    {
        var result = FlightPlanCompatibility.Parse("""
            {
              "params": { "airac": "2610" },
              "origin": { "icao_code": "ZBAD" },
              "destination": { "icao_code": "ZSJN" },
              "navlog": []
            }
            """);

        Assert.True(result.IsValid);
        Assert.True(result.HasNavlog);
        Assert.Empty(result.FixIdents);
        Assert.Equal(NavigationMode.MatchingLabels,
            (result.Navigation with { AircraftCycle = "2610" }).Compare(Case));
    }
}
