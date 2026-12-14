# B 组 · 航路与程序证据核对

以 a1a0ae0 为基线。旧代码会跳过 navlog 中的无效项并拼接两侧航段，纯标点标识也可能在清洗后相等。结构化点序列与编辑后的文字航路缺少一致性检查。程序核对没有排除两个同样无效的周期，也未检查其所属航班的周期。基线 CI 另报 FlightPlanCompatibilityTests.cs 的 CS8602。

## 接口与降级

调用 ATCX.Core.Continuity.NavigationReview.Compare，依次传入航班标识、导入结果、机载周期、机载有序航路点、可选的计划和机载程序清单。传递缺失数据时使用 null。过期、未关联本航班的机载快照由提供者撤销。

- Labels 只比较两场和周期。相同旧标签不证明导航数据库有效。
- Sequence 比较有序标识及重复项。Identity 另查坐标、区域及设施类型。缺失坐标不会被填为零。两者的 Unavailable 不能视为一致。
- Procedures 按 Sid、Star、Approach 分开返回。每侧只接受一个活动选择。程序名称、跑道、周期、过渡点序列及所属计划周期均一致时只记录 MatchingLabelsOnly。没有程序资料就保持 Unavailable。
- HasConflict 标出已有证据的冲突。false 也可能表示证据不足。Evidence 可交给 FlightContinuityEngine，合并机组输入时保留原有 MissingFix 标志。航路或程序冲突会触发降级，训练联系继续。
- JSON/XML 解析保留可读计划身份，有缺口时标记 Navigation.MissingFix。FixIdents 仅用于显示可读项，比较请传整个导入结果。无效的原始序列不会被删项拼接。标识仅去除首尾空白、统一大小写，保留短横线，其他未支持格式保守降级。

## 文件与验证

|文件|变化|
|---|---|
|FlightPlanCompatibility.cs|JSON/XML 一次提取标识和坐标，保留断点信号|
|NavigationFixIdentity.cs、RouteCompatibility.cs、RouteIdentityCompatibility.cs|拒绝空标识，检查顺序、长度和结构化点与文本的一致性|
|ProcedureCompatibility.cs、NavigationReview.cs|程序与航班周期交叉检查，汇总各维度诊断|
|FlightPlanCompatibilityTests.cs、NavigationReviewTests.cs|修订可空断言，新增 14 个测试用例|
|docs/parallel/B.md|本报告|

本组测试使用合成输入，不含可供实际导航的航路。独立执行命令为 `dotnet test tests/ATCX.Core.Tests -c Release --filter FullyQualifiedName~NavigationReviewTests`。本地无 .NET SDK，已运行 git diff --check，编译和 xUnit 以本分支 Actions 记录为准。

未接入真实 FMC、厂商 AIRAC 数据库或已核准的程序航段几何。程序选择必须由外部提供，不从点名猜测。尚无实机验收，不能用结果签发许可。
