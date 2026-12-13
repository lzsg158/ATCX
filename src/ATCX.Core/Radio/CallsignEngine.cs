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
            ["CCA"] = new("CCA", "国航", "Air China"),
            ["CES"] = new("CES", "东航", "China Eastern"),
            ["CSN"] = new("CSN", "南航", "China Southern"),
            ["CXA"] = new("CXA", "厦航", "XIAMEN AIR"),
            ["CHH"] = new("CHH", "海南航空", "HAINAN"),
            ["CSC"] = new("CSC", "四川航空", "SICHUAN"),
            ["CDG"] = new("CDG", "首都航空", "CAPITAL JET"),
            ["CQH"] = new("CQH", "春秋航空", "AIR SPRING"),
            ["GCR"] = new("GCR", "天津航空", "CHINA DRAGON"),
            ["CUA"] = new("CUA", "顺丰航空", "SF AIR")
        };

    private readonly IReadOnlyDictionary<string, AirlineCallsignEntry> airlines;

    public CallsignEngine(IEnumerable<AirlineCallsignEntry>? airlines = null)
    {
        this.airlines = (airlines ?? DefaultAirlines.Values)
            .Where(x => Regex.IsMatch(x.IcaoOperatorDesignator, "^[A-Z]{3}$"))
            .ToDictionary(x => x.IcaoOperatorDesignator.ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);
    }

    public CallsignPronunciation Pronounce(string callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign))
            throw new ArgumentException("呼号不能为空。", nameof(callsign));

        var normalized = Regex.Replace(callsign.Trim().ToUpperInvariant(), @"[\\s-]", "");
        if (!Regex.IsMatch(normalized, "^[A-Z0-9]{2,10}$"))
            throw new ArgumentException("呼号只允许 2–10 位英文字母或数字。", nameof(callsign));

        if (normalized.Length > 3 &&
            airlines.TryGetValue(normalized[..3], out var airline) &&
            normalized[3..].All(char.IsDigit))
        {
            var suffix = normalized[3..];
            return new CallsignPronunciation(
                callsign, airline.ChineseName + SpeakChineseDigits(suffix),
                airline.EnglishRadiotelephonyDesignator + " " + SpeakEnglishDigits(suffix),
                true, airline.IcaoOperatorDesignator);
        }

        var english = string.Join(" ", normalized.Select(SpeakEnglishCharacter));
        var chinese = "呼号 " + string.Join(" ", normalized.Select(SpeakChineseCharacter));
        return new CallsignPronunciation(callsign, chinese, english, false, null);
    }

    public string GetSpeechText(string callsign, CallsignLanguage language)
    {
        var pronunciation = Pronounce(callsign);
        return language == CallsignLanguage.ChineseMandarin
            ? pronunciation.Chinese
            : pronunciation.English;
    }

    private static string SpeakEnglishDigits(string digits) =>
        string.Join(" ", digits.Select(c => EnglishDigits[c - '0']));

    private static string SpeakChineseDigits(string digits) =>
        string.Join("", digits.Select(c => ChineseDigits[c - '0']));

    private static string SpeakEnglishCharacter(char value) =>
        char.IsDigit(value) ? EnglishDigits[value - '0'] : PhoneticAlphabet[value];

    private static string SpeakChineseCharacter(char value) =>
        char.IsDigit(value) ? ChineseDigits[value - '0'] : PhoneticAlphabet[value];
}
