# D 组 · 计划获取、编辑和本机历史

## 审查与变更

基线 a1a0ae0 已有 FlightPlanCompatibility 本地 JSON、XML 与 navlog 解析。FlightWindow 只保留 NavigationEvidence，丢弃了后续航路比对需要的结构化结果。原界面只写 JSON，未提供远程读取、编辑或历史快照入口。本轮复用已有解析器，不重复实现坐标与周期判断。

|路径|职责|
|---|---|
|src/ATCX.Core/Plans/SimBriefReader.cs|官方 HTTPS 查询，12 秒时限，禁用默认客户端的重定向和 Cookie，屏蔽含账号的错误|
|src/ATCX.Core/Plans/PlanDraft.cs|本地 JSON/XML 与远程 OFP 共用 8 MiB 上限，提取航路文本，支持手输和编辑|
|src/ATCX.Core/Plans/PlanHistory.cs|显式保存、列举及恢复独立快照，先写临时文件再移动|
|src/ATCX.Desktop/FlightWindow.xaml、FlightWindow.xaml.cs、FlightWindow.Plans.cs|训练窗口入口和选定的计划，读取失败保留上一份，训练中不替换航班身份|
|src/ATCX.Desktop/PlanWindow.xaml、PlanWindow.xaml.cs|独立非模态管理窗口，不阻断训练通信|
|tests/ATCX.Core.Tests/PlanManagementTests.cs|14 个离线用例，使用 HTTP 替身和临时目录|
|docs/parallel/D.md|接口、来源和验证边界|

## 使用方法

训练窗口中可直接导入 JSON/XML，或打开「SimBrief / 航路」。输入 Pilot ID 或用户名，留空 Static ID 后点击读取即可请求最近一次 OFP。对有已知 Static ID 的 API 航班，可使用 Pilot ID 与 Static ID 组合查询该航班最新版本。若需要保留多个版本，逐次点击「保存本机快照」，从 UTC 时间和两场标识列表选择后打开。静态编号查询不等于账户完整历史枚举。

手动录入两场、机型、呼号和航路文本，或编辑已导入的航路。点击应用才更新训练窗口。更改机场或航路后，原 navlog、坐标与周期证据作废。手输内容可能包含航路、DCT 或程序名，不能把这些词当成验证过的航路点。所有航路仅作训练，不写机载设备，不签发许可。

## 接口与隐私

- FlightWindow.SelectedPlan 暴露 FlightPlanImportResult，SelectedRouteText 提供航路文本。优先使用 general.route，缺失时按顺序展示 navlog 标识，无法获取时保留空白。
- SimBriefReader.FetchAsync 只提交账号标识和可选 Static ID，不要求密码。原始 OFP、账号查询字段和请求地址不保存。显式保存的计划字段以明文置于本机用户 LocalApplicationData/ATCX/plans，含起讫点、呼号、机型、周期、航路及可用的航路点证据。请勿在航路或机型字段输入个人信息。
- 官方依据为 [Navigraph 最新计划查询](https://developers.navigraph.com/docs/simbrief/fetching-ofp-data) 和 [特定 API 航班 Static ID](https://developers.navigraph.com/docs/simbrief/using-the-api)。未发现可用的官方账户全历史列表接口。此实现不代用户登录，不读取密码。

## 验证

离线测试覆盖查询参数、非成功响应、拒绝无机场的在线文档、超时、超限、编辑失效、历史恢复和隐私。使用 dotnet test ATCX.sln --filter FullyQualifiedName~PlanManagementTests 复测。分支 CI 结果由总集成报告登记。未使用用户账号发送真实请求，Windows WPF、外部服务和具体机模尚待联调。
