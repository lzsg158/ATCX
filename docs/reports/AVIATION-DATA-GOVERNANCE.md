# ATCX 第 8 项：航空数据目录和覆盖门槛

固定基线 `53201cca5bf3137407d3370c5e059a1d75f63f2c`。仅供模拟训练。**本次交付数据治理及缺口检查，不交付可用的真实机场图、程序或运行许可。** 未修改总清单、上游导航规则或原有 CSV/GeoJSON 导入器。

## 覆盖与来源核对（2026-12-15 UTC+8）

沿用项目 `DomesticAirportDirectory` 的检索种子和 `NationalAirportDataset` 的地区代号。以下数量是代码中可搜索的机场条目，不是行政区域内的机场总量、权威资料数量或覆盖率。未获得完整且可核验的有效分母，不报告覆盖百分比。查阅的是公开的来源说明或索引；没有接受额外使用协议、复制航图或转换受限数据。

|范围|检索种子|随本分支交付的正式审核数据包|来源和权利边界|
|---|---:|---:|---|
|CN 中国大陆|28|0|[民航局公布的情报工作规则修订资料](https://www.caac.gov.cn/PHONE/XXGK_17/XXGK/MHGZ/202301/P020230105518512530910.pdf)用于确认主管体系，非可直接导入的机场资料或授权。待取得有权提供者出具的范围、版本和许可。|
|HK 香港|1|0|[香港民航处 AIS](https://www.ais.gov.hk/) 的版权说明要求事先取得书面授权方可复制、改编或分发相关作品。当前无该授权。|
|MO 澳门|1|0|[澳门民航局 AIP](https://www.aacm.gov.mo/en/industry-page/DataCompilation/AIP) 提醒下载后不再受控。[使用条款](https://www.aacm.gov.mo/en/about/terms)中的非商业、注明出处和日期等许可不等于可以改制或商业再分发；须另核权利及第三方内容。|
|TW 台湾|4|0|[电子式飞航指南](https://ais.caa.gov.tw/eaip/)列出出版与生效日；[官方入口](https://ais.caa.gov.tw/eaip/PORTAL/)提供更新说明。未取得适用于转换、模拟使用和再分发的授权证明。|

本分支不把机场名称、OurAirports 记录、用户输入、相同 AIRAC 标签或航迹推断为官方几何。运行 `AviationCoverageInventory.Report(catalog, now)` 可见检索种子范围内的明细：34 个机场 × 10 层（机场、跑道、滑行道、机位、等待点、限制区、拓扑、SID、STAR、进近），另有 4 个地区 × 2 层（航路、扇区）。空目录时 **348 条均为 Missing**，包括 ZBAD 和 ZSJN，不是完成 348 项数据生产。该快照仅供审计，不能缓存后直接用于导航。

## 边界与接入

1. `AviationDataCatalog.Stage(manifestJson, payload)` 接收严格的单层 JSON 描述与原始字节；字段定义见 `AviationManifest`。Schema=1，Layers 为位掩码整数，Region 为 CN/HK/MO/TW，Airport 为四位大写字母；REGION 只可标识航路、扇区。UTC 时间显式 Z 或 +00:00。Source 为不含登录、参数或片段的 HTTPS 引用，LicenseReference 是经脱敏的授权记录号，不是密钥。SHA-256 使用大写十六进制。拒绝未知/重复字段、无许可引用、错误日期、错误摘要、超限输入。只保留元数据（会话内最多 4096 版）；原字节、授权凭证和审阅回执由授权宿主另行保管。不同包应使用不同版本号。
2. **没有默认信任**。独立可信宿主实现 `IAviationReviewSource.Resolve`，对同一份清单和摘要提供可撤销、带有效期且精确绑定的审核回执。实现者须在后台验证发布者、权利链、空域范围、真实发布及生效日、AIRAC 日历、临时变更和内容质量，包括跑道等待点及禁区；回调只读取可信本地快照，不能联网、阻塞或从导入包内取批复。版本号和哈希仅证明身份，不能代替审核。YY01..13 为与现有导航模块一致的支持范围；不支持的周期拒绝，不推定年历。模拟使用许可不含向用户分发的权利。
3. `Activate(manifest, expectedRevision, now)` 仅显式启用登记过的版本；版本冲突、时钟回退、超期、许可或复核不满足时拒绝。相同标识但来源、权限或载荷改变的冲突版本在本会话内隔离，需不同版本补救。替换覆盖同一层时，整个旧包退出，不能遗留旧版拓扑。撤销使用 `Withdraw`，不自动回退。回滚也必须明确选择仍有效、重新核验且未撤销的旧版。重启后先重建可信审核和撤销记录，未重建前默认无资料。
4. `Inspect(region, airport, layers, now)` 对每次读取重新核验同一审核编号、有效期、状态和摘要，只有同包各层均满足才返回 Active；跨包组合视为冲突。由宿主对实际使用的不可变字节重新计算摘要，并核验版本、周期和场景。地面模块可绑定 `catalog.IsGroundCurrent(region, airport, version, airac, sha256, now)` 委托，精确匹配六个地面图层；不得由清单直接构造放行。导航模块同样仅把命中作为一个必要条件，保留既有逐航段核对和许可门槛。许可失效或数据未就绪时只报告缺口、保留人工协调与遥测，禁止编造坐标、路径或签发许可。
5. 这不是签名服务器、全局永久撤销库、飞行程序解析器或图形管理面板。真实数据供应链、审核回执提供者、跨重启持久化、全量导入、生产宿主接入、Windows/MSFS 测试和正式发布仍须独立审核。单次测试的合成审批器和示例字节仅在测试项目中存在。

## 复验

```sh
dotnet restore ATCX.sln
dotnet build ATCX.sln -c Release --no-restore
dotnet test ATCX.sln -c Release --no-build --filter 'FullyQualifiedName~AviationCoverageInventoryTests|FullyQualifiedName~AviationDataCatalogTests'
dotnet test ATCX.sln -c Release --no-build
```

清单：`src/ATCX.Core/Airports/AviationDataCatalog.cs`、`src/ATCX.Core/Airports/AviationCoverageInventory.cs`、两份同名 xUnit 测试及本报告。最终 SHA、GitHub Actions 运行与实测证据分别以草稿 PR 及交接记录为准。

Dot Linux 云端 .NET 8 Release 实测：目录治理 20/20，四地覆盖查询 5/5，合计专项 25/25；全量 841/841，未跳过，0 警告、0 错误。此为离线合成测试，不等于已获得真实航空资料或完成实机验收。
