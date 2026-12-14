using ATCX.Core.Domain;
using ATCX.Core.Radio;

namespace ATCX.Core.Continuity;

/// <summary>Closed training vocabulary shared by the desktop recognizer and typed dialogue.</summary>
public static class PilotSpeech
{
    private static readonly CallsignEngine Callsigns = new();
    private static readonly Dictionary<string, string> Mandarin = Build(Language.ChineseMandarin,
    [
        ("申请推出", "请求推出"), ("正在推离", "正在推出"), ("推出完毕", "推出完成"),
        ("申请滑行", "请求滑行"), ("已到等待点", "到达等待点"), ("申请起飞", "请求起飞"),
        ("已经离地", "已离地"), ("申请爬升", "请求爬升"), ("已进入巡航", "进入巡航"),
        ("申请下降", "请求下降"), ("正在下降", "开始下降"), ("申请进近", "请求进近"),
        ("已建立最后进近", "最后进近"), ("申请着陆", "请求着陆"), ("申请落地", "请求着陆"),
        ("正在复飞", "复飞"), ("已经接地", "已接地"), ("跑道已脱离", "已脱离跑道"),
        ("已到位停稳", "已停稳到位"), ("请重复", "重复"), ("再说一遍", "重复")
    ]);
    private static readonly Dictionary<string, string> English = Build(Language.InternationalEnglish,
    [
        ("request push back", "request pushback"), ("push back complete", "pushback complete"),
        ("request taxi clearance", "request taxi"), ("at the holding point", "at holding point"),
        ("request take off", "request takeoff"), ("rejecting take off", "rejecting takeoff"),
        ("air borne", "airborne"), ("request lower altitude", "request descent"),
        ("established on final", "on final"), ("request to land", "request landing"),
        ("touch down", "touchdown"), ("vacated runway", "runway vacated"),
        ("say again please", "say again"), ("please repeat", "say again")
    ]);

    private static Dictionary<string, string> Build(Language language, (string Alias, string Canonical)[] aliases)
    {
        var words = FlightDialogue.Vocabulary(language).ToDictionary(x => x, StringComparer.OrdinalIgnoreCase);
        foreach (var (alias, canonical) in aliases)
            if (words.ContainsKey(canonical)) words.TryAdd(alias, canonical);
        return words;
    }

    public static string[] Vocabulary(Language language, string callsign)
    {
        if (!Enum.IsDefined(language)) return [];
        var words = language == Language.ChineseMandarin ? Mandarin : English;
        var prefixes = Prefixes(language, callsign);
        if (prefixes.Length == 0) return [];
        return words.Keys.Concat(prefixes.SelectMany(prefix => words.Keys.Select(word => $"{prefix} {word}"))).ToArray();
    }

    // Never infer a report from a substring, a partial callsign or a negated transmission.
    public static string? Recognize(string? text, float confidence, Language language, string callsign)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 256 || !Enum.IsDefined(language) ||
            confidence is not (>= 0.75f and <= 1f)) return null;
        var prefixes = Prefixes(language, callsign);
        if (prefixes.Length == 0) return null;
        bool cn = language == Language.ChineseMandarin;
        var words = cn ? Mandarin : English;
        var raw = text.Trim().TrimEnd('.', '。', '!', '！').Replace(',', ' ').Replace('，', ' ');
        var phrase = string.Join(cn ? "" : " ", raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (words.TryGetValue(phrase, out var word)) return word;
        foreach (var prefix in prefixes)
        {
            var start = cn ? prefix.Replace(" ", "") : prefix + " ";
            if (phrase.StartsWith(start, StringComparison.OrdinalIgnoreCase) &&
                words.TryGetValue(phrase[start.Length..], out word)) return word;
        }
        return null;
    }

    private static string[] Prefixes(Language language, string callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign) || callsign.Length > 24) return [];
        CallsignPronunciation sound;
        try { sound = Callsigns.Pronounce(callsign); }
        catch (ArgumentException) { return []; }
        var id = new string(callsign.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        var spoken = language == Language.ChineseMandarin ? sound.Chinese : sound.English;
        var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id, spoken };
        if (sound.AirlineRecognized)
        {
            var digits = id[3..];
            if (language == Language.ChineseMandarin)
            {
                var name = spoken[..^digits.Length];
                prefixes.Add(name + digits);
                prefixes.Add(name + string.Concat(digits.Select(x => "零一二三四五六七八九"[x - '0'])));
            }
            else
            {
                string[] names = ["zero","one","two","three","four","five","six","seven","eight","nine"];
                var parts = spoken.Split(' ');
                var name = string.Join(" ", parts.Take(parts.Length - digits.Length));
                prefixes.Add(name + " " + digits);
                prefixes.Add(name + " " + string.Join(" ", digits.Select(x => names[x - '0'])));
            }
        }
        return prefixes.ToArray();
    }
}
