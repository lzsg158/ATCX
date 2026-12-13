using System.Text.RegularExpressions;

namespace ATCX.Core.Radio;

public enum CallsignLanguage { ChineseMandarin, InternationalEnglish }

public enum DomesticRegion { MainlandChina, HongKong, Macau, Taiwan }

public sealed record AirlineCallsignEntry(
    string IcaoOperatorDesignator,
    string ChineseName,
    string EnglishRadiotelephonyDesignator,
    DomesticRegion Region = DomesticRegion.MainlandChina);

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

    // China-only starter directory. Operator designators and telephony names are
    // curated from the FAA ICAO 3LD/telephony table; no non-domestic operators are loaded.
    private static readonly AirlineCallsignEntry[] DefaultAirlines =
    [
        // Mainland China
        new("CCA", "国航", "AIR CHINA"),
        new("CAO", "国货航", "AIRCHINA FREIGHT"),
        new("CNM", "内蒙古航空", "MENGYUAN"),
        new("CES", "东航", "CHINA EASTERN"),
        new("CSN", "南航", "CHINA SOUTHERN"),
        new("CSG", "南航货运", "SOUTHERN CARGO"),
        new("SAG", "南航通用航空", "AERO EAGLE"),
        new("CYH", "南航河南航空", "YUHAO"),
        new("CXN", "南航雄安航空", "STRONG AIR"),
        new("CUA", "中国联合航空", "CHINA UNITED"),
        new("CQN", "重庆航空", "CHONG QING"),
        new("CYZ", "中国邮政航空", "CHINA POST"),
        new("CXA", "厦航", "XIAMEN AIR"),
        new("CQH", "春秋航空", "AIR SPRING"),
        new("CHH", "海南航空", "HAINAN"),
        new("HXA", "华夏航空", "CHINA EXPRESS"),
        new("CHB", "西部航空", "WEST CHINA"),
        new("LHA", "中国龙浩航空", "AIR CANTON"),
        new("HZY", "海南航空旗下大新华航空", "AIR LILY"),
        new("HLF", "中州航空", "HOMELAND"),
        new("DKH", "吉祥航空", "AIR JUNEYAO"),
        new("CCD", "大连航空", "XIANGJIAN"),
        new("CJX", "江西航空", "AIR CRANE"),
        new("JSU", "江苏航空", "SU JET"),
        new("JDL", "京东航空", "JINGDONG"),
        new("RLH", "瑞丽航空", "SENDI"),
        new("BGC", "桂林航空", "YANDU"),
        new("CFZ", "中国飞行总队", "ZHONGFEI"),
        new("CFA", "中国飞龙通用航空", "FEILONG"),
        new("CHC", "中国海洋直升机", "CHINA HELICOPTER"),
        new("CCO", "中国航空货运", "AVIC CARGO"),
        new("CWR", "北京城市国际公务机", "CITY WORLD"),
        new("CYE", "鄂尔多斯通用航空", "SAKIRA"),
        new("CYN", "七彩云南通用航空", "COLOR JET"),
        new("CSS", "顺丰航空", "SHUN FENG"),

        // Hong Kong
        new("CPA", "国泰航空", "CATHAY", DomesticRegion.HongKong),
        new("AHK", "国泰航空货运", "AIR HONG KONG", DomesticRegion.HongKong),
        new("CRK", "香港航空", "BAUHINIA", DomesticRegion.HongKong),
        new("HKE", "香港快运航空", "HONGKONG SHUTTLE", DomesticRegion.HongKong),
        new("HKC", "香港货运航空", "MASCOT", DomesticRegion.HongKong),
        new("HKG", "香港政府飞行服务队", "HONGKONG GOVERNMENT", DomesticRegion.HongKong),

        // Macau
        new("AMU", "澳门航空", "AIR MACAU", DomesticRegion.Macau),

        // Taiwan
        new("CAL", "中华航空", "DYNASTY", DomesticRegion.Taiwan),
        new("MDA", "华信航空", "MANDARIN", DomesticRegion.Taiwan),
        new("MJC", "台湾地区航空公司", "AIR MANDA", DomesticRegion.Taiwan),
        new("TTW", "台湾虎航", "SMART CAT", DomesticRegion.Taiwan),
        new("SJX", "星宇航空", "STARWALKER", DomesticRegion.Taiwan)
    ];

    private readonly IReadOnlyDictionary<string, AirlineCallsignEntry> airlines;

    public CallsignEngine(IEnumerable<AirlineCallsignEntry>? airlines = null)
    {
        this.airlines = (airlines ?? DefaultAirlines)
            .Where(x => Regex.IsMatch(x.IcaoOperatorDesignator, "^[A-Z]{3}$"))
            .ToDictionary(x => x.IcaoOperatorDesignator.ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<AirlineCallsignEntry> GetDomesticDirectory(DomesticRegion? region = null) =>
        DefaultAirlines.Where(x => region is null || x.Region == region).ToArray();

    public CallsignPronunciation Pronounce(string callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign))
            throw new ArgumentException("呼号不能为空。", nameof(callsign));

        var normalized = Regex.Replace(callsign.Trim().ToUpperInvariant(), @"[\s-]", "");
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
