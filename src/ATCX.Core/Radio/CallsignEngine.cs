using System.Text.RegularExpressions;

namespace ATCX.Core.Radio;

public enum CallsignLanguage { ChineseMandarin, InternationalEnglish }

public sealed record AirlineCallsignEntry(
    string IcaoOperatorDesignator,
    string ChineseName,
    string EnglishRadiotelephonyDesignator);

public sealed record CallsignPronunciation(
    string OriginalCallsign,
    string Chinese,
    string English,
    bool AirlineRecognized,
    string? AirlineDesignator);

/// <summary>
/// Converts flight-plan callsigns into conservative ATC speech strings.
/// Airline names are used only for explicitly registered ICAO operator designators;
/// unknown callsigns are spelled with the ICAO phonetic alphabet, never guessed.
/// </summary>
public sealed class CallsignEngine
{
    private static readonly string[] EnglishDigits =
        ["Zero", "Wun", "Too", "Tree", "Fower", "Fife", "Six", "Seven", "Ait", "Niner"];
    private static readonly string[] ChineseDigits =
        ["洞", "幺", "两", "三", "四", "五", "六", "拐", "八", "九"];

    private static readonly IReadOnlyDictionary<char, string> PhoneticAlphabet =
        new Dictionary<char, string>
        {
            ['A']="Alfa", ['B']="Bravo", ['C']="Charlie", ['D']="Delta", ['E']="Echo",
            ['F']="Foxtrot", ['G']="Golf", ['H']="Hotel", ['I']="India", ['J']="Juliett",
            ['K']="Kilo", ['L']="Lima", ['M']="Mike", ['N']="November", ['O']="Oscar",
            ['P']="Papa", ['Q']="Quebec", ['R']="Romeo", ['S']="Sierra", ['T']="Tango",
            ['U']="Uniform", ['V']="Victor", ['W']="Whiskey", ['X']="X-ray", ['Y']="Yankee", ['Z']="Zulu"
        };

    private static readonly IReadOnlyDictionary<string, AirlineCallsignEntry> DefaultAirlines =
        new Dictionary<string, AirlineCallsignEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["CCA"] = new("CCA", "国航", "AIR CHINA"),
            ["CAO"] = new("CAO", "国货航", "AIRCHINA FREIGHT"),
            ["CES"] = new("CES", "东航", "CHINA EASTERN"),
            ["CSN"] = new("CSN", "南航", "CHINA SOUTHERN"),
            ["CSG"] = new("CSG", "南航货运", "SOUTHERN CARGO"),
            ["CSH"] = new("CSH", "上海航空", "SHANGHAI AIR"),
            ["CSZ"] = new("CSZ", "深圳航空", "SHENZHEN AIR"),
            ["CSC"] = new("CSC", "四川航空", "SI CHUAN"),
            ["CXA"] = new("CXA", "厦航", "XIAMEN AIR"),
            ["CQH"] = new("CQH", "春秋航空", "AIR SPRING"),
            ["CUA"] = new("CUA", "中国联合航空", "CHINA UNITED"),
            ["CQN"] = new("CQN", "重庆航空", "CHONG QING"),
            ["CSS"] = new("CSS", "顺丰航空", "SHUN FENG"),
            ["CAL"] = new("CAL", "中华航空", "DYNASTY"),
            ["CYZ"] = new("CYZ", "中国邮政航空", "CHINA POST")
        };
