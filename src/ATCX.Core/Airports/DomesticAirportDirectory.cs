using ATCX.Core.Radio;

namespace ATCX.Core.Airports;

public sealed record DomesticAirport(
    string IcaoCode,
    string IataCode,
    string NameZh,
    string NameEn,
    string City,
    DomesticRegion Region);

/// <summary>
/// Searchable starter directory for domestic ATCX operations.
/// Identifiers are airport codes, not city codes. Runways, frequencies and procedures
/// are deliberately excluded until verified against current official AIP data.
/// </summary>
public sealed class DomesticAirportDirectory
{
    private static readonly DomesticAirport[] Airports =
    [
        // Mainland China - major hubs
        new("ZBAA", "PEK", "北京首都国际机场", "Beijing Capital International Airport", "北京", DomesticRegion.MainlandChina),
        new("ZBAD", "PKX", "北京大兴国际机场", "Beijing Daxing International Airport", "北京", DomesticRegion.MainlandChina),
        new("ZSPD", "PVG", "上海浦东国际机场", "Shanghai Pudong International Airport", "上海", DomesticRegion.MainlandChina),
        new("ZSSS", "SHA", "上海虹桥国际机场", "Shanghai Hongqiao International Airport", "上海", DomesticRegion.MainlandChina),
        new("ZGGG", "CAN", "广州白云国际机场", "Guangzhou Baiyun International Airport", "广州", DomesticRegion.MainlandChina),
        new("ZGSZ", "SZX", "深圳宝安国际机场", "Shenzhen Bao'an International Airport", "深圳", DomesticRegion.MainlandChina),
        new("ZUUU", "CTU", "成都双流国际机场", "Chengdu Shuangliu International Airport", "成都", DomesticRegion.MainlandChina),
        new("ZUTF", "TFU", "成都天府国际机场", "Chengdu Tianfu International Airport", "成都", DomesticRegion.MainlandChina),
        new("ZUCK", "CKG", "重庆江北国际机场", "Chongqing Jiangbei International Airport", "重庆", DomesticRegion.MainlandChina),
        new("ZPPP", "KMG", "昆明长水国际机场", "Kunming Changshui International Airport", "昆明", DomesticRegion.MainlandChina),
        new("ZLXY", "XIY", "西安咸阳国际机场", "Xi'an Xianyang International Airport", "西安", DomesticRegion.MainlandChina),
        new("ZSHC", "HGH", "杭州萧山国际机场", "Hangzhou Xiaoshan International Airport", "杭州", DomesticRegion.MainlandChina),
        new("ZSNJ", "NKG", "南京禄口国际机场", "Nanjing Lukou International Airport", "南京", DomesticRegion.MainlandChina),
        new("ZHHH", "WUH", "武汉天河国际机场", "Wuhan Tianhe International Airport", "武汉", DomesticRegion.MainlandChina),
        new("ZGHA", "CSX", "长沙黄花国际机场", "Changsha Huanghua International Airport", "长沙", DomesticRegion.MainlandChina),
        new("ZSAM", "XMN", "厦门高崎国际机场", "Xiamen Gaoqi International Airport", "厦门", DomesticRegion.MainlandChina),
        new("ZHCC", "CGO", "郑州新郑国际机场", "Zhengzhou Xinzheng International Airport", "郑州", DomesticRegion.MainlandChina),
        new("ZWWW", "URC", "乌鲁木齐天山国际机场", "Urumqi Tianshan International Airport", "乌鲁木齐", DomesticRegion.MainlandChina),
        new("ZSQD", "TAO", "青岛胶东国际机场", "Qingdao Jiaodong International Airport", "青岛", DomesticRegion.MainlandChina),
        new("ZJHK", "HAK", "海口美兰国际机场", "Haikou Meilan International Airport", "海口", DomesticRegion.MainlandChina),
        new("ZJSY", "SYX", "三亚凤凰国际机场", "Sanya Phoenix International Airport", "三亚", DomesticRegion.MainlandChina),
        new("ZSHC", "HGH", "杭州萧山国际机场", "Hangzhou Xiaoshan International Airport", "杭州", DomesticRegion.MainlandChina),
        new("ZSFZ", "FOC", "福州长乐国际机场", "Fuzhou Changle International Airport", "福州", DomesticRegion.MainlandChina),
        new("ZSNB", "NGB", "宁波栎社国际机场", "Ningbo Lishe International Airport", "宁波", DomesticRegion.MainlandChina),
        new("ZSWX", "WUX", "无锡硕放机场", "Wuxi Shuofang Airport", "无锡", DomesticRegion.MainlandChina),
        new("ZBSJ", "SJW", "石家庄正定国际机场", "Shijiazhuang Zhengding International Airport", "石家庄", DomesticRegion.MainlandChina),
        new("ZBTJ", "TSN", "天津滨海国际机场", "Tianjin Binhai International Airport", "天津", DomesticRegion.MainlandChina),
        new("ZBYN", "TYN", "太原武宿国际机场", "Taiyuan Wusu International Airport", "太原", DomesticRegion.MainlandChina),
        new("ZUCK", "CKG", "重庆江北国际机场", "Chongqing Jiangbei International Airport", "重庆", DomesticRegion.MainlandChina),

        // Hong Kong
        new("VHHH", "HKG", "香港国际机场", "Hong Kong International Airport", "香港", DomesticRegion.HongKong),

        // Macau
        new("VMMC", "MFM", "澳门国际机场", "Macau International Airport", "澳门", DomesticRegion.Macau),

        // Taiwan
        new("RCTP", "TPE", "台湾桃园国际机场", "Taiwan Taoyuan International Airport", "桃园", DomesticRegion.Taiwan),
        new("RCSS", "TSA", "台北松山机场", "Taipei Songshan Airport", "台北", DomesticRegion.Taiwan),
        new("RCKH", "KHH", "高雄国际机场", "Kaohsiung International Airport", "高雄", DomesticRegion.Taiwan),
        new("RCMQ", "RMQ", "台中国际机场", "Taichung International Airport", "台中", DomesticRegion.Taiwan)
    ];

    private readonly IReadOnlyDictionary<string, DomesticAirport> byIcao;
    private readonly IReadOnlyDictionary<string, DomesticAirport> byIata;

    public DomesticAirportDirectory()
    {
        byIcao = Airports.ToDictionary(x => x.IcaoCode, StringComparer.OrdinalIgnoreCase);
        byIata = Airports.ToDictionary(x => x.IataCode, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<DomesticAirport> GetAll(DomesticRegion? region = null) =>
        Airports.Where(x => region is null || x.Region == region).ToArray();

    public DomesticAirport? Find(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var normalized = code.Trim().ToUpperInvariant();
        return byIcao.GetValueOrDefault(normalized) ?? byIata.GetValueOrDefault(normalized);
    }

    public IReadOnlyList<DomesticAirport> Search(string? query, DomesticRegion? region = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return GetAll(region);
        var term = query.Trim();
        return Airports.Where(x =>
            (region is null || x.Region == region) &&
            (x.IcaoCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             x.IataCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             x.NameZh.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             x.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             x.City.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
    }
}
