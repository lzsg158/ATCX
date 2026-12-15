using ATCX.Core.Acc;

namespace ATCX.Core.Airports;

/// <summary>Pure simulation labels. Not radio frequencies, airspace assignments or COM inputs.</summary>
public sealed record SimulatedAirportChannels(
    int Slot, string AirportId, string Delivery, string Ground, string Tower, string Departure, string Approach)
{
    public string NameZh { get; init; } = string.Empty;
}

/// <summary>Stable five-seat reservations. No ACC assignments; no operating status implied.</summary>
public sealed class SimulatedAirportChannelDirectory
{
    private readonly IReadOnlyList<SimulatedAirportChannels> rows;
    private readonly Dictionary<string, SimulatedAirportChannels> byId = new(StringComparer.Ordinal);

    public SimulatedAirportChannelDirectory() : this(Ledger.Select(row => row.Id)) { }

    /// <summary>Restore an ordered slot ledger. Include reserved / retired IDs; never re-sort.</summary>
    public SimulatedAirportChannelDirectory(IEnumerable<string> airportIds)
    {
        ArgumentNullException.ThrowIfNull(airportIds);
        var entries = new List<SimulatedAirportChannels>();
        foreach (var raw in airportIds)
        {
            var id = Normalize(raw) ?? throw new ArgumentException("Invalid airport ID.", nameof(airportIds));
            var codes = SimulatedChannelAllocator.Airport(entries.Count);
            var entry = new SimulatedAirportChannels(entries.Count, id,
                codes[0], codes[1], codes[2], codes[3], codes[4])
            {
                NameZh = BuiltIn.GetValueOrDefault(id, id)
            };
            if (!byId.TryAdd(id, entry))
                throw new ArgumentException($"Duplicate airport ID: {id}", nameof(airportIds));
            entries.Add(entry);
        }
        rows = entries.AsReadOnly();
    }

    public IReadOnlyList<SimulatedAirportChannels> GetAll() => rows;

    public SimulatedAirportChannels? Find(string? airportId) =>
        Normalize(airportId) is { } id ? byId.GetValueOrDefault(id) : null;

    /// <summary>
    /// Extend a simulation ledger with explicitly imported airport identifiers.
    /// Only the airport identity, country and type/status are read. Persist the returned
    /// list of IDs in slot order before the next refresh; absent IDs stay reserved.
    /// </summary>
    public SimulatedAirportChannelDirectory WithDataset(NationalAirportDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var additions = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var airport in dataset.Airports)
        {
            if (airport.Closed || airport.CountryCode?.Trim().ToUpperInvariant() is not ("CN" or "HK" or "MO" or "TW") ||
                airport.Type?.Trim().ToLowerInvariant() is not ("small_airport" or "medium_airport" or "large_airport"))
                continue;

            var key = string.IsNullOrWhiteSpace(airport.IcaoCode) ? airport.Ident : airport.IcaoCode;
            var id = Normalize(key) ?? throw new ArgumentException("Invalid imported airport ID.", nameof(dataset));
            if (!byId.ContainsKey(id)) additions.Add(id);
        }
        return new SimulatedAirportChannelDirectory(rows.Select(r => r.AirportId).Concat(additions));
    }

    private static string? Normalize(string? value)
    {
        var id = value?.Trim();
        if (id is not { Length: >= 4 and <= 16 } || id[0] == '-' || id[^1] == '-' ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) return null;
        return id.ToUpperInvariant();
    }

    // APPEND ONLY. Index = immutable slot. Never derive slot order from a dictionary.
    // Sources and caveats: docs/reports/SIMULATED-AIRPORT-CHANNELS.md
    private static readonly (string Id, string Name)[] Ledger =
    [
        ("ZBAD", "北京大兴"),
        ("ZSJN", "济南遥墙"),
        ("RCBS", "金门"),
        ("RCCM", "七美"),
        ("RCFG", "马祖南竿"),
        ("RCFN", "台东"),
        ("RCGI", "绿岛"),
        ("RCKH", "高雄国际"),
        ("RCKU", "嘉义"),
        ("RCKW", "恒春"),
        ("RCLY", "兰屿"),
        ("RCMQ", "台中"),
        ("RCMT", "马祖北竿"),
        ("RCNN", "台南"),
        ("RCQC", "澎湖"),
        ("RCSS", "台北松山"),
        ("RCTP", "桃园国际"),
        ("RCWA", "望安"),
        ("RCYU", "花莲"),
        ("SIM-CN-YX", "三沙永兴"),
        ("VHHH", "香港国际"),
        ("VMMC", "澳门国际"),
        ("ZBAA", "北京首都"),
        ("ZBAL", "阿拉善左旗巴彦浩特"),
        ("ZBAR", "阿拉善右旗巴丹吉林"),
        ("ZBCD", "承德普宁"),
        ("ZBCF", "赤峰玉龙"),
        ("ZBCZ", "长治王村"),
        ("ZBDH", "秦皇岛北戴河"),
        ("ZBDS", "鄂尔多斯伊金霍洛"),
        ("ZBDT", "大同云冈"),
        ("ZBEN", "额济纳旗桃来"),
        ("ZBER", "二连浩特赛乌素"),
        ("ZBES", "阿尔山伊尔施"),
        ("ZBHD", "邯郸"),
        ("ZBHH", "呼和浩特白塔"),
        ("ZBHZ", "霍林郭勒霍林河"),
        ("ZBLA", "呼伦贝尔海拉尔"),
        ("ZBLF", "临汾尧都"),
        ("ZBLL", "吕梁大武"),
        ("ZBMZ", "满洲里西郊"),
        ("ZBOW", "包头东河"),
        ("ZBSG", "朔州滋润"),
        ("ZBSJ", "石家庄正定"),
        ("ZBSN", "唐山三女河"),
        ("ZBTJ", "天津滨海"),
        ("ZBTL", "通辽"),
        ("ZBUC", "乌兰察布集宁"),
        ("ZBUH", "乌海"),
        ("ZBUL", "乌兰浩特义勒力特"),
        ("ZBXH", "锡林浩特"),
        ("ZBXT", "邢台褡裢"),
        ("ZBXZ", "忻州五台山"),
        ("ZBYC", "运城盐湖"),
        ("ZBYN", "太原武宿"),
        ("ZBYZ", "巴彦淖尔天吉泰"),
        ("ZBZJ", "张家口宁远"),
        ("ZBZL", "扎兰屯成吉思汗"),
        ("ZGBH", "北海福成"),
        ("ZGBS", "百色巴马"),
        ("ZGCD", "常德桃花源"),
        ("ZGCJ", "怀化芷江"),
        ("ZGCZ", "郴州北湖"),
        ("ZGDY", "张家界荷花"),
        ("ZGFS", "佛山沙堤"),
        ("ZGGG", "广州白云"),
        ("ZGHA", "长沙黄花"),
        ("ZGHC", "河池金城江"),
        ("ZGHY", "衡阳南岳"),
        ("ZGHZ", "惠州平潭"),
        ("ZGKL", "桂林两江"),
        ("ZGLG", "永州零陵"),
        ("ZGMX", "梅州梅县"),
        ("ZGNN", "南宁吴圩"),
        ("ZGOW", "揭阳潮汕"),
        ("ZGSD", "珠海金湾"),
        ("ZGSG", "韶关丹霞"),
        ("ZGSY", "邵阳武冈"),
        ("ZGSZ", "深圳宝安"),
        ("ZGWZ", "梧州西江"),
        ("ZGXX", "湘西边城"),
        ("ZGYL", "玉林福绵"),
        ("ZGYY", "岳阳三荷"),
        ("ZGZH", "柳州白莲"),
        ("ZGZJ", "湛江吴川"),
        ("ZHCC", "郑州新郑"),
        ("ZHEC", "鄂州花湖"),
        ("ZHES", "恩施许家坪"),
        ("ZHHH", "武汉天河"),
        ("ZHJZ", "荆州沙市"),
        ("ZHLY", "洛阳北郊"),
        ("ZHNY", "南阳姜营"),
        ("ZHQQ", "安阳红旗渠"),
        ("ZHSN", "神农架红坪"),
        ("ZHSY", "十堰武当山"),
        ("ZHXF", "襄阳刘集"),
        ("ZHXY", "信阳明港"),
        ("ZHYC", "宜昌三峡"),
        ("ZJHK", "海口美兰"),
        ("ZJQH", "琼海博鳌"),
        ("ZJSY", "三亚凤凰"),
        ("ZLAK", "安康富强"),
        ("ZLDH", "敦煌莫高"),
        ("ZLDL", "海西德令哈"),
        ("ZLGL", "果洛玛沁"),
        ("ZLGM", "格尔木"),
        ("ZLGY", "固原六盘山"),
        ("ZLHB", "海北祁连"),
        ("ZLHX", "海西茫崖"),
        ("ZLHZ", "汉中城固"),
        ("ZLIC", "银川河东"),
        ("ZLJC", "金昌金川"),
        ("ZLJQ", "嘉峪关酒泉"),
        ("ZLLL", "兰州中川"),
        ("ZLLN", "陇南成县"),
        ("ZLQY", "庆阳"),
        ("ZLTS", "天水麦积山"),
        ("ZLXH", "甘南夏河"),
        ("ZLXN", "西宁曹家堡"),
        ("ZLXY", "西安咸阳"),
        ("ZLYA", "延安南泥湾"),
        ("ZLYL", "榆林榆阳"),
        ("ZLYS", "玉树巴塘"),
        ("ZLZW", "中卫沙坡头"),
        ("ZLZY", "张掖甘州"),
        ("ZPBS", "保山云瑞"),
        ("ZPCW", "沧源佤山"),
        ("ZPDL", "大理凤仪"),
        ("ZPDQ", "迪庆香格里拉"),
        ("ZPJH", "西双版纳嘎洒"),
        ("ZPJM", "澜沧景迈"),
        ("ZPLC", "临沧博尚"),
        ("ZPLJ", "丽江三义"),
        ("ZPMS", "德宏芒市"),
        ("ZPNL", "宁蒗泸沽湖"),
        ("ZPPP", "昆明长水"),
        ("ZPSM", "普洱思茅"),
        ("ZPTC", "腾冲驼峰"),
        ("ZPWS", "文山砚山"),
        ("ZPZT", "昭通"),
        ("ZSAM", "厦门高崎"),
        ("ZSAQ", "安庆天柱山"),
        ("ZSBA", "蚌埠滕湖"),
        ("ZSBO", "亳州"),
        ("ZSCG", "常州奔牛"),
        ("ZSCN", "南昌昌北"),
        ("ZSDY", "东营胜利"),
        ("ZSFY", "阜阳"),
        ("ZSFZ", "福州长乐"),
        ("ZSGS", "吉安井冈山"),
        ("ZSGZ", "赣州黄金"),
        ("ZSHC", "杭州萧山"),
        ("ZSHZ", "菏泽牡丹"),
        ("ZSJD", "景德镇罗家"),
        ("ZSJG", "济宁大安"),
        ("ZSJH", "池州九华山"),
        ("ZSJJ", "九江庐山"),
        ("ZSJU", "衢州"),
        ("ZSJX", "嘉兴南湖"),
        ("ZSLG", "连云港花果山"),
        ("ZSLI", "丽水"),
        ("ZSLO", "连城冠豸山"),
        ("ZSLQ", "台州路桥"),
        ("ZSLY", "临沂启阳"),
        ("ZSNB", "宁波栎社"),
        ("ZSNJ", "南京禄口"),
        ("ZSNT", "南通兴东"),
        ("ZSOF", "合肥新桥"),
        ("ZSPD", "上海浦东"),
        ("ZSQD", "青岛胶东"),
        ("ZSQZ", "泉州晋江"),
        ("ZSRJ", "赣州瑞金"),
        ("ZSRZ", "日照山字河"),
        ("ZSSH", "淮安涟水"),
        ("ZSSM", "三明沙县"),
        ("ZSSR", "上饶三清山"),
        ("ZSSS", "上海虹桥"),
        ("ZSTX", "黄山屯溪"),
        ("ZSWA", "芜湖宣州"),
        ("ZSWF", "潍坊"),
        ("ZSWH", "威海大水泊"),
        ("ZSWX", "无锡硕放"),
        ("ZSWY", "武夷山"),
        ("ZSWZ", "温州龙湾"),
        ("ZSXZ", "徐州观音"),
        ("ZSYA", "扬州泰州"),
        ("ZSYC", "宜春明月山"),
        ("ZSYN", "盐城南洋"),
        ("ZSYT", "烟台蓬莱"),
        ("ZSYW", "义乌"),
        ("ZSZS", "舟山普陀山"),
        ("ZUAL", "阿里昆莎"),
        ("ZUAS", "安顺黄果树"),
        ("ZUBD", "昌都邦达"),
        ("ZUBJ", "毕节飞雄"),
        ("ZUBZ", "巴中恩阳"),
        ("ZUCK", "重庆江北"),
        ("ZUDA", "达州金垭"),
        ("ZUDC", "稻城亚丁"),
        ("ZUDJ", "铜仁德江"),
        ("ZUDR", "日喀则定日"),
        ("ZUGU", "广元盘龙"),
        ("ZUGY", "贵阳龙洞堡"),
        ("ZUGZ", "甘孜格萨尔"),
        ("ZUHY", "阿坝红原"),
        ("ZUJZ", "九寨黄龙"),
        ("ZUKD", "甘孜康定"),
        ("ZUKJ", "凯里黄平"),
        ("ZULA", "阆中古城"),
        ("ZULB", "黔南荔波"),
        ("ZULS", "拉萨贡嘎"),
        ("ZULZ", "泸州云龙"),
        ("ZUMT", "遵义茅台"),
        ("ZUMY", "绵阳南郊"),
        ("ZUNC", "南充高坪"),
        ("ZUNP", "黔东南黎平"),
        ("ZUNZ", "林芝米林"),
        ("ZUPL", "阿里普兰"),
        ("ZUPS", "六盘水月照"),
        ("ZUQJ", "黔江武陵山"),
        ("ZURK", "日喀则和平"),
        ("ZUSH", "山南隆子"),
        ("ZUTF", "成都天府"),
        ("ZUTR", "铜仁凤凰"),
        ("ZUUU", "成都双流"),
        ("ZUWL", "重庆仙女山"),
        ("ZUWS", "重庆巫山"),
        ("ZUWX", "万州五桥"),
        ("ZUXC", "西昌青山"),
        ("ZUYB", "宜宾五粮液"),
        ("ZUYI", "兴义万峰林"),
        ("ZUZH", "攀枝花保安营"),
        ("ZUZY", "遵义新舟"),
        ("ZWAK", "阿克苏红旗坡"),
        ("ZWAL", "阿拉尔塔里木"),
        ("ZWAT", "阿勒泰雪都"),
        ("ZWBL", "博乐阿拉山口"),
        ("ZWCM", "且末玉都"),
        ("ZWFY", "富蕴可可托海"),
        ("ZWHJ", "和静巴音布鲁克"),
        ("ZWHM", "哈密伊州"),
        ("ZWHZ", "石河子花园"),
        ("ZWKC", "库车龟兹"),
        ("ZWKL", "库尔勒梨城"),
        ("ZWKM", "克拉玛依古海"),
        ("ZWKN", "布尔津喀纳斯"),
        ("ZWLK", "巴里坤大河"),
        ("ZWNL", "新源那拉提"),
        ("ZWQT", "奇台江布拉克"),
        ("ZWRQ", "若羌楼兰"),
        ("ZWSC", "莎车叶尔羌"),
        ("ZWSH", "喀什徕宁"),
        ("ZWTC", "塔城千泉"),
        ("ZWTK", "塔什库尔干红其拉甫"),
        ("ZWTL", "吐鲁番交河"),
        ("ZWTN", "和田昆冈"),
        ("ZWTS", "图木舒克唐王城"),
        ("ZWWW", "乌鲁木齐天山"),
        ("ZWYN", "伊犁伊宁"),
        ("ZWYT", "于田万方"),
        ("ZWZS", "昭苏天马"),
        ("ZYAS", "鞍山腾鳌"),
        ("ZYBA", "白城长安"),
        ("ZYBS", "白山长白山"),
        ("ZYCC", "长春龙嘉"),
        ("ZYCH", "长海大长山岛"),
        ("ZYCY", "朝阳"),
        ("ZYDD", "丹东浪头"),
        ("ZYDQ", "大庆萨尔图"),
        ("ZYDU", "五大连池德都"),
        ("ZYFY", "抚远东极"),
        ("ZYHB", "哈尔滨太平"),
        ("ZYHE", "黑河瑷珲"),
        ("ZYJD", "大兴安岭鄂伦春"),
        ("ZYJM", "佳木斯松江"),
        ("ZYJS", "建三江湿地"),
        ("ZYJX", "鸡西兴凯湖"),
        ("ZYJZ", "锦州锦州湾"),
        ("ZYLD", "伊春林都"),
        ("ZYMD", "牡丹江海浪"),
        ("ZYMH", "漠河古莲"),
        ("ZYQQ", "齐齐哈尔三家子"),
        ("ZYSD", "绥芬河东宁"),
        ("ZYSQ", "松原查干湖"),
        ("ZYTL", "大连周水子"),
        ("ZYTN", "通化三源浦"),
        ("ZYTX", "沈阳桃仙"),
        ("ZYYJ", "延吉朝阳川"),
        ("ZYYK", "营口兰旗"),
    ];

    private static readonly IReadOnlyDictionary<string, string> BuiltIn =
        Ledger.ToDictionary(row => row.Id, row => row.Name, StringComparer.Ordinal);
}
