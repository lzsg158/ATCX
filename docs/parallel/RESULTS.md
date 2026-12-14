# ATCX 六组交付与集成验收 · 2026-12-14

本轮基于 [a1a0ae0](https://github.com/lzsg158/ATCX/commit/a1a0ae0f9551604a8e188c68a00fa8547c7e273c)。见[审查记录](AUDIT.md)及[集成增量](https://github.com/lzsg158/ATCX/compare/a1a0ae0...parallel/i-integration)。原有三条分支和两个开放草稿保留。不要将七个草稿分别合入 main。各组使用独立工作树与分支，只有集成分支包含跨模块连接。现有 .NET 工作流需要以 main 为目标的 PR，因此全部保持草稿，只用于运行 CI 和供审查。

|组别及接口说明|分支与 PR|代码提交|独立 CI|相对基线新增|
|---|---|---|---|---|
|[A · 管制状态、等待与恢复](A.md)|[parallel/a-continuity #3](https://github.com/lzsg158/ATCX/pull/3)|[87d88dc](https://github.com/lzsg158/ATCX/commit/87d88dcb4f0cff9f85798e9c08499eb90c99dd40)|[214/214](https://github.com/lzsg158/ATCX/actions/runs/49225021428)|10|
|[B · 航路身份与程序诊断](B.md)|[parallel/b-navigation #4](https://github.com/lzsg158/ATCX/pull/4)|[5e3e358](https://github.com/lzsg158/ATCX/commit/5e3e358adfa283764b730ccbf794478b2d0f982c)|[218/218](https://github.com/lzsg158/ATCX/actions/runs/49225152458)|14|
|[C · 机模数据源与故障恢复](C.md)|[parallel/c-aircraft #7](https://github.com/lzsg158/ATCX/pull/7)|[10b8da1](https://github.com/lzsg158/ATCX/commit/10b8da1f0df75ca8d1629103558aab611a4f8851)|[212/212](https://github.com/lzsg158/ATCX/actions/runs/49225304049)|8|
|[D · SimBrief 与航路管理](D.md)|[parallel/d-plans #8](https://github.com/lzsg158/ATCX/pull/8)|[5af8f65](https://github.com/lzsg158/ATCX/commit/5af8f65cfabea81e70af4c005738a9584c3e19f4)|[218/218](https://github.com/lzsg158/ATCX/actions/runs/49225337282)|14|
|[E · 双语识别与席位语音](E.md)|[parallel/e-speech #5](https://github.com/lzsg158/ATCX/pull/5)|[6221eef](https://github.com/lzsg158/ATCX/commit/6221eef045c03c7f59bf314fc8d411b10b211c2e)|[228/228](https://github.com/lzsg158/ATCX/actions/runs/49225196399)|24|
|[F · 交通来源与席位协同](F.md)|[parallel/f-traffic #6](https://github.com/lzsg158/ATCX/pull/6)|[30883ce](https://github.com/lzsg158/ATCX/commit/30883ce3ed7407a2482aacc5f7c65152f4ab083f)|[211/211](https://github.com/lzsg158/ATCX/actions/runs/49225229540)|7|

每行均为基线 204 项加上本组变更，不能直接相加。A、C、D、E、F 的独立构建各继承基线的同一处 CS8602 警告，B 修复该警告。六组共新增 77 项，集成另增 9 项。[六组集成 ae12306](https://github.com/lzsg158/ATCX/actions/runs/49225726237) 通过 290/290。[含桌面测试的 5fc341d](https://github.com/lzsg158/ATCX/actions/runs/49225837222) 再次通过 290/290，Release 编译 0 警告、0 错误。未禁用或跳过测试。

[Windows 独立作业](https://github.com/lzsg158/ATCX/actions/runs/49225837337) 在 windows-latest 上通过 WPF 控件事件测试，覆盖编辑器初始绑定、雷达实例化、CCA1234 中文推出与起飞、结束再确认恢复、切英文、等待与退出、下降、进近、落地、停稳以及禁止恢复已到位航班。此项在 xUnit 之外。没有连接 MSFS、加载真实机模、打开声音设备或请求外部服务。Actions 日志另有 v4 动作的 Node 运行时弃用提示，与 C# 编译结果分开。

## 统一航班验收

航班身份为北京大兴 ZBAD 至济南遥墙 ZSJN、CCA1234、A320。训练数据不代表真实航迹、航图、程序、飞行性能或官方周期。新旧标签只用于覆盖输入差异。没有用虚构的机模接口代替 SDK，也没有通过机型字符串认定实际兼容。

|自动化输入|计划与机载标签|检查结果|
|---|---|---|
|通用遥测与独立备用输入|2610 / 2610|通过，标签一致|
|仅通用遥测|2001 / 2001|通过，标签一致|
|通用遥测与独立备用输入|2001 / 2001|通过，标签一致|
|仅通用遥测|2610 / 2610|通过，标签一致|
|仅通用遥测，无计划|无 / 无|通过，无导航证据仍能通话|
|通用遥测与独立备用输入|2610 / 2001|通过，冲突降级与单源恢复|
|通用遥测与独立备用输入|2001 / 2610|通过，冲突降级、双源失效与恢复|

上述 7 组新回放均检查全部 12 个阶段与 6 个席位。每组执行爬升期间撤销主源、撤销机模源、恢复遥测、等待中断流、定时联系、恢复会话、下降、复飞再进近与停稳。另两项跨模块测试检查瞬时重连不得混用样本及快照有效期。C 组独立测试验证读取器异常后重新订阅。原有 9 组 CCA1234 回放保留。模拟器实际新旧机模与新旧导航数据库交叉组合全部待实飞，不应将以上能力组合转写成真实机模版本。

## 桌面入口与接口

1. 打开「双语训练通话」。在「SimBrief / 航路」按 Pilot ID 或用户名主动请求最新计划，或输入受支持的已知 Static ID。无需密码。支持本地 JSON/XML、手动编辑、明确保存及按时间选择历史快照。没有云端历史枚举。快照为本地明文，在公共电脑上可不保存。
2. 编辑机场或航路后，旧坐标与周期作废。选择计划并开始航班后，可用「核对机载快照」导入 ATCX 自有的 JSON 对比文件。它不是厂商 FMC 原生格式，不能把同一 OFP 的复制品当作独立证据。结构见 [NavigationSnapshot.cs](../../src/ATCX.Core/Continuity/NavigationSnapshot.cs)。Flight 需含完全相同的 Origin、Destination、Callsign、Aircraft。CapturedUtc 为带时区的采样时间，训练窗口有效期 15 分钟。Cycle、AircraftFixes、PlannedProcedures 和 AircraftProcedures 按实际可用证据填写，缺失时省略。航点为 Ident、Latitude、Longitude 和可选 Region、FacilityType。程序采用 Kind（Sid、Star、Approach）、ProcedureIdent、Runway、NavigationCycle、TransitionFixes。更换计划、结束航班或超时会撤销核对。冲突或手动勾选缺点时暂停依赖程序的推断。
3. 可说「进入等待」「退出等待」「无法执行」「恢复正常」或对应英文。语音识别使用固定词表，文字通道保留。未到位时点「结束训练」再「确认恢复」可在同一窗口恢复匹配航班阶段。旧遥测、许可和机载核对不会作为恢复证据。关闭窗口后不保留阶段。
4. C 组的 SourceRevision 变化会清掉 A 组尚未确认的帧。按 C 组说明显式启用的 FBW 阶段提示仅显示在主窗口。需要独立来源证明才能把附近目标归入 AI 或多人。未连接真实联机服务，不能凭呼号猜测。
5. 训练中只预告手填高度目标与报告请求。没有实测跑道使用、地面路线、垂直限制、跨区管制授权或实际频率，不能将指令用于真实航空。无已验证来源时不签发许可。

## 发布前仍需验证

- Windows x64 干净环境的安装与 DLL 授权、真实 MSFS 2024 连接、丢包和退出后重连。记录版本、机模构建、数据库实际周期、单源失效时间和双语通话间隔。按真实版本分别验证新新、旧旧、新旧、旧新，以及导航缺失、单源失效、接口重连。每组都要完整飞行并保留失败记录。
- 默认、FBW、Fenix、PMDG 分产品版本验证。后两者目前只有通用遥测，未读取专用 FMC。SID、STAR 和进近仅核对标签及已有证据，不验证整套航段或限制。
- 实际 SimBrief 账号、麦克风语言包、真实豆包播放、延迟与打断、开放式 AI 对话、多人目标证据、四地区机场覆盖仍待验证或开发。所有自动化均不代表放行、起飞或落地许可可用。

## 文件清单

### A 组

- [docs/parallel/A.md](../../docs/parallel/A.md)
- [src/ATCX.Core/Continuity/FlightCheckpoint.cs](../../src/ATCX.Core/Continuity/FlightCheckpoint.cs)
- [src/ATCX.Core/Continuity/FlightContinuityEngine.cs](../../src/ATCX.Core/Continuity/FlightContinuityEngine.cs)
- [src/ATCX.Core/Continuity/FlightDialogue.cs](../../src/ATCX.Core/Continuity/FlightDialogue.cs)
- [tests/ATCX.Core.Tests/FlightRecoveryTests.cs](../../tests/ATCX.Core.Tests/FlightRecoveryTests.cs)

### B 组

- [docs/parallel/B.md](../../docs/parallel/B.md)
- [src/ATCX.Core/Continuity/FlightPlanCompatibility.cs](../../src/ATCX.Core/Continuity/FlightPlanCompatibility.cs)
- [src/ATCX.Core/Continuity/NavigationFixIdentity.cs](../../src/ATCX.Core/Continuity/NavigationFixIdentity.cs)
- [src/ATCX.Core/Continuity/NavigationReview.cs](../../src/ATCX.Core/Continuity/NavigationReview.cs)
- [src/ATCX.Core/Continuity/ProcedureCompatibility.cs](../../src/ATCX.Core/Continuity/ProcedureCompatibility.cs)
- [src/ATCX.Core/Continuity/RouteCompatibility.cs](../../src/ATCX.Core/Continuity/RouteCompatibility.cs)
- [src/ATCX.Core/Continuity/RouteIdentityCompatibility.cs](../../src/ATCX.Core/Continuity/RouteIdentityCompatibility.cs)
- [tests/ATCX.Core.Tests/FlightPlanCompatibilityTests.cs](../../tests/ATCX.Core.Tests/FlightPlanCompatibilityTests.cs)
- [tests/ATCX.Core.Tests/NavigationReviewTests.cs](../../tests/ATCX.Core.Tests/NavigationReviewTests.cs)

### C 组

- [docs/parallel/C.md](../../docs/parallel/C.md)
- [src/ATCX.Core/Continuity/AircraftAdapterCoordinator.cs](../../src/ATCX.Core/Continuity/AircraftAdapterCoordinator.cs)
- [src/ATCX.Core/Continuity/FlightInputs.cs](../../src/ATCX.Core/Continuity/FlightInputs.cs)
- [src/ATCX.SimConnect.Windows/SimConnectNativeClient.cs](../../src/ATCX.SimConnect.Windows/SimConnectNativeClient.cs)
- [tests/ATCX.Core.Tests/ModelReadOnlyTests.cs](../../tests/ATCX.Core.Tests/ModelReadOnlyTests.cs)

### D 组

- [docs/parallel/D.md](../../docs/parallel/D.md)
- [src/ATCX.Core/Plans/PlanDraft.cs](../../src/ATCX.Core/Plans/PlanDraft.cs)
- [src/ATCX.Core/Plans/PlanHistory.cs](../../src/ATCX.Core/Plans/PlanHistory.cs)
- [src/ATCX.Core/Plans/SimBriefReader.cs](../../src/ATCX.Core/Plans/SimBriefReader.cs)
- [src/ATCX.Desktop/FlightWindow.Plans.cs](../../src/ATCX.Desktop/FlightWindow.Plans.cs)
- [src/ATCX.Desktop/FlightWindow.xaml](../../src/ATCX.Desktop/FlightWindow.xaml)
- [src/ATCX.Desktop/FlightWindow.xaml.cs](../../src/ATCX.Desktop/FlightWindow.xaml.cs)
- [src/ATCX.Desktop/PlanWindow.xaml](../../src/ATCX.Desktop/PlanWindow.xaml)
- [src/ATCX.Desktop/PlanWindow.xaml.cs](../../src/ATCX.Desktop/PlanWindow.xaml.cs)
- [tests/ATCX.Core.Tests/PlanManagementTests.cs](../../tests/ATCX.Core.Tests/PlanManagementTests.cs)

### E 组

- [docs/parallel/E.md](../../docs/parallel/E.md)
- [src/ATCX.Core/Continuity/PilotSpeech.cs](../../src/ATCX.Core/Continuity/PilotSpeech.cs)
- [src/ATCX.Speech/Audio/FlightVoice.cs](../../src/ATCX.Speech/Audio/FlightVoice.cs)
- [tests/ATCX.Core.Tests/FlightVoiceChannelTests.cs](../../tests/ATCX.Core.Tests/FlightVoiceChannelTests.cs)
- [tests/ATCX.Core.Tests/PilotSpeechTests.cs](../../tests/ATCX.Core.Tests/PilotSpeechTests.cs)

### F 组

- [docs/parallel/F.md](../../docs/parallel/F.md)
- [src/ATCX.Core/Acc/AccAutomationEngine.cs](../../src/ATCX.Core/Acc/AccAutomationEngine.cs)
- [src/ATCX.Core/Acc/AccConflictDetector.cs](../../src/ATCX.Core/Acc/AccConflictDetector.cs)
- [src/ATCX.Core/Acc/AccConflictLifecycleTracker.cs](../../src/ATCX.Core/Acc/AccConflictLifecycleTracker.cs)
- [src/ATCX.Core/Acc/AccHandoffCoordinator.cs](../../src/ATCX.Core/Acc/AccHandoffCoordinator.cs)
- [src/ATCX.Core/Acc/AccModels.cs](../../src/ATCX.Core/Acc/AccModels.cs)
- [src/ATCX.Core/Acc/AccRadarAutomationMonitor.cs](../../src/ATCX.Core/Acc/AccRadarAutomationMonitor.cs)
- [src/ATCX.Core/Acc/AccRadarTrack.cs](../../src/ATCX.Core/Acc/AccRadarTrack.cs)
- [src/ATCX.Core/Acc/TrafficAttribution.cs](../../src/ATCX.Core/Acc/TrafficAttribution.cs)
- [src/ATCX.Desktop/MainWindow.xaml.cs](../../src/ATCX.Desktop/MainWindow.xaml.cs)
- [src/ATCX.Desktop/RadarWindow.xaml](../../src/ATCX.Desktop/RadarWindow.xaml)
- [src/ATCX.Desktop/RadarWindow.xaml.cs](../../src/ATCX.Desktop/RadarWindow.xaml.cs)
- [tests/ATCX.Core.Tests/TrafficCoordinationTests.cs](../../tests/ATCX.Core.Tests/TrafficCoordinationTests.cs)

### 集成与报告

- [.github/workflows/desktop-smoke.yml](../../.github/workflows/desktop-smoke.yml)
- [DEVELOPMENT_STATUS.md](../../DEVELOPMENT_STATUS.md)
- [README.md](../../README.md)
- [docs/CCA1234-ACCEPTANCE.md](../../docs/CCA1234-ACCEPTANCE.md)
- [docs/ROUTE-COMPATIBILITY.md](../../docs/ROUTE-COMPATIBILITY.md)
- [docs/parallel/AUDIT.md](../../docs/parallel/AUDIT.md)
- [docs/parallel/RESULTS.md](../../docs/parallel/RESULTS.md)
- [src/ATCX.Core/Continuity/NavigationSnapshot.cs](../../src/ATCX.Core/Continuity/NavigationSnapshot.cs)
- [src/ATCX.Desktop/FlightWindow.Review.cs](../../src/ATCX.Desktop/FlightWindow.Review.cs)
- [tests/ATCX.Core.Tests/ParallelFlightTests.cs](../../tests/ATCX.Core.Tests/ParallelFlightTests.cs)
- [tests/ATCX.Desktop.Smoke/ATCX.Desktop.Smoke.csproj](../../tests/ATCX.Desktop.Smoke/ATCX.Desktop.Smoke.csproj)
- [tests/ATCX.Desktop.Smoke/Program.cs](../../tests/ATCX.Desktop.Smoke/Program.cs)

集成另调整 A 组 FlightContinuityEngine.cs、FlightDialogue.cs，D 组 FlightWindow.xaml、FlightWindow.xaml.cs 和 F 组 MainWindow.xaml.cs，接入变更世代、确认恢复、语音归一、快照诊断及 FBW 显示。上述各组清单已经列出这些路径。

## 并行期间的外部变更

复查时 feature/flight-continuity 已推进到 [82b21ee](https://github.com/lzsg158/ATCX/commit/82b21eedb3c6f449d89f88620bce3415ee115777)。逐行比较确认它只调整 JSON 测试的两处空值标注，[该提交的 204 项测试](https://github.com/lzsg158/ATCX/actions/runs/49225205306) 通过，但日志仍含 XML 用例第 146 行的 CS8602。集成分支保留该提交，并同时保留 B 组对 XML 用例的修复。原开发分支由其维护者继续管理。
