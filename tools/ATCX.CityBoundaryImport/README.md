# 市界转换与核验（MSFS 2024 模拟）

本工具不联网取图、不签发管制指令、不向模拟器写频率。它把**已审核、已分区**的 GeoJSON 转成[桌面导入格式](../../docs/reports/SIMULATED-CITY-BOUNDARIES.md)，并用应用自己的 `SimulatedCityBoundaryIndex.Load` 回读，再检查不同城市的内部是否重叠。不会自动裁剪、按名称匹配或猜最近城市。

**随附可用市界仍为 0/720**。名册含大陆 695、香港 1、澳门 1、台湾 23 条。即使 720 个键全部存在，也不表示行政区划正确、覆盖所有航段或取得发布许可。

## 数据候选与审核

核对 Geofabrik 索引可见同一日期 **2026-12-14** 的 OSM 快照（档名日期，不等于各行政界线的法律生效日）：[china-261214.osm.pbf](https://download.geofabrik.de/asia/china/index.html)、[hong-kong-261214.osm.pbf](https://download.geofabrik.de/asia/china/hong-kong/index.html)、[macau-261214.osm.pbf](https://download.geofabrik.de/asia/china/macau/index.html)、[taiwan-261214.osm.pbf](https://download.geofabrik.de/asia/taiwan/index.html)。这些是原始地理对象，**不是**已匹配的市界集合。区域提取范围会重叠；下载页的同名 `.geojson` 仅标示提取范围。依 [OpenStreetMap 许可](https://www.openstreetmap.org/copyright)（[ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/)）核实署名、许可标示和衍生数据库共享要求。未下载、未分发或认可这些图层。另见 [geoBoundaries CHN ADM3](https://www.geoboundaries.org/api/current/gbOpen/CHN/ADM3/)：2026-11-06 构建的 CHN-ADM3-62558664 表示 **2017** 年县市混合单元，不能当作新版名册的匹配表。

启用前须由数据负责人：

1. 验证每份原始快照、许可兼容性、使用及再分发权限、署名展示与有效期；保存来源、版本、SHA-256、处理链、审核记录。多个来源需先形成可追溯、许可相容的一份快照。
2. 独立检查对象身份、坐标系及上下级关系。将子市范围从父市扣除，复核共享边、飞地、岛屿、缺口和简化误差，整理为一城一要素；不能仅按键前缀推断范围。对部分集也必须先排除未包含的子市，工具无法从缺失几何验证这一点。
3. 将整理后文件的**字节**散列和逐项映射固定在独立复核的清单中。批准实际数据后在 Windows 的「导入市界 · SIM」里导入，按[入界提示](../../docs/reports/SIMULATED-CITY-ENTRY.md)完成 MSFS 2024 实飞对照。散列仅防错配，不是签名或批准证明。

## 使用

从仓库根目录运行，.NET 8，独立工具依赖 [NetTopologySuite 2.6.0](https://www.nuget.org/packages/NetTopologySuite/2.6.0)（BSD-3-Clause），不加入桌面应用。测试仅需 Python 3.9+ 标准库。

```sh
dotnet build tools/ATCX.CityBoundaryImport -c Release
python tools/ATCX.CityBoundaryImport/test_import.py
dotnet tools/ATCX.CityBoundaryImport/bin/Release/net8.0/ATCX.CityBoundaryImport.dll source.geojson review.json new.geojson
```

- 默认必须匹配整个内置名册。仅对已审部分集在末尾加 `--allow-partial`；无论哪种模式均要求输入要素和映射严格一一对应。新文件不得已存在。成功返回 0，标准输出为 JSON（审核引用、三份文件的 SHA-256、城市数及全部缺失键）；失败返回非零。留存原清单与报告，不以部分集代替全国验收。
- 输入 UTF-8 无 BOM，JSON 深度不超过 12、无重键。源文件最多 64 MiB，顶层 FeatureCollection（可有 name、bbox），Feature 可带 id、bbox。每项 `properties` 中指定的稳定原始键必须是字符串，其他属性丢弃。几何严格为 WGS84 经纬度 Polygon/MultiPolygon（只含 type、coordinates），不接受额外 CRS 声明，不做投影变换。输出遵守桌面载入器的全部限制（含 32 MiB、50 万坐标点）。
- 允许不同城市共点、共边，拒绝内部相交、包含或重合；跨城市包围盒相交候选累计检查上限为 2,000 万个参与坐标点。共边上的采样仍不判城。工具不能证明不存在地理空洞、虚假坐标、倒置经纬度或伪造授权。
- 审核清单最多 1 MiB。下为**结构示例**，不是可用数据或审批。替换散列、审核引用、来源、版本、许可、有效期与映射；有效期为 UTC 左闭右开，不接收已失效或未来才生效的包。示例中每个源要素的 `properties.stable_id` 对应 `mapping` 的一个键。

```json
{
  "sha256": "<reviewed source file SHA-256, 64 hex digits>",
  "reviewRef": "<review record ID>",
  "idProperty": "stable_id",
  "mapping": {"example-a": "CN-110000", "example-b": "CN-120000"},
  "atcx": {
    "source": "https://example.org/fixture",
    "license": "Synthetic only",
    "version": "example-1",
    "crs": "WGS84",
    "effectiveUtc": "2026-01-01T00:00:00Z",
    "expiresUtc": "2027-01-01T00:00:00Z"
  }
}
```
