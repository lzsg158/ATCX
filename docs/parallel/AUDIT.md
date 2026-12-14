# ATCX 并行开发前代码审查 · 2026-12-14

按 GitHub 分支头核对完整文件树、开放 PR、工作流、开发交接及构建日志。复用上次逐文件核验的 2d987a7 快照，重新同步其后 69 个提交涉及的 22 个文件，校验开发树 3972db89dca2fab43abf281cb51a95e511228a38。检查范围为源码、测试、配置、文档和打包路径。原生 DLL 仅校验对象，没有加载或确认分发权。静态审查不保证发现全部缺陷。

|开发前分支|提交|相对 main|文件|开放草稿|
|---|---|---:|---:|---|
|main|6b53e41|0|89|无|
|feature/national-airport-data-import|a8cd968|+10|89|[#1](https://github.com/lzsg158/ATCX/pull/1)|
|feature/flight-continuity|a1a0ae0|+87|114|[#2](https://github.com/lzsg158/ATCX/pull/2)|

#1 已包含在 #2 的历史中。两次单独合入会增加重复审查。main 与机场分支仍与[首轮审查](../FLIGHT-CONTINUITY.md)一致。当前主开发分支含 56 个产品 C# 文件和 27 个测试 C# 文件。[基线运行](https://github.com/lzsg158/ATCX/actions/runs/49220092207) 204 项通过，首次编译仍有 CS8602，位于 FlightPlanCompatibilityTests.cs 第 146 行。最终测试步骤的零警告不能覆盖首次编译结果。原有 .NET 工作流仅针对 main 的推送和目标为 main 的 PR。Windows 安装器未在这些草稿中运行。

## 按影响排列

|影响|位置和可复核的问题|分工与验证重点|
|---|---|---|
|高|AccConflictDetector.Detect、直线及转弯 CPA 使用英尺/分钟乘分钟后再次除 60，垂直变化缩小。按呼号跳过目标，重名可能漏警。MainWindow 将所有附近飞机标为 AI。|F 按单位和轨迹身份测试。未知来源保持未知。|
|高|AircraftAdapterCoordinator 在锁内启动读取，切换到另一机模适配器时仍共享 FlightSource.AircraftAdapter 的时间线。旧样本可能遮蔽有效备份。|C 隔离读取、切换及恢复。集成时让 A 识别同类来源变更。|
|高|FlightContinuityEngine 复飞重用原离场高度。等待期的下降帧仍可推进状态，无经确认恢复入口。|A 补充异常状态、计时和恢复守卫。|
|高|FlightPlanCompatibility 对 JSON 标识与结构化证据分别遍历并滤掉空标识。RouteIdentityCompatibility 对相同前缀不同长度不能报告确定差异。ProcedureCompatibility 的标签比对没有关联父计划周期。|B 统一诊断，保护不完整航段和冲突。|
|中|FlightWindow.LoadPlan 仅保留 NavigationEvidence，丢失结构化航路点。手填周期和缺点标志不能替代 FMC 读取。|D 保留计划，集成 B 的只读核对。无新增航图或程序数据。|
|中|旧交接与早期 README 已落后。已有本地 JSON/XML 导入和 8 MB 限制，已有连接监督、适配器注册、六席位配置。|复用既有模块。仅扩展最新计划、历史选择、编辑、隐私和恢复。|
|中|Windows 单次识别只使用固定用语，合成需等待完整音频，重复播报可能互相打断。|E 报告归一、置信度、话音取消隔离。真实服务延迟另验。|
|发布阻断|SimConnect.dll 的安装与许可、真实机模、在线多人来源、授权导航数据库和实际语音均没有完整运行证据。|保留草稿，分别进行 Windows、模拟器、账号、语音、四地区抽样。|

所有工作组从同一提交分出，各自编译及运行测试。集成前检查文件所有权、对应差异及 CI，不修改三个基线分支。仅使用用户提供的航班身份和可追溯数据。测试夹具用于验证代码路径，不能用于运行或机模认证。
