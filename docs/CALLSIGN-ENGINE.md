# ATCX 国内呼号引擎

## 产品范围

ATCX 第一阶段只服务中国大陆、香港、澳门、台湾地区的民航模拟运行。默认航空公司目录不加载欧美、日韩或其他海外运营商；未知/海外呼号只按 ICAO 字母表逐字拼读，不猜测运营商。

代码以 `DomesticRegion` 区分：
- `MainlandChina`
- `HongKong`
- `Macau`
- `Taiwan`

`GetDomesticDirectory(region)` 可查询全部国内目录或按区域过滤。

## 发音规则

`ATCX.Core.Radio.CallsignEngine` 将原始飞行计划呼号转换为中文普通话和国际英语语音文本。已登记运营商使用正式 telephony designator，航班号数字逐位读；未知呼号采用 ICAO 拼读字母表，不猜公司名。原始呼号必须保留在航班数据、UI 和日志中。

Examples:
- `CCA981` -> `国航九八幺` / `AIR CHINA Niner Ait Wun`
- `CPA123` -> `国泰航空一两三` / `CATHAY Wun Too Tree`
- `AMU456` -> `澳门航空四五六` / `AIR MACAU Fower Fife Six`
- `CAL789` -> `中华航空拐八九` / `DYNASTY Seven Ait Niner`
- `TTW321` -> `台湾虎航三两幺` / `SMART CAT Tree Too Wun`
- `SJX888` -> `星宇航空八八八` / `STARWALKER Ait Ait Ait`

## 国内目录数据

首批条目按区域分组，主要依据 FAA 发布的 ICAO 三字码/无线电呼号对照表核对：
- 大陆运营商：国航、国货航、东航、南航及货运/子公司、厦航、春秋、海南、华夏、西部、重庆、邮政、吉祥、龙浩、瑞丽等已列条目。
- 香港：国泰、国泰航空货运、香港航空、香港快运、香港货运航空、香港政府飞行服务队。
- 澳门：澳门航空。
- 台湾：中华航空、华信航空、台湾虎航、星宇航空。

Sources:
- FAA 3-letter encode table: https://www.faa.gov/air_traffic/publications/atpubs/cnt_html/chap3_section_1.html
- FAA telephony decode table: https://www.faa.gov/air_traffic/publications/atpubs/cnt_html/chap3_section_2.html
- FAA 3-letter decode table: https://www.faa.gov/air_traffic/publications/atpubs/cnt_html/chap3_section_3.html
- ICAO 3LD system overview: https://www.icao.int/operational-safety/Designators-and-indicators

This is a curated starter directory, not a complete or live ICAO database. Some FAA entries have a broad country label; ATCX region labels are product organization for filtering, not a statement about legal or geopolitical status. Directory membership should be reviewed against current operator/CAA data before release.

## Operational limitations

- No automatic callsign abbreviation; a phraseology state machine must authorize abbreviated forms.
- No similarity/confusable-callsign detection yet.
- No automatic integration into the live ATC conversation/TTS pipeline yet.
- No full domestic operator database import yet.
- Validate all Chinese readback conventions and TTS pronunciations with native ATC phraseology review.
