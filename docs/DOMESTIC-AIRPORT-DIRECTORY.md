# ATCX 国内机场数据库（首批）

## 范围

首批覆盖中国大陆主要枢纽机场，以及香港、澳门、台湾主要民用机场。目录支持 ICAO 四字码、IATA 三字码、中文名、英文名、城市检索和区域筛选。

## 代码规则

- ICAO 四字码用于飞行计划、管制和运行数据。
- IATA 三字码用于航班/商业显示和用户搜索。
- 两种代码都指向同一机场实体；城市代码不应当作机场代码。
- 同一城市多机场分别建档，例如北京 PEK/PKX、上海 PVG/SHA、成都 CTU/TFU。

## 首批字段

目前仅保存机场识别信息：ICAO、IATA、中英文名称、城市、产品区域。没有擅自填入跑道、频率、停机位、进离场程序或管制扇区数据。

## 数据来源与校验边界

- CAAC 2025 民用运输机场生产统计公告用于确认大陆机场体系规模和统计口径：https://www.caac.gov.cn/English/News/202603/t20260304_230166.html
- FAA/OurAirports 等公开汇编的机场代码可用于开发期交叉核验，但不能替代现行中国 AIP、香港 AIP、澳门 AIP 或台湾地区 AIP。
- 香港民航处关于珠三角机场协同的说明列出香港、广州、澳门、深圳、珠海等主要机场：https://www.cad.gov.hk/english/airspace.html
- IATA 解释 IATA 三字码与 ICAO 四字码用途不同：https://www.iata.org/en/iata-repository/pressroom/fact-sheets/fact-sheet-iata-location-codes/

该目录是开发期精选首批，不是完整机场清单。上线前需按官方 AIP 逐项核对代码、正式名称、运行状态和有效日期。

## 下一阶段

1. 扩充至全部民用运输机场。
2. 增加官方 AIP 版本号、生效日期和来源字段。
3. 单独导入跑道、频率、导航设施、SID/STAR/进近程序。
4. 对机场数据做版本更新与变更审计。

### CCA1234 验收目的地补录 · 2026-12-14

仅供名称检索。济南遥墙国际机场的[中文名称](https://www.jinan.gov.cn/col120762/art/2018/art_120762_4979531.html)、[ICAO 标识 ZSJN](https://www.icao.int/sites/default/files/APAC/Meetings/2023/2023%20AAITF18/Flimsies/Flimsy-01-Doc7383-Aeronautical-Information-Services-Provided-by-States.pdf#page=153)及[三字码 TNA](https://www.csair.com/sg/en/tourguide/Check-in_Procedures/online_checkin/)分别核对。未引入坐标、跑道、程序或频率。
