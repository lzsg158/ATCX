# MSFS 2020 / 2024 只读能力边界 · #17

仅供桌面模拟。基础遥测沿用 SimConnect。GPS 和 TITLE 分别可选，失败不阻断飞行状态。GPS 只代表模拟器的活动计划状态、航点总数和下一点坐标/标识，不证明机载 FMC 使用该计划。机组手输与导入快照分别标注来源，不会升级为设备实读。

| 机型 | 已实现 | 合成验证 | 实机 | 未接入 |
|---|---|---|---|---|
| 默认或未知 | 通用遥测、可选 GPS 和标题 | 缺失、畸形、过期、歧义 | 两版本待验 | FMC、AIRAC、完整航段 |
| FBW A32NX | 同上，显式 FBW_A32NX 可选 FMGC 阶段提示 | 请求拒绝、范围检查、标题推断 | 两版本待验 | 机载周期、FMS 程序和限制 |
| Fenix A320 | 通用路径，FENIX 与标题匹配筛选 | 切换、重连、隔离 | 两版本待验 | 厂商 SDK、专有 FMC |
| PMDG | 通用路径，PMDG 与标题匹配筛选 | 优先级、迟到帧、隔离 | 两版本待验 | 厂商 SDK、专有 FMC |

ATCX_AIRCRAFT_FAMILY 为显式配置。标题是推断，不能证明机型、版本或接口可用。仅当配置与唯一标题候选一致时选用对应 RequiredFamilyId 的已注册适配器。无内建厂商 FMC 适配器。通用源不设该字段。协调器按优先级、同级机型匹配、时间和 ID 选择。FlightInputs 保持原有的模拟器优先、分歧时转人工报告策略。切换与断开清除绑定，重连要求新时间戳。读取器必须保留原始采样时间，不得给旧回调重新打时标。

核查入口

- [MSFS SimVars](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simvars/aircraft-simvars/aircraft-radio-navigation-variables/) 和 [SimConnect 类型](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simconnect/api-reference/structures-and-enumerations/simconnect_datatype/)
- [A32NX 开发者 API](https://docs.flybywiresim.com/aircraft/a32nx/a32nx-api/a32nx-systems-api/)。全局 LVar 可因缺失返回零，只用于诊断。
- [Fenix](https://fenixsim.com/) 与 [PMDG 文档](https://pmdg.com/documentation/)。本轮未取得经核实、具备使用授权的对应 FMC 读取契约。后续需核对具体版本、数据授权、断流语义和实机样本。
- [SimBrief OFP](https://forum.navigraph.com/t/fetching-a-users-latest-ofp-data/5297)。仅按用户点击发起，禁止定时轮询。
