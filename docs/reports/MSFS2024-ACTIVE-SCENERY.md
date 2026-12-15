# MSFS 2024 当前地景诊断：PR #27 首阶段交付

**状态：可编译和离线测试的诊断读取器，未做 MSFS 2024 实机核验。** 这不是 Ground/Tower 自动管制接入，不启动 MSFS 2020 测试，也不证明第三方通用兼容。

## 操作

在 MSFS 2024 载入飞机，打开 ATCX → **连接 MSFS 2024** → 核对连续遥测 → 输入 ICAO（首测 ZBAD、ZSJN）→ **导出当前机场设施诊断**。每次点击从当前连接重新请求，不读取 CSV 或历史 JSON。导出 JSON 只有观测值，不能重新导入为活跃地景或恢复许可。诊断未绑定地景包名称/版本，不把哈希当作地景身份。

读取器经当前 SimConnect worker 注册机场定义，关联机场根记录与跑道、滑行道名称/路径/点、停机位、频率及可用的进场/离场/进近摘要。它检查请求 ID、来源世代、精确原生包长度、父记录、条数、索引和部分几何约束，并要求对应的结束包。没有成功获得成套设施时，返回 Incomplete、Unsupported、Timeout 或 SourceChanged；没有旧数据回退。有效快照保持 CapturedUnverified，不能用作发令依据。SDK 的跑道状态、程序腿、限制区域及等待点与许可跑道的关系不在本次已验证合同内。没有独立跑道占用、天气和交通证据。

SDK 依据：[设施定义](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simconnect/api-reference/facilities/simconnect_addtofacilitydefinition/)、[设施回包](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simconnect/api-reference/structures-and-enumerations/simconnect_recv_facility_data/)。原生字段按现行 SimConnect.h 的 DWORD 布局解析（网页的 IsListItem 类型与头文件不一致）；需在实际安装的官方 SDK 与客户端版本复核。以客户端版本和场景选择为人工证据，不能仅凭 DLL 加载或 API 返回成功通过实机。

## 验收卡（仅 MSFS 2024）

1. 固定联合提交、Traffic 提交、安装包 SHA-256、机模和 Windows/MSFS 版本。记录默认地景与第三方地景各自名称、版本、优先级；对 ZBAD、ZSJN 分别导出并截图核对跑道、滑行线、等待点和停机位。切换同一机场的地景后重新查询；没有实际比对的地景保持未验证。
2. 当前无适用的已批准 Ground/Tower 地景合同。下一步在独立联合分支接入，关闭地图的历史审核包回退，跑道授权继续要求现有 Core 验证及独立证据；不得放宽许可。旧 CSV 保留在历史目录/隔离训练功能，禁止覆盖、拼接或回退到当前设施。
3. 用 CCA1234 / A320 / ZBAD→ZSJN 做真实全航程。逐段记录 UTC、席位、许可签发/复诵/执行、飞行阶段和证据：放行→推出→滑出→等待→起飞→离场/爬升→ACC/巡航→下降→进近→着陆→脱离→滑入/停稳；复飞、语音断开、交通/导航降级和地景切换另建故障跑次。
4. 对正常跑次，漏发指令、静默卡住、错误机场/跑道、过期许可复活或依赖教员补发均不能判定自动门到门通过。单独记录合成回放、Windows 离线结果及游戏内结果；本阶段没有可下载的正式签名测试包。
