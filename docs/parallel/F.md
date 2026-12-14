# F · 交通来源、冲突与席位移交

基线 a1a0ae0。原桌面端把所有 SimConnect 附近飞机标为 AI，冲突预测跳过同呼号目标，雷达连线与移交也只靠呼号。直飞和转弯预测将垂直速度（英尺/分钟）乘分钟后又除以 60，会严重低估垂直变化。

## 交付与接口

- 主机把附近目标传给 FromNearbyAircraft。雷达首先显示来源未确认的 SIM-对象号，仍参加训练冲突预测。具备独立证据的只读适配器可从 WPF UI 线程调用 RadarWindow.UpdateTrafficEvidence，提交完整 TrafficEvidence 列表，掉线时传空列表。必须提供相同航迹 ID、呼号、提供方、分类与 UTC 时间。来源冲突、证据缺失或超过 6 秒均回到未确认。只根据呼号不可识别玩家。
- 以稳定 TrackId 跟踪冲突、雷达连线和席位移交。同号移交须指定 #航迹ID，例如 #SIM-1。失去扇区归属或目标离开后撤销旧工作流。使用未携带 ID 的旧接口仍回退到呼号。移交均为本地训练记录。
- 修复直线和转弯最近接近点的垂直距离计算，检测与预测共用结果。当前已接近、预计拉开的目标仍提供信息提示。距离与时间阈值为训练参数。
- 测试 TrafficCoordinationTests 共 7 个用例，覆盖两类来源、坏证据、陈旧与重复目标、冲突身份、移交选择、直飞及转弯。独立工作区无 .NET SDK，构建与 xUnit 以 GitHub Actions 记录为准。未连接真实联机网络、未加载模拟器或测试 WPF 运行；没有可核实的外部玩家来源时无法自动鉴别，未验证跨服务同一实体关联。

## 文件

- src/ATCX.Core/Acc 下 AccAutomationEngine.cs、AccConflictDetector.cs、AccConflictLifecycleTracker.cs、AccHandoffCoordinator.cs、AccModels.cs、AccRadarAutomationMonitor.cs、AccRadarTrack.cs、TrafficAttribution.cs。
- src/ATCX.Desktop 下 MainWindow.xaml.cs、RadarWindow.xaml、RadarWindow.xaml.cs。
- tests/ATCX.Core.Tests/TrafficCoordinationTests.cs 和本报告。
