# C 组 · 机模只读适配与恢复

## 审查和修改

基线 a1a0ae0。原协调器在调用线程启动第三方读取器，异常结束后没有重新订阅。优先来源断开时，若备用样本较早，可能出现已选中备用源但仍向管制引擎返回原样本的情况。公共 SimConnect 客户端在必需遥测注册前就把连接标为成功。

| 修改文件 | 行为与接口 |
|---|---|
| src/ATCX.Core/Continuity/AircraftAdapterCoordinator.cs | 保留 IAircraftTelemetryAdapter。每路独立启动，流结束或失败后默认等待 5 秒再订阅，可由 retryInterval 调整。只在收到新的有效样本后恢复优先来源。Health 保留最近采样时间和错误类型。 |
| src/ATCX.Core/Continuity/FlightInputs.cs | 切换适配器、同一适配器重连时替换整条样本时间线。FlightObservation.SourceRevision 表示备用流世代，阶段判断应在变更时清空尚未确认的证据和上一帧时间。 |
| src/ATCX.SimConnect.Windows/SimConnectNativeClient.cs | 必需注册成功后再置为已连接。显式选择 FBW 时独立请求 FMGC 阶段提示，记录于 SimConnectTelemetrySnapshot.FbwPhaseHint，过期或异常则为空。 |
| tests/ATCX.Core.Tests/ModelReadOnlyTests.cs | 5 组机模选项注册及帧解码、FBW 拒绝请求、备用时间线和重连、阻塞隔离及并发停止，共 8 个自动化用例。 |
| docs/parallel/C.md | 本文。 |

## 机模边界

启动客户端前可设置环境变量 ATCX_AIRCRAFT_FAMILY。默认及未知值只请求已有通用数据。切换机型时须核对配置并重启客户端。没有根据 A320 字样猜测供应商。

| 选项 | 只读范围及核对依据 |
|---|---|
| DEFAULT | [MSFS 2024 SimConnect 用户飞机读取](https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/api-reference/events-and-data/simconnect_requestdataonsimobject/)。仍需实机逐项核对单位和采样时序。 |
| FBW_A32NX | [A32NX 开发文档](https://docs.flybywiresim.com/aircraft/a32nx/a32nx-api/a32nx-systems-api/) 的 A32NX_FMGC_FLIGHT_PHASE 字段和 [SimConnect L 变量读取方式](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simconnect/api-reference/events-and-data/simconnect_addtodatadefinition/)。只接收 0 至 7 的整数。全局变量可能未初始化或来自其他实例，零值尤其不能证明处于飞行前状态。提示只供诊断，不能驱动阶段、许可、机型识别或导航验证。 |
| FENIX | [Fenix 公开硬件绑定资料](https://support.fenixsim.com/hc/en-us/articles/12466468901135-Example-of-How-to-Bind-Switches-Knobs-and-Buttons-on-FenixSim-Aircraft-to-External-Hardware) 描述驾驶舱控件。本轮没有核实可用的专用航路接口，仅使用通用遥测。 |
| PMDG | [PMDG 公共手册目录](https://pmdg.com/documentation/) 未提供本次能核实的特定产品版本 FMC 结构映射。只用通用遥测，后续需对应版本 SDK 和分发条件核对。 |

## 验收限制

每个机模选项分别以注入的原生接口替身测试注册边界，未加载原生 DLL，未运行 MSFS。上述选项均未读取专用 AIRAC 或完整机载航路。测试用合成帧不代表机模实测结果。CI 记录由集成报告汇总。

读取器必须能在异常或流结束后再次调用 ReadAsync，且应响应取消。关闭时立即撤销选中样本，最多等待 500 毫秒让后台读取器自行退出。拒绝响应取消的第三方代码可能继续占用资源，无法从托管层强制终止，但不会再向会话发布数据。实机仍须验证外部 SDK 阻塞、重启、断流、恢复以及长航班资源释放。
