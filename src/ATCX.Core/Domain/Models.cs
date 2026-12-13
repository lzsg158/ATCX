namespace ATCX.Core.Domain;

public enum Language { ChineseMandarin, InternationalEnglish }
public enum ControllerPosition { Clearance, Ground, Tower, Approach, Departure, Center }
public enum PilotIntent { Unknown, RequestInformation, RequestPushback, RequestTaxi, RequestTakeoff, RequestLanding, RequestApproach, RequestDescent, Readback }
public enum AuthorityMode { SimulationOnly, OnlineReadOnly, AuthorizedSimulation }
public enum DecisionStatus { InformationOnly, NeedsData, Blocked, TrainingAdvisory }

public sealed record PilotRequest(string Callsign, string Text, Language Language, ControllerPosition Position);
public sealed record AircraftState(bool Connected, bool? OnGround = null, double? Latitude = null,
    double? Longitude = null, double? AltitudeFeet = null, double? IndicatedAirspeedKnots = null,
    double? HeadingDegrees = null, double? VerticalSpeedFpm = null);
public sealed record OperationalContext(string? AirportIcao, string? ActiveRunway,
    bool RunwayStatusVerified, bool? RunwayOccupied, bool TaxiRouteVerified,
    bool TrafficPictureFresh, bool WeatherCurrent, AuthorityMode Authority);
public sealed record AtcResponse(string Callsign, ControllerPosition Position, Language Language,
    PilotIntent Intent, DecisionStatus Status, string Message, string Reason,
    bool IsOperationalClearance = false);
