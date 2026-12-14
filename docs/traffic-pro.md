# Traffic Pro · 窗口 3 审查与接口交付

**2026-12-15 更新**　[接入、验收及交接报告](traffic-pro-acceptance.md) 记录现行版本、离线测试与实机缺口。

仅供 MSFS 仿真训练。测试中的坐标、扇区、交通来源、频率占位符和速度均为合成训练输入。本文没有发布航行情报。

## 审查结论与实施范围

2026-12-14 首轮检查覆盖 12 个分支、10 个开放 PR、源文件、测试与工作流。主线 main 位于 6b53e41，feature/flight-continuity 位于 82b21ee。#6 的 30883ce 已在 #9 parallel/i-integration 的 2119395 中。本分支直接从 2119395 起步，PR 以该集成分支为目标，保留总窗口的审核权。基线 [.NET CI](https://github.com/lzsg158/ATCX/actions/runs/49251634819) 通过 312 项，[WPF 检查](https://github.com/lzsg158/ATCX/actions/runs/49251634825) 通过。

| 原有实现 | 审查结果与处理 |
|---|---|
| AccRadarTrack、SimConnectAccTrackAdapter、TrafficAttribution | 已支持本机、附近飞机、来源证据与 6 秒时效。沿用相同模型、分类器和时效规则。 |
| AccRadarAutomationMonitor、AccConflictDetector、AccHandoffCoordinator | #6 已处理同呼号、相对垂直速度与指定目标交接。复用原算法和 #TrackId 选择器，新增从共享快照进入这些接口的回归。 |
| SimConnectNativeClient | 原先固定请求号、缓存会保留已消失的目标，最后一条为本机或坏帧时会提前返回。现在逐轮关联请求，完整批次剔除缺席目标，机型单独请求。 |
| RadarWindow 与 MainWindow | 原先关窗时丢失订阅结果，来源证据与附近目标只在雷达中相遇。现在主窗口维护会话，雷达按需读取，保留旧调用入口及训练目标。 |
| 开放开发工作 | #10 地图与 #11 语音独立。复查发现 #10 涉及相同主窗口，已将交通订阅移入 MainWindow.Traffic.cs，避免修改其断连处理位置。未合并任何分支。 |
| 自动化 | 原 CI 以 main 为目标。独立工作流仅由 feature/traffic-pro 推送触发，运行 Release、交通专项、全量测试、Windows WPF 离线检查。 |

实施顺序为统一对象与时效管理、接入原生扫描和桌面事件、离线回归、检查并行变更并加固会话边界。无需重写 ACC、Approach、Tower、语音或地图逻辑。

## 数据流与接入

1. SimConnectNativeClient 保留约 2 秒的附近飞机扫描周期。以本轮发起 UTC 时间作为该批位置的保守时间下界。按请求号丢弃跨轮回复。对象号为零或 IS USER SIM 非零时排除本机。仅在完整序列结束或明确空批次时清理缺席对象。无回复和残缺批次中的旧位置仍受 6 秒限制。请求同步失败会清空附近帧，遥测和其他提供方可继续工作。
2. ATC ID 和 ATC MODEL 通过独立可选请求提供标签和模型字符串。附近机型必须匹配本轮对象号与标签，晚到的模型随缓存下次发布。空标签以 OBJ-编号显示，缺失机型留空。本机有独立标识 MSFS-USER-AIRCRAFT。ATC ID 可能是注册号，模型可能是替代机模。两者均不足以证明在线身份。
3. 主窗口的 BindTraffic 检查当前客户端，使用原适配器把有效记录送入 TrafficPicture。位置为经纬度，单位为度。高度用英尺，速度用节，垂直速度用英尺每分钟。当前原生航向为真航向，沿用 ACC 的 TrackDegrees 字段，风中地面航迹误差仍需联测。
4. 主窗口公开只读 ITrafficPicture Traffic。ACC、Approach、Tower 可在每次计算时读取同一实例，或由宿主在同一周期分发一次 Read() 的结果。每次读取都检查过期。不可缓存旧快照当作下一周期的实时输入。雷达有一秒刷新计时器，并在本机和附近交通事件到达时刷新。窗口关闭不会停止采集。
5. 雷达使用现有监视器，保留独立训练目标。航班窗口每秒通过核心读取六席交通，沿用原始许可验证。本模块不发指令、不主动操作无线电、不自动接受交接。

```csharp
// 使用席位持有的监视器，每个周期只计算一次。
ITrafficPicture view = mainWindow.Traffic;
var frame = SeatTraffic.Read(view, ControllerPosition.Center, DateTimeOffset.UtcNow);
AccAutomationSnapshot result = monitor.Evaluate(frame.Tracks);
// result.Conflicts、result.HandoffWorkflows 与 frame.Tracks 通过 TrackId 关联。
```

### 提供方约定

- UpdateTrafficProvider(provider, capturedAt, rows) 接收单个来源的全量帧。提供方名称固定，帧时间严格递增，断线发送时间更新的空帧。UTC 观察时间不得晚于帧时间。接入端应校准时钟，只提交已经核实来源的 AI 或多人记录。未确认记录使用 UnclassifiedAircraft。
- 未关联的提供方本地 ID 按提供方隔离。仅在适配器能证明本会话的 SimObject 关联时设置 TrafficSample.LinkedSimObjectId，映射为 SIM-编号。本机标识保留。不会以呼号、机型或邻近坐标合并。相同对象选择最新有效整条观测，同一时刻优先原生，再按来源名排序。故障切换可退回较早且仍有效的备用观测，保留原时间戳。
- UpdateTrafficEvidence 接收所有受信任身份提供方的汇总全量列表，断开时移除对应证据。该入口只接受宿主信任的适配器，调用方负责核实提供方及关联，不提供网络认证。TrafficAttribution 核对目标 ID、呼号、提供方、时间与类别。位置更新和身份证据分离。异常、未来时间、缺证据及矛盾来源均不能产生已确认玩家。
- Targets 中 PositionProvider 指明位置提供方。OriginProviders 为参与归属判断的提供方。Confidence 分为 Own、Unverified、ProviderReported、Corroborated 和 Conflicting。多方一致只表示不同提供方名称报告同一类别。可信度不代表定位精度。对单个提供方无条件信任需要由接入方避免。
- 超过 6 秒时，位置从 Targets 和 RadarTracks 中撤下。Inactive 只含标识、最后观测时间和 Withdrawn 或 Expired，在最后观测后最多保留一分钟。短时间内恢复可读取 RecoveredAtUtc。撤回之前的迟到记录不能复活目标。重置会清空会话并拒绝重置前的位置和证据。6 秒和一分钟均为仿真策略。

## 审核修复 · SimConnect 来源隔离

[审核指令 7699259976](https://github.com/lzsg158/ATCX/pull/13#issuecomment-7699259976) 指出 SimConnect 掉线会误清整个交通快照。复查发现客户端释放路径也会调用全局重置。两处现在共用 DisconnectTraffic。

- 每个客户端绑定一次 `OpenSimConnectSession()`。本机和附近批次通过返回的会话句柄发布。桌面端在执行排队回调时同时核对客户端和句柄，核心在写入锁内再次核对句柄。独立使用时仍可通过原来的 PublishOwn 和 ReplaceNearby 入口发布。
- `Disconnect()` 同时撤销 SimConnect.User 和 SimConnect 两份数据，随后重新计算活动目标。同一对象若有仍有效的外部来源，则回退到该来源的观测，保留其时间戳及匹配证据。其他提供方可继续更新。断开不会延长外部记录的 6 秒有效期。
- 重连创建新句柄。旧句柄即使携带新时间戳也不能发布或撤销新会话。整批早于新连接的观测会被忽略，混合批次仅接受有效记录。关联外部对象的适配器仍需在重连时重新核实对象号。
- 仅在明确清空所有交通时调用 `TrafficPicture.Reset()`。该操作同时作废当前句柄，清除全部提供方、身份依据与历史。继续接收原生数据需重新绑定客户端。

四项回归直接核对 Read() 的实际结果，覆盖外部独立及共享目标和来源证据、重连更新、迟到批次与旧断开事件、显式全局重置。Windows 离线检查覆盖原有全局清空操作。实机仍需在真实 SimConnect 断连及自动重连期间，验证独立在线来源持续更新，并核查对象号复用和乱序回调。

## 离线验证与复现

[首轮运行](https://github.com/lzsg158/ATCX/actions/runs/49275897774) 在 86a27d3 完成 Release 构建，编译器 0 警告、0 错误，专项 18/18、全量 323/323，Windows WPF 两条检查通过。后续会话边界补测及最新提交结果见 [PR #13](https://github.com/lzsg158/ATCX/pull/13) 的 CI 记录。专项已计入全量。

| 测试文件 | 验证内容 |
|---|---|
| TrafficProTests.cs | 本机加两架 AI 与两架模拟多人、同名同位置、连续更新、撤回、延迟、恢复、跨源合并、主备失效、矛盾证据、会话重置、既有 CPA 和交接撤销 |
| TrafficProNativeTests.cs | 合成内存回调、多目标、错误批次、截断、非零本机 ID、模型缺失或错误标签，未加载真实 DLL |
| TrafficCoordinationTests.cs | 复用既有归属、同呼号交接与冲突预测回归 |
| ATCX.Desktop.Smoke/Program.cs | Windows 离线打开雷达前已有交通、证据更新、关窗重开、显式全局清空及原有双语航班控件流程 |

```sh
dotnet restore ATCX.sln -p:Configuration=Release
dotnet build ATCX.sln -c Release --no-restore
dotnet test tests/ATCX.Core.Tests -c Release --no-build --filter "FullyQualifiedName~TrafficPro|FullyQualifiedName~TrafficCoordinationTests"
dotnet test ATCX.sln -c Release --no-build
# Windows
dotnet run --project tests/ATCX.Desktop.Smoke -c Release
```

## 实机验收待办

- 在 MSFS 2020 和 2024 分别加载实际 SimConnect DLL，记录不同版本返回的请求号、批次边界、对象移除、本机排除、ATC ID 和模型字段。验证可选请求被拒、断连重连与大流量下 UI 延迟。
- 使用可独立核验的 AI 场景与多名参与者的在线会话建立来源对照，确认哪些目标实际可见、字段可读以及对象号的复用边界。共享目录参与者提供的是合作式观测，不代表完整公共玩家目录。没有证据时显示未确认。
- 验证同号对象在一次扫描间隔内消失并被复用的情况。若模拟器没有提供撤回或身份变化，单靠现有对象号无法证明是否为原飞机。
- 在已接入六席位的航班窗口用 CCA1234 / A320 / ZBAD 至 ZSJN 进行多席位、网络中断和恢复的实机回归。须用核验过的数据，离线用例不构成实机通过。

## SDK 核对

[按类型请求附近对象](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simconnect/api-reference/events-and-data/simconnect_requestdataonsimobjecttype/) · [批次字段定义](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simconnect/api-reference/structures-and-enumerations/simconnect_recv_simobject_data/) · [ATC 字段](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simvars/aircraft-simvars/aircraft-radio-navigation-variables/) · [多人模式变量范围](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simvars/simulation-variables/)
