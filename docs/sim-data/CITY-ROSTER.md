# ATCX 模拟城市名册：资料来源与验算

2026-12-15 核对。此名册是虚拟频道编排所需的**地名索引**，并非空域、实际管制单位、航空地图或真实电台资料；没有频率、经纬度、扇区范围或机场归属。不能按这张表推导现实移交。编码稳定、频道稳定是两个独立要求；更新资料应保留旧键与已分配频道，不按行号重新分配。

## 720 个逐城条目

- CN：695 个设市条目（4 个直辖市、293 个地级市、398 个县级市）。取 [yescallop/areacodes 2025 年底快照](https://github.com/yescallop/areacodes/blob/325ae56384fd00cb7debd1889e6118449d11e66b/data/2025.txt) 中名称以“市”结尾的 694 条，另补 2026-04-17 [新疆自治区公布设立的草湖市](https://www.xinjiang.gov.cn/xinjiang/tzgg/202604/3691350b13064945947d8f78933ccb3e.shtml)。原项目声明 [CC0 1.0](https://github.com/yescallop/areacodes/blob/325ae56384fd00cb7debd1889e6118449d11e66b/LICENSE)，[说明](https://github.com/yescallop/areacodes/blob/325ae56384fd00cb7debd1889e6118449d11e66b/README.md)追溯到国家地名信息库。该快照为公开整理版，未冒称从民政部直接下载。市级数量与[区划地名网 2026 汇总](https://www.xzqh.org/show/china/2026/index.html)一致，不能据此排除其他尚未发布或收录的变化。
- HK、MO：香港和澳门特别行政区各 1 个模拟条目，源自上述快照，不另把市辖区或堂区列为城市。
- TW：23 个设市条目，含 6 个直辖市、3 个市、14 个县辖市。手工编排名称及简体显示，依据[地方制度概况](https://www.moi.gov.tw/cp.aspx?n=674)核对数量，依据[县市乡镇对照表](https://opendata.cwa.gov.tw/opendatadoc/Opendata_City.pdf)核对地名和所属县。只使用地名事实，未打包政府网站原表、图像或原文。
- 这里的“逐城”不是“逐县区”。未设市的县、地区、盟、自治州、市辖区、乡镇本身不单列；例如海拉尔区属于呼伦贝尔市。无机场城市仍纳入。机场覆盖、跨区路线和动态匹配须另行核验，不能用城市数量充抵。

## 构建与校验

输入为固定提交的 2025.txt，SHA-256 为 `73520f533c8e3f1aadb3bb55166656a491fb1e7703b2e2172e5694ec8845bab0`。在含 build_cities.py 的目录运行（Python 3.9+，仅标准库）：

```sh
curl -fsSL https://raw.githubusercontent.com/yescallop/areacodes/325ae56384fd00cb7debd1889e6118449d11e66b/data/2025.txt -o 2025.txt
python3 build_cities.py 2025.txt cities.csv
python3 build_cities.py 2025.txt cities.csv --verify
```

原始名册 cities.csv 不含频道号；可在附加频道前后按以下基础列比对。输出为 UTF-8、无 BOM、LF、720 条数据，SHA-256 为 `a3872dd2ab79da61285a88a038ac24af85b51da44e661a3f06c4871e44f73ab7`。

- `city_id`：ATCX 模拟键，非官方代码声明。CN、HK、MO 一般借用快照中的六位数字作为后缀；草湖市 `CN-659013` 是预留的内部键，不能作为官方代码引用；TW 使用自编 `TW-001` 至 `TW-023`。
- `region,province,city,level,parent`：模拟分区、省级标签、地名、层级、展示分组。parent 按代码前缀分组，没有对应地级单位时用省级名；顶层条目标自身。它不等同于实际行政代管或管制交接。
