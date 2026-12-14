# ATCX 接管审查与实施计划 · 2026-12-14

## 阶段 0 · 基线与验证

检查私有仓库的两个分支。main 为 6b53e41，feature/national-airport-data-import 为 a8cd968，后者领先 10 次提交、落后 0。两棵树各 89 个文件，85 个内容相同。PR #1 仍开放。差异限于 NATIONAL-COVERAGE-PLAN.md、MainWindow.xaml、其后台和 RadarWindow.xaml.cs。保留开发分支全部工作，从 a8cd968 单独开发，草稿 PR 指向 main 以运行现有 CI。审查时应先扣除 #1 的差异，避免重复合入。

逐文件校验 Git 对象，检查 45 个产品 C# 文件、17 个测试文件的模块与调用关系、项目引用、XAML、打包脚本、工作流和文档，重点追踪从输入到输出及断流路径。开发树 Git tree 为 8049c613b7eb26b0d71bfeb17cccbee56f353fc2。XAML 与项目文件 XML 解析通过。二进制仅核对对象与 PE x64 格式，未运行，来源授权与版本待核实。已核对 [main 日志](https://github.com/lzsg158/ATCX/actions/runs/49111160120) 和 [开发分支日志](https://github.com/lzsg158/ATCX/actions/runs/49146102730)，两次历史构建均通过 112/112。此次环境为 Linux，无本地 .NET SDK、Windows 或 MSFS，后续编译与 xUnit 以 Actions 日志为准。

## 发现与优先级

|优先级|模块和证据|影响与处理|
|---|---|---|
|P0|SimConnectNativeClient.RegisterTelemetry / RegisterTrafficDefinition 数值类型传 0，回调按 double 读。参见 [SDK 枚举](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simconnect/api-reference/structures-and-enumerations/simconnect_datatype/)。交通请求与本机同一异常出口，COM 与飞行数据同一定义，缺地面状态。|改用显式 FLOAT64，拆开可选请求，隔离故障，验证过期、恢复、无 COM、无交通。|
|P0|AtcEngine.Process 为无状态问答，SafetyGate 阻断资料不足的许可，英文回复可能嵌入中文原因。MainWindow 未调用管制会话。|保留许可边界，增加独立航班生命周期与定时联系。缺资料仍提供双语状态或报告请求。|
|P0|未发现 SimBrief、FMS 或 AIRAC 同步链路。DomesticAirportDirectory 有 ZBAD，无 ZSJN。最近邻网络不保证两场直连。|起讫点采用用户提供的标识，不能用猜测的坐标或程序补齐。独立校验计划和机载数据，旧版、冲突、缺点或失联可用飞行员报告及通用遥测继续训练。|
|P1|OurAirportsCsvImporter 把缺坐标转换为零。导入与建图同步执行，UI 可能阻塞。训练网格在地区包围框重叠时有歧义。|丢弃坏坐标，后台构建后整体替换。模拟频率、航路、扇区显示训练标识，禁止用于实际调频。后续专项处理重叠与大数据性能。|
|P1|ACC 已实现投影、航迹、冲突预测与生命周期、人工移交及本机偏航监控。冲突按呼号，可能重名。无独立联机交通源。|保留现状，后续改用稳定目标 ID，测试丢失、同号、多源重复。禁止把无目标等同跑道空闲。|
|P1|CallsignEngine、RadioTuningService 与机型配置已有测试。通用无线电接口未在桌面完成写入联调。|只读，机型未知时不写电台。|
|P1|Speech 有豆包合成、席位配置与试听，Audio.Windows 有播放实现。无实时收话，合成需等完整音频。|接入逐轮双语收发、超时与文字降级，保留六席位各语言独立音色，禁止自动替代。|
|P1|安装器仅打包 publish，SimConnect 项目有条件引用本机 SDK，不能从 CI 成功推断新机可加载 DLL。README 与部分早期文档滞后。|先核实分发权，再检查干净 Windows 主机安装、连接及恢复。|

## 交付顺序和验收门槛

1. Core 单元测试覆盖多源新鲜度、时序、断流恢复、计划匹配、机型无关回退、阶段守卫、重复报告、复飞和中英提示。各航班独立实例，数据故障不得产生许可。
2. 主机将遥测与非关键源解耦。测试数值映射、坏帧、缺值；WPF 接入会话、后台导入及定时联系。模拟器断开时保留人工报告。
3. 实时双语交互，独立测试输入意图、席位音色、合成失败与取消。话音可选，文字始终先显示。禁止将自动化测试话音发给外部服务。
4. 以用户指定的北京大兴 ZBAD → 济南遥墙 ZSJN、CCA1234、A320 做整航班合成回放。检查推出、滑出、起飞、爬升、巡航、下降、进近、着陆、脱离、滑入、到位的顺序与席位。分别注入新旧周期相同、不同、均旧、无计划、坏数据、单源超时、全部失联和恢复。核实无静默卡死、无跳阶段、无过期许可。每阶段记录提交和 CI。
5. Windows x64 + MSFS 2024 实飞另验。至少记录模拟器版本、机模及版本、实际周期、飞行计划来源、各阶段 UTC 和通信日志、麦克风识别与播放时延、停止单源后的恢复、重连、复飞和到位。四地区分别进行机场与语言覆盖抽样，扩展其他机模和 2020 回归。未经验证的跑道、程序、扇区、频率和高度限制不可用于实际运行。真实程序支持、第三方机模专用读取和多人接入须另行核实接口和数据授权。

本计划只涉及模拟训练。测试用频率、航路、扇区、虚拟高度和距离均为训练数据。地面报告不证明跑道可用，航班进度不代表合规许可。未经检查不合并。

## 阶段 10 · 本地飞行计划格式兼容（2026-12-14）

新增 `FlightPlanCompatibility`，本地导入 SimBrief OFP JSON/XML，不访问 SimBrief 网络服务。解析起讫机场 ICAO 标签、Params AIRAC、呼号、机型和航路点标识。JSON 兼容常见 JSON v2 `params.airac`、`navlog: []` 以及旧式大小写/包装字段；XML 兼容 `<OFP>`、`<params>`、`<origin>`、`<destination>`、`<navlog><fix>` 结构。WPF 导入选择器支持 .json 与 .xml。

解析失败、navlog 缺失/为空、计划字段不全、超过 8 MB 或含危险 DTD 的 XML 均不会终止飞行训练会话。解析器只提供元数据证据；不使用计划中的航路、跑道、SID/STAR、频率或高度约束作为许可来源。周期相同仅代表标签相同，不代表数据内容或程序有效。

格式依据：
- [SimBrief OFP](https://simbrief.mrlm.net/docs/ofp/) 描述 JSON v2 的 Params/AIRAC、Origin、Destination、NavLog 结构及 JSON/XML 差异。
- [Navigraph：Fetching OFP Data](https://developers.navigraph.com/docs/simbrief/fetching-ofp-data) 说明 SimBrief fetcher 可返回 XML 或 JSON，并建议使用 JSON v2。当前 ATCX 不调用该 fetcher；只由用户手动选择本地文件。

自动化验证：CI run 49196951450（165/165，0 warning、0 error）覆盖首次 JSON/XML 解析实现；增加输入大小上限后，需以最终提交对应 CI 复核。Windows 文件选择、真实 SimBrief 文件样本及 MSFS 实机仍待验证。

## 阶段 11 · 机模适配器注册与故障切换（2026-12-14）

新增 `IAircraftTelemetryAdapter` 和 `AircraftAdapterCoordinator`。多个机模/FMS 适配器可并发提供标准化 FlightSample，按优先级和数据新鲜度选择活动源。样本过期、流结束或适配器抛出异常时，协调器自动选用下一个健康来源；全部不可用时清除备用来源，使 FlightInputs/FlightContinuityEngine 退回其他遥测或机组报告。健康状态暴露适配器 ID、显示名、优先级、运行状态、最后样本时间和最近错误。

桌面 FlightWindow 增加航班开始前的 `RegisterAircraftAdapter`，航班开始时启动协调器，结束/关闭时取消并等待后台读取器退出。适配器是只读数据接口，必须将各机型数据统一为英尺、英尺/分钟、节和带时区时间戳；本阶段不写入 FMS，不向模拟器发送控制事件，不产生运行许可。

测试覆盖优先级选择、主适配器故障切换、样本过期、无效帧、重复 ID、重复启动和 Dispose 清理。最终 CI run 49213023596：172/172 通过，0 warnings、0 errors。

边界：接口虽已可供宿主注册，但目前没有具体 PMDG/Fenix/FBW 等供应商实现，也没有自动机模探测或 MSFS 实机字段映射验收。SimConnect 官方建议 out-of-process，并指出 API 非线程安全；ATCX 保持原生调用单 worker 串行。多人模式用户机体读取使用 `SIMCONNECT_OBJECT_ID_USER`，不能依赖动态对象 ID。

## 阶段 12A · 多源遥测时间线连续性（2026-12-14）

审查发现状态机使用单一全局样本时间水位线。不同遥测源的刷新时间线不完全同步时，备用机模首帧可能比失效来源的最后一帧更早，因而被错误拒绝，造成自动阶段推进停滞。

现已在来源切换或遥测缺失时重置来源专属样本水位线和候选证据，同时保留当前阶段进入时间约束。新增回归测试验证备用源可以使用自己的时间线，但不能把旧来源的确认次数累加到新来源。CI run 49213984863：173/173 tests passed，0 warnings、0 errors。

适配器时间戳必须使用可比较的 UTC/offset-aware 时间；本地墙上时间或错误时钟必须在适配器层转换/校验。
