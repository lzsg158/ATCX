# #17 模拟器验收与交接

## 证据范围

本轮使用 .NET 8 离线回放和模拟原生帧。合成航点、周期、模拟席位、指令、复诵和速度高度均不代表真实运行资料。未使用真实账号或商业航图。Windows 离线冒烟、实际 MSFS 和厂商接口分别验收。机模支持见 [能力表](NAV-MODEL-CAPABILITIES.md)。

## 复现

在仓库根目录运行以下命令。最后一条需 Windows 桌面环境。

```sh
dotnet restore ATCX.sln
dotnet build ATCX.sln -c Release --no-restore
dotnet test ATCX.sln -c Release --no-build
dotnet test tests/ATCX.Core.Tests -c Release --no-build --filter FullyQualifiedName~Cca1234NavigationRecoveryReplay
dotnet run --project tests/ATCX.Desktop.Smoke -c Release
```

## 实机矩阵

每次只连接一版 MSFS。记录 Windows 版本、模拟器构建、机型及插件版本、SimConnect DLL 来源和版本、ATCX SHA、UTC、用户许可范围、参考 AIRAC 来源与有效期。不要保存账号、访问链接、原始 OFP 或未获授权的程序资料。未取得对应版本或许可时填「未测」并写明依赖。

| 场景 | 2020 | 2024 | 通过条件 |
|---|---|---|---|
| 默认机基础遥测与 GPS | 未测 | 未测 | 地空、ft、fpm、kt 与同一时间模拟器状态相符，GPS 有效时核对下一点 |
| FBW A32NX | 未测 | 未测 | 有效配置与标题匹配，阶段提示不推进航班，移除可选数据仍有基础遥测 |
| Fenix A320 | 未测 | 未测 | 信号隔离、失效降级、无专有数据库宣称 |
| PMDG（记录具体型号） | 未测 | 未测 | 与其他厂商互换后无旧值复用 |
| 授权 SimBrief | 未测 | 未测 | 最新、指定历史、超时、取消、损坏、重试和手输路径均可恢复 |
| 合法程序数据 | 未测 | 未测 | 逐点对照同一有效期的来源、跑道、过渡、限制单位与顺序 |
| CCA1234 全航班及复飞 | 未测 | 未测 | 断流仍能人工报告，重连不复用旧许可，进近重审 |

## 操作与记录

1. 先在 Windows 完成离线冒烟。在获准的模拟器和机型上加载航班，再运行 ATCX 桌面程序。按能力表设置或留空机型配置。开始训练后在停机位、爬升、巡航、下降和复飞前后分别点击「导出诊断」。导出的是点击时的本地 JSON 快照，无后台上传。
2. 对照模拟器同时刻的地空状态、高度、垂直速度和地速。记录显示值、单位、时间差和偏差，不自行设定验收容差。切换 GPS 活动与无计划状态。在 SimConnect 无更新超过 5 秒后确认失效，导出断流记录，检查备用适配器或机组报告。断开再连接、切换机型并导出恢复记录，比较 SourceRevision。无机型绑定时不应启用专用遥测。
3. 在航路管理中由用户点击读取并核对再应用。保存本机快照，断网重试和关闭窗口，确认原计划不变。用本地损坏副本测试文件输入，恢复历史，再改手输航路，核对旧周期和坐标已移除。恢复网络后显式重读。禁止用他人账号或批量轮询。
4. CCA1234、ZBAD 至 ZSJN、A320 分别测同新、同旧、两种混用、缺项和损坏。在每一组核对来源、原因和下一步。未给参考周期时只显示相对匹配关系。机组手填周期与导入快照不符时必须重新协调。替换同周期计划，确认旧航路和进近的待复诵记录失效。
5. 有独立训练控制器时，按现有接口明确审核、签发和复诵；无控制器时只检查报告、阶段观察与重新协调，许可项标未测。复飞时旧着陆许可应中断，必须重新核实和协调。无数据不能推定许可。合成回放的各项通过不替代本表。

每个场景复制一行，记录诊断文件名并由复核人确认。

| UTC | 构建与机型 | 场景 / 输入来源 | 预期 | 实测与偏差 | 证据文件 | 结论 / 复核 |
|---|---|---|---|---|---|---|
| 待填 | 待填 | 待填 | 待填 | 未测 | 无 | 待验 |

## 给 #16 的接口说明

- 使用 NavigationSnapshot.Review 或 NavigationCompatibility.Assess 的 Review，按 ProcedureKind 取 Procedures[kind].Handoff。只有当前匹配的有序航段才返回 ProcedureEvidenceV1。两端来源和修订、合成标记、周期、有效窗口、机场、跑道、程序和过渡均应一并传递。窗口受快照采集后 15 分钟上限约束。按当前航班和时刻重新评估，不缓存为独立权限。
- 只支持可逐点对齐的 IF 起点与 TF 航段。其他路径、缺区域、未知坐标、非连续序列或双方限制不同均降级。RouteStart 是零基航路偏移，Legs[i] 与 TransitionFixes[i] 对齐。Altitude 和 IndicatedSpeed 沿用 #16 的原始 FT、IAS KT 表达式。此处只做一致性核对，不解释或执行限制。
- Match 为 MatchingLegEvidence 只表示输入一致。IndependentlyVerified 恒为 false。不能将 JSON 或 OFP 直接构造成 VerifiedProcedureCrossing。仍需由独立的 IProcedureConstraintSource 验证授权、真实有效期、当前过点及所有适用限制。合成和真实数据不得混用。换版、换源、撤销、过期和复飞时重新取得证据。
- 未修改垂直管理、许可会话、TOD、冲突、管制移交和总清单。集成时复核 NavigationEvidence 的新增 Revision 等值语义、ProcedureEvidence.Detail、FlightWindow 的计划输入，以及 #16 使用的接口和测试。

## PR #19 第一轮复审交接

### 来源与证据失效

- 每次 SimConnect 连接、AircraftLoaded / FlightLoaded 通知、已知标题切换、主流或标题超过 5 秒未更新均丢弃旧来源证据。重订阅本机数据时更换请求 ID，回调必须匹配当前请求与定义。主窗口还核对当前连接实例、世代和时间。AI 交通订阅不随本机请求重建。
- 同标题换机依赖实际收到的重新加载事件。标题、GPS 和 FBW 阶段都不是唯一实例 ID。若标题缺失或无法订阅事件，保留基础数值和手工报告，不跨帧沿用待执行证据。若模拟器未发出换机事件且所有可观测字段连续不变，仅靠通用接口无法识别该变化。实机验证时须记录事件是否到达，无法确认时显式断开并重新连接。
- FlightInputs 在发布和观察时均检查断流。配置、标题、来源世代改变或同时间戳冲突时轮换原有绑定。桌面清除机载周期、在途核验和可选缓存，重导入的快照不得早于新来源。导航复核的 Revision.Simulator 与当前主流关联。测试中相隔较远的控制器操作若预期连续遥测，必须在中间持续发布样本。ClearanceRecoveryTests 和 HandoffRecoveryTests 保留原断言并补足采样。
- 原 OFP 呼号或机型与选择不符或缺失时，编辑器生成未核验手工计划，DerivedFrom 仅记录来源身份。还原历史后同样处理。旧档案可读，既往已经被覆写且未保存的原始身份无法逆向恢复。

### CCA1234 与 #18 的联合回归契约

1. 复用 SimulationControllerDriverTests 的 Cca1234PersistentNavigationFromStandThroughGoAroundToParking。固定同旧、两个方向混用、双缺、损坏计划、损坏机载快照六组，逐帧保持同一份导航证据。三次未获独立核验的航路或进近请求均不签发，持续等待一分钟检查中英文重新协调提示。区分跑道独立证据、机组报告和程序许可，核对复飞、再进近和停机。另有七组可恢复资料的对照回放。
2. 在 #15 基线上用显式模拟控制器签发非程序爬升和下降，复诵后按秒注入 20 ft 的高度变化。合成目标 2500 / 1300 ft 仅用于测试。#15 在爬升到点或巡航转下降时会报告指令中断，后续遥测只记录已观察运动。此分支不提前调用高度 Finish，不将中断算作执行成功。
3. 总开发集成 #18 时，以复核过的 ea7e710f 接口为参考并核对最终版本。在 Issue 中提供当前帧 VerticalOwner 作为 VerticalIssuer，另测空签发人、过期帧和移交前原席位拒绝。读回后持续输入同源新样本。验证提前 Finish 被拒绝、有效阶段切换保持授权、达到目标且垂直速度稳定后再用当前签发人 Finish。将本分支对 #15 中断的断言换为 #18 的完整生命周期断言。不要放宽签发人或到达条件。
4. 同周期更换计划、快照或模拟器世代后检查 NavigationEvidence.Revision 的等值变化，旧许可核验和过点限制均不得跨代复用。禁止用 ProcedureEvidenceV1 替代独立限制来源。两分支实际联合运行由总开发完成。
5. 对照 #18 ea7e710f，共同修改文件为 src/ATCX.Desktop/FlightWindow.xaml、src/ATCX.Desktop/FlightWindow.xaml.cs 和 tests/ATCX.Core.Tests/ClearanceRecoveryTests.cs。另须适配 SimulationControllerDriverTests 的签发契约。保留双方失效检测、连续样本与原有断言。
