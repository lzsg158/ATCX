using System.Globalization;
using System.Text.RegularExpressions;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Radio;
using ATCX.Speech.Asr;

namespace ATCX.Speech.VoicePro;

/// <summary>Untrusted transcription only. Ancillary intents and flight levels are NOT core clearances.</summary>
public sealed record AviationPhrase(string Callsign, Language Language, string Intent,
    ClearanceInstruction? Instruction = null, string? Runway = null, int? FlightLevel = null,
    string? Station = null, string? Frequency = null, string? Waypoint = null);

/// <summary>
/// Closed simulation grammar. Require one complete, addressed transmission; never use the
/// expected values to "correct" recognition. The host must separately check session,
/// ownership, validity, identity and the exact parameters with ClearanceSession.
/// </summary>
public static class AviationPhraseParser
{
    public const double MinimumConfidence = .90;
    private const string ZhDigits = "零洞一幺二两三四五六七拐八九";
    private const string EnDigits = "ZERO|ONE|WUN|TWO|TOO|THREE|TREE|FOUR|FOWER|FIVE|FIFE|SIX|SEVEN|EIGHT|AIT|NINE|NINER";
    private static readonly string[] Phonetic =
        "ALFA BRAVO CHARLIE DELTA ECHO FOXTROT GOLF HOTEL INDIA JULIETT KILO LIMA MIKE NOVEMBER OSCAR PAPA QUEBEC ROMEO SIERRA TANGO UNIFORM VICTOR WHISKEY X-RAY YANKEE ZULU".Split(' ');

    // Invert the same domestic directory that ClearanceRecovery uses for output.
    private static readonly Dictionary<string, string> Operators = new CallsignEngine().GetDomesticDirectory()
        .SelectMany(x => new[] { (x.ChineseName, x.IcaoOperatorDesignator),
                                (x.EnglishRadiotelephonyDesignator, x.IcaoOperatorDesignator) })
        .GroupBy(x => x.Item1).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Item2);

    private static readonly string Address = @"(?<operator>" +
        string.Join("|", Operators.Keys.OrderByDescending(s => s.Length).Select(Regex.Escape)) +
        @"|[A-Z]{3}) ?(?<number>[0-9]{1,7}|[" + ZhDigits + @"]{1,7}|(?:" + EnDigits + @")(?: (?:" + EnDigits + @")){0,6})";
    private static readonly Regex Prefix = new("^" + Address + @"(?= |[\u4e00-\u9fff])");
    private static readonly Regex Suffix = new(@"(?:^| |(?<=[\u4e00-\u9fff]))" + Address + "$");

    public static AviationPhrase? Parse(SpeechRecognitionResult? result) =>
        result is { IsFinal: true, Confidence: >= MinimumConfidence and <= 1d } ? ParseCore(result.Text) : null;

    // Separate, explicit keyboard entry point. Do not manufacture ASR confidence for typed readbacks.
    public static AviationPhrase? ParseText(string? text, Language language) =>
        ParseCore(text) is { } phrase && phrase.Language == language ? phrase : null;

    private static AviationPhrase? ParseCore(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 256 || text.Any(char.IsControl)) return null;
        var raw = text.Trim().ToUpperInvariant();
        if (raw[^1] is '.' or '。' or '!' or '！') raw = raw[..^1];
        var line = Regex.Replace(raw.Replace('，', ' ').Replace(',', ' '), @" +", " ").Trim();
        line = Regex.Replace(line, @"(?<=[\u4e00-\u9fff]) (?=[\u4e00-\u9fff])", "");
        var prefix = Prefix.Match(line);
        var suffix = Suffix.Match(line);
        if (!prefix.Success && !suffix.Success) return null;
        // A training reference such as APP19 can look like an ICAO flight ID. Never
        // drop it; leave it for the closed grammar and exact comparison below.
        if (prefix.Success && suffix.Success &&
            (Operators.ContainsKey(suffix.Groups["operator"].Value) ||
             Operators.ContainsValue(suffix.Groups["operator"].Value))) return null;
        var addr = prefix.Success ? prefix : suffix;
        string op = addr.Groups["operator"].Value;
        string id = Operators.GetValueOrDefault(op, op) + Digits(addr.Groups["number"].Value);
        var body = (prefix.Success ? line[addr.Length..] : line[..addr.Index]).Trim();
        var zh = body.Any(c => c is >= '\u4e00' and <= '\u9fff');
        var language = zh ? Language.ChineseMandarin : Language.InternationalEnglish;
        if (zh) body = Regex.Replace(body, @"(?<=[\u4e00-\u9fff]) | (?=[\u4e00-\u9fff])", "");

        AviationPhrase Core(ClearanceInstruction x) => new(id, language, x.Kind.ToString(), x, x.Runway);
        if (body is "原地等待" or "HOLD POSITION") return Core(new(ClearanceKind.HoldPosition));
        if (body is "复飞" or "GO AROUND" or "GOING AROUND") return new(id, language, "GoAround");
        // Route values are reviewed references, not free-form text. Preserve separators.
        var route = Regex.Match(body, zh
            ? @"^(?<action>按航路|航路|同意推出|推出|滑行路线|允许进近|进近)(?<ref>[A-Z0-9][A-Z0-9/-]{0,63})$|^(?<action>经)(?<ref>[A-Z0-9][A-Z0-9/-]{0,63})滑行$"
            : @"^(?<action>CLEARED VIA|ROUTE|PUSHBACK APPROVED|PUSHBACK|TAXI VIA|TAXI ROUTE|CLEARED APPROACH|APPROACH) (?<ref>[A-Z0-9][A-Z0-9/-]{0,63})$");
        if (route.Success)
        {
            var reference = route.Groups["ref"].Value;
            if (reference is "APPROVED" or "CLEARED" or "VIA" or "UNABLE" or "NOT" or "CANCEL") return null;
            var kind = route.Groups["action"].Value switch
            {
                "按航路" or "航路" or "CLEARED VIA" or "ROUTE" => ClearanceKind.Route,
                "推出" or "同意推出" or "PUSHBACK APPROVED" or "PUSHBACK" => ClearanceKind.Pushback,
                "经" or "滑行路线" or "TAXI ROUTE" or "TAXI VIA" => ClearanceKind.Taxi,
                _ => ClearanceKind.Approach
            };
            return Core(new(kind, Route: reference));
        }

        var alt = Regex.Match(body, zh
            ? @"^(爬升|上升|下降|保持)(?:到|至)?(?<target>.+)$"
            : @"^(?:(CLIMB|DESCEND)(?: TO| AND MAINTAIN)?|MAINTAIN) (?<target>.+)$");
        if (alt.Success)
        {
            var kind = alt.Groups[1].Value switch
            {
                "CLIMB" or "爬升" or "上升" => ClearanceKind.Climb,
                "DESCEND" or "下降" => ClearanceKind.Descend,
                _ => ClearanceKind.Maintain
            };
            var target = alt.Groups["target"].Value;
            var fl = Regex.Match(target, zh ? @"^(?:飞行高度层|高度层|FL)(.+)$" : @"^(?:FLIGHT LEVEL |FL ?)(.+)$");
            if (fl.Success)
            {
                // A pressure level is not interchangeable with feet on local pressure.
                if (Digits(fl.Groups[1].Value) is not { Length: 3 } digits || Number(digits) is not (>= 1 and <= 600)) return null;
                return new(id, language, kind.ToString(), FlightLevel: Number(digits));
            }
            var feet = Regex.Match(target, zh ? @"^(.+)英尺$" : @"^(.+?)(?: FEET| ?FT)$");
            int amount = feet.Success ? Altitude(feet.Groups[1].Value) : 0;
            if (amount is < 1 or > 60000) return null;
            return Core(new(kind, AltitudeFeet: amount));
        }

        var rwy = Regex.Match(body, zh
            ? @"^(?<action>穿越|跑道外等待)跑道(?<rwy>.+)$|^跑道(?<rwy>.+?)(?<action>可以起飞|起飞|可以着陆|可以落地|着陆|落地|外等待|进入等待)$"
            : @"^(?<action>CROSS|TAKEOFF|CLEARED FOR TAKEOFF|LAND|CLEARED TO LAND|HOLD SHORT OF|LINE UP AND WAIT) RUNWAY (?<rwy>.+)$|^RUNWAY (?<rwy>.+) (?<action>CLEARED FOR TAKEOFF|CLEARED TO LAND|LINE UP AND WAIT)$");
        if (rwy.Success && Runway(rwy.Groups["rwy"].Value) is { } runway)
        {
            return rwy.Groups["action"].Value switch
            {
                "穿越" or "CROSS" => Core(new(ClearanceKind.Cross, Runway: runway)),
                "起飞" or "可以起飞" or "TAKEOFF" or "CLEARED FOR TAKEOFF" => Core(new(ClearanceKind.Takeoff, Runway: runway)),
                "着陆" or "落地" or "可以着陆" or "可以落地" or "LAND" or "CLEARED TO LAND" => Core(new(ClearanceKind.Land, Runway: runway)),
                "外等待" or "跑道外等待" or "HOLD SHORT OF" => new(id, language, "HoldShort", Runway: runway),
                _ => new(id, language, "LineUp", Runway: runway)
            };
        }

        var contact = Regex.Match(body, zh
            ? @"^联系(放行|地面|塔台|离场|区调|区域|进近)(?:频率)?(.+?)(?:点|\.)(.+)$"
            : @"^CONTACT (CLEARANCE|GROUND|TOWER|DEPARTURE|CENTER|CENTRE|ACC|APPROACH) (.+?)(?: DECIMAL | POINT |\.)(.+)$");
        if (contact.Success && Digits(contact.Groups[2].Value) is { Length: 3 } mhz &&
            Number(mhz) is >= 118 and <= 136 && Digits(contact.Groups[3].Value) is { Length: >= 1 and <= 3 } fraction)
        {
            var decimals = fraction.PadRight(3, '0');
            if (Number(decimals) % 5 != 0 || (mhz == "136" && Number(decimals) > 990)) return null;
            var station = contact.Groups[1].Value switch
            {
                "放行" or "CLEARANCE" => "Clearance", "地面" or "GROUND" => "Ground",
                "塔台" or "TOWER" => "Tower", "离场" or "DEPARTURE" => "Departure",
                "区调" or "区域" or "CENTER" or "CENTRE" or "ACC" => "ACC", _ => "Approach"
            };
            return new(id, language, "Contact", Station: station, Frequency: mhz + "." + decimals);
        }
        var direct = Regex.Match(body, zh ? @"^直飞(.+)$" : @"^(?:PROCEED )?DIRECT (.+)$");
        if (direct.Success && Waypoint(direct.Groups[1].Value) is { } fix)
            return new(id, language, "Direct", Waypoint: fix);
        return null;
    }

    private static string? Waypoint(string reference)
    {
        if (Regex.IsMatch(reference, @"^[A-Z][A-Z0-9]{1,4}$")) return reference;
        var tokens = reference.Split(' ');
        if (tokens.Length is < 2 or > 5) return null;
        var fix = "";
        foreach (var token in tokens)
        {
            int index = Array.IndexOf(Phonetic, token switch { "ALPHA" => "ALFA", "JULIET" => "JULIETT", _ => token });
            if (index < 0) return null;
            fix += (char)('A' + index);
        }
        return fix;
    }

    private static string? Runway(string token)
    {
        var m = Regex.Match(token, @"^(.+?)(?: ?(LEFT|RIGHT|CENTER|CENTRE|左|右|中|L|R|C))?$");
        if (!m.Success || Digits(m.Groups[1].Value) is not { Length: 2 } number || Number(number) is < 1 or > 36)
            return null;
        return number + (m.Groups[2].Value switch
        {
            "L" or "LEFT" or "左" => "L", "R" or "RIGHT" or "右" => "R", "" => "", _ => "C"
        });
    }

    private static int Number(string digits) => int.Parse(digits, CultureInfo.InvariantCulture);
    private static string? Digits(string input)
    {
        if (input.Length == 0) return null;
        if (input.All(char.IsAsciiDigit)) return input;
        if (input.All(c => ZhDigits.Contains(c)))
            return string.Concat(input.Select(c => "00112234567789"[ZhDigits.IndexOf(c)]));
        var digits = "";
        foreach (var word in input.Split(' '))
        {
            var digit = word switch
            {
                "ZERO" => '0', "ONE" or "WUN" => '1', "TWO" or "TOO" => '2',
                "THREE" or "TREE" => '3', "FOUR" or "FOWER" => '4', "FIVE" or "FIFE" => '5',
                "SIX" => '6', "SEVEN" => '7', "EIGHT" or "AIT" => '8', "NINE" or "NINER" => '9', _ => '?'
            };
            if (digit == '?') return null;
            digits += digit;
        }
        return digits;
    }

    private static int Altitude(string value)
    {
        if (Digits(value) is { Length: <= 5 } digits && digits[0] != '0') return Number(digits);
        var zh = Regex.Match(value, @"^(?:([" + ZhDigits + @"])万)?(?:([" + ZhDigits + @"])千)?(?:([" + ZhDigits + @"])百)?$");
        if (zh.Success)
        {
            int total = 0;
            for (int i = 1, scale = 10000; i <= 3; i++, scale /= 10)
            {
                if (!zh.Groups[i].Success) continue;
                if (Digits(zh.Groups[i].Value) is not { } d || d == "0") return 0;
                total += Number(d) * scale;
            }
            return total;
        }
        var en = Regex.Match(value, @"^(?:(.+?) THOUSAND(?: (.+) HUNDRED)?|(.+) HUNDRED)$");
        if (!en.Success) return 0;
        int result = 0;
        if (en.Groups[1].Success)
        {
            var thousands = en.Groups[1].Value;
            string[] teens = ["TEN", "ELEVEN", "TWELVE", "THIRTEEN", "FOURTEEN", "FIFTEEN", "SIXTEEN", "SEVENTEEN", "EIGHTEEN", "NINETEEN"];
            int teen = Array.IndexOf(teens, thousands);
            if (teen >= 0) result = (10 + teen) * 1000;
            else if (Digits(thousands) is { Length: <= 2 } n && n[0] != '0') result = Number(n) * 1000;
            else return 0;
        }
        var hundreds = en.Groups[2].Success ? en.Groups[2] : en.Groups[3];
        if (!hundreds.Success) return result;
        return Digits(hundreds.Value) is { Length: 1 } count && count[0] != '0' ? result + Number(count) * 100 : 0;
    }
}
