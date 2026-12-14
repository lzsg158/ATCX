# ATCX 开发交接

用户只有安卓手机，优先直接在本私有仓库开发、提交并检查 CI，不要求用户手工复制代码。原仓库 FLIGHT-ATC、YUNJI-ATC-NEW 不修改。

## 固定需求
- MSFS 2024 优先，兼容 2020；仅模拟飞行。
- 专业中国民航管制风格，普通话与国际航空英语，AI 实时语音。
- 豆包 Seed-TTS 2.0，新 API Key；密钥仅运行时环境变量，不提交。
- 六个席位独立选择中英文音色，无默认、无自动回退。
- 深色航空控制台 UI，AI 交通和联机交通；联机先只读。

## 当前状态
- .NET 8 Core、Speech、Windows Audio、WPF Desktop、单元测试及 CI。
- Core 为初步意图解析与训练提示，不是完整管制引擎。
- 音色选择、搜索、保存、试听代码已提交；真实豆包协议、全量音色列表、Windows 播放未验证。
- vendor/SimConnect/SimConnect.dll 从 FLIGHT-ATC 的 v2-final-windows-prep 分支原样导入，Git blob 376a3550d1ce46cdafa6a5fe3007d849ea99e3e8。版本、架构、来源许可尚未确认；用户要求 2024 官方 SDK。
- 上次确认通过的 CI: 49063670103；后续提交需要重新检查。

## 接手步骤
1. 阅读最新 main、提交和 Actions，先修复失败构建。
2. 验证 DLL 版本及许可，优先使用 MSFS 2024 官方 SimConnect。
3. 开发模拟器连接、遥测、COM1/COM2、AI 交通及断线重连；测试后再报告完成。
4. 核对官方豆包协议，完成试听联调与音色目录。
5. 逐步完善模拟管制核心、实时通话和主界面。
每轮更新此文档，区分已提交、CI 通过、实机验证与待办。不要声称未验证的功能已经可用。


## 商业模式决策（用户明确确认）
- 产品只提供一个正式版（统一完整版本），不设免费版、免费档、功能分级版或免费/专业两档。
- 正式版的销售方式、价格、订阅周期和支付渠道尚未决定；不得自行假设为月卡/年卡或承诺具体价格。
- 当前没有服务器，开发阶段可用本地开发配置和模拟账号验证界面；不得把模拟登录说成真实线上账号系统。
- 正式运营前再建设云端认证、授权校验、订单/支付、账号安全和服务端密钥管理。
- UI、文档、会员逻辑均按“单一正式版”设计，不显示免费版入口或免费/付费对比。


## 测试记录（2026-12-13）
- GitHub Actions run 49068466761，提交 43b2026e956cb925a083162306241cdc23338387：Restore、Release Build、Test 全部成功；0 warnings、0 errors；13/13 xUnit tests passed。
- 测试覆盖：双语基础意图解析、在线只读模式不授予放行、遥测缺失时拒绝执行、六席位音色独立选择/无默认回退、本地音色配置读写、音色导入筛选、PCM 无线电效果基础行为。
- 该 CI 是 Linux runner 上的 .NET 编译与单元测试。它不等于 Windows 实机运行、MSFS 2024 SimConnect 连接、真实豆包 API 合成、真实音频设备播放或完整 ATC 场景验收；以上均待测。
- 当前结论：代码基础测试通过；产品尚未达到正式发布/收费上线标准。


## 智能无线电调频开发（2026-12-13）
- 新增 `ATCX.Core.Radio` 调频核心：手动设置 COM1/COM2 备用频率；收到移交频率后，只有自动切换已启用且用户明确确认，才尝试主备切换。
- 频率输入校验：118.000–136.990 MHz，按 5 kHz 显示信道步进初筛；实际机型/地区信道计划仍需适配器映射和验证。
- 写入后必须读取飞机状态回读确认；未确认、机型不支持或未连接时不得报告成功；不支持时提示驾驶舱手动调频。
- 新增模拟适配器测试：频率范围、手动备用位写入不切换主用位、自动切换需确认、成功后回读、未知/不支持机型拒绝写入。
- 当前仅为与机型无关的调频编排核心和接口边界；尚未实现真实 SimConnect 通用适配器、付费机型专用适配器、WASM/事件映射、真实 COM 调频或 Windows/MSFS 2024 实机测试。
- 自动调频默认不启用；用户每次移交可选择确认。任何真实自动调频仍须先完成机型接口验证。


## MSFS 2024 通用无线电适配层（2026-12-13）
- 新增 `SimConnectGenericRadioAdapter` 与 `ISimConnectRadioTransport` 连接边界，覆盖 COM1/COM2 备用频率设置及主备交换事件名。
- 对照 MSFS 2024 官方文档：SimVars `COM ACTIVE FREQUENCY`、`COM STANDBY FREQUENCY`、`COM AVAILABLE`、`COM SPACING MODE`；事件 `COM_STBY_RADIO_SET_HZ`、`COM2_STBY_RADIO_SET_HZ`、`COM1_RADIO_SWAP`、`COM2_RADIO_SWAP`。
- 第一版通用适配器仅接受已报告可用且 25 kHz spacing 的 COM，8.33 kHz 与自定义 RMP 暂时拒绝写入，避免错误频率；第三方机型需独立 adapter。
- CI run 49069142290：Build 成功、0 warning、0 error；27/27 tests passed。
- 仍未完成：Windows SimConnect SDK 连接宿主、数据定义/事件注册、事件分发线程、实际 SimVar BCD16 解码、8.33 kHz 信道映射、机型探测与 profile、MSFS 2024 实机测试。当前 transport 是抽象接口，不能宣称已真实连接或调频。


## 机型识别与 SimConnect Windows 宿主准备（2026-12-13）
- 新增 `AircraftRadioProfileRegistry`：只有唯一显式机型标题匹配才选 profile；未知/多重匹配保持只读，不默认授予调频能力。
- 新增 MSFS 2024 SimConnect Windows 宿主集成说明，记录官方托管程序集引用、窗口消息 dispatch、SimVar 请求、事件发送、单线程调用要求及 SDK DLL 版本/许可核验要求。
- CI run 49069383418：Build 成功，0 warnings、0 errors；30/30 tests passed。
- 官方 SDK 文档确认：MSFS 2024 支持 .NET 托管 SimConnect 客户端；推荐 out-of-process；SimConnect 客户端非线程安全，调用与 dispatch 必须串行。见 docs/MSFS2024-SIMCONNECT-HOST.md。
- 当前没有提交真正的 managed SimConnect runtime host；现有 DLL 不能在版本/程序集身份/许可未核实前当作 MSFS 2024 managed SDK 使用。下一步需 Windows SDK 安装环境或经确认的官方托管程序集，才能完成真实连接代码及 Windows 构建。


## SimConnect 真实连接宿主第一步（2026-12-13）
- 新增 `ATCX.SimConnect.Windows` x64 Windows 项目，使用 MSFS native SimConnect API 的 Open / CallDispatch / Close 建立连接与串行消息分发。
- WPF 主界面加入“连接 MSFS 2024”按钮，显示宿主状态。
- 仅从本机 `MSFS2024_SDK` 环境变量指向的官方 SDK 路径复制 native `SimConnect.dll`；也支持运行时用 `ATCX_SIMCONNECT_DLL` 指定路径。未将旧仓库 DLL 默认为可信 SDK 文件。
- CI 编译仅能验证托管代码/项目结构；不能验证 Windows native DLL 加载或 MSFS 连接。
- 尚未实现 SimVar 数据定义、飞机标题和 COM 数据回读、COM client event 注册/发送；所以此阶段只建立连接/dispatch 骨架，尚不能读取或调节真实无线电。


## Native SimConnect 连接宿主实现（2026-12-13）
- 新增 `src/ATCX.SimConnect.Windows` x64 项目，封装 native `SimConnect_Open`、`SimConnect_CallDispatch`、`SimConnect_Close`，在单一后台 worker 串行 dispatch。
- WPF 主界面加入“连接 MSFS 2024”入口，并显示连接状态。
- 仅当本机 `MSFS2024_SDK` 环境变量存在时，从官方 SDK `SimConnect SDK/lib/SimConnect.dll` 复制 native runtime；也可用 `ATCX_SIMCONNECT_DLL` 指定路径。旧仓库中的 DLL 未被默认打包或信任。
- CI run 49070447850：Build 成功，0 warnings、0 errors；30/30 tests passed。
- 本轮完成连接生命周期骨架，尚未实机运行；尚未实现 SimVar 定义/回读、飞机标题读取、COM 数据解析、COM 事件注册和真实调频。需要在安装 MSFS 2024 SDK、已启动模拟器的 Windows x64 环境完成下一轮。


## CI 故障追踪补充（2026-12-13）
- GitHub Actions run #80（ae27ec3）失败原因：WPF XAML 已绑定 `ConnectSimulator` Click，但当时 `MainWindow.xaml.cs` 尚无对应事件处理方法（CS1061）。
- 随后的提交已补上事件处理方法并接入 SimConnect host；该故障已修复。
- 最新 run #86（75388b4）结果：Build 成功，0 warnings、0 errors；30/30 tests passed。
- 当前 Actions 最新记录未发现新的失败 run；若用户界面又出现更新的失败，请提供 run 编号或日志截图以定位对应提交。


## 飞行遥测与 COM 状态读取（2026-12-13）
- native SimConnect host 新增每秒一次的用户飞机 SimObject 数据请求。
- 读取变量：经纬度、海拔、指示空速、真航向、垂直速度；COM1/COM2 active/standby MHz、available、spacing mode。
- 新增 `TelemetryUpdated` 事件输出结构化快照；当前只读，不发送调频事件、不写飞机数据。
- 依据 MSFS 2024 官方 API：`SimConnect_AddToDataDefinition`、`SimConnect_RequestDataOnSimObject` 和 `SIMCONNECT_RECV_SIMOBJECT_DATA`；用户飞机对象使用 `SIMCONNECT_OBJECT_ID_USER`，适用于联机模式下读取用户自身飞机。
- COM 频率按 MHz FLOAT64 请求，真实模拟器返回值/单位和 native 数据包布局仍需 Windows + MSFS 2024 实机核验；在此之前不启用真实调频。


## 遥测面板 UI 接入（2026-12-13）
- WPF 主界面新增 Simulator Telemetry 面板，订阅 SimConnect host 的 `TelemetryUpdated` 事件，展示经纬度、高度、指示空速、真航向、垂直速度及 COM1/COM2 主备频率。
- 当前数据面板只有在真实 SimConnect 回调收到数据后才会更新；未连接时显示等待状态。
- 最新 CI 将在本轮提交后确认。UI/编译通过不代表已在真实 MSFS 2024 中验证 SimVar 值或频率解码。


## 双语呼号引擎第一版（2026-12-13）
- 新增 `ATCX.Core.Radio.CallsignEngine`：原始呼号保留；分别生成中文普通话和 ICAO 英语语音文本。
- 已识别航空公司使用正式 telephony designator，不直接把三字码逐字母念出；航班号数字逐位读。未知呼号/注册号按 ICAO 拼读字母表兜底，不猜航空公司。
- 初始目录为经过 FAA 公开 ICAO 公司三字码/telephony 表核对的中国相关条目，非完整 ICAO 数据库；来源和规则见 `docs/CALLSIGN-ENGINE.md`。
- 不自动缩短呼号；缩略呼号必须由后续管制话术状态机明确授权。
- 测试覆盖：已知航司、未知呼号、注册号、语言选择、无效输入和可扩展自定义目录。
- 首次 CI 出现 4 项大小写期望不一致，已按官方表的 telephony 大写形式修正测试；CI run 49071822777：Build 成功，0 warnings、0 errors；40/40 tests passed。
- 尚未集成进实时 AI 管制话术/TTS 生成链；尚未完成完整运营商目录导入、呼号相似度冲突检测和豆包实听校验。


## 国内市场范围调整：大陆 + 港澳台（2026-12-13）
- 按用户要求，第一阶段只开发国内插件，不做全球航空公司目录；明确包含中国大陆、香港、澳门、台湾四个产品目录分区。
- CallsignEngine 增加 DomesticRegion 与 GetDomesticDirectory(region)，默认目录只载入四个分区内的精选运营商；不在目录中的呼号仍使用字母表兜底，不猜航空公司。
- 首批加入香港国泰/国泰货运/香港航空/香港快运/香港货运航空/政府飞行服务队，澳门航空，台湾中华航空/华信/台湾虎航/星宇；大陆精选航司/货运/通航条目。
- 移除身份不明确的台湾地区运营商候选，不以猜测补齐。
- 目录代码和测试已提交；CI run 49072932574：Build 成功，0 warnings、0 errors；40/40 tests passed。
- FAA ICAO 3LD/telephony 公开表作为首批条目的代码/无线电呼号核对依据；ICAO 官方说明 3LD 与 telephony 的用途。该目录仍是精选首批数据，不代表完整或实时数据库，发布前需复核更新。
- 下一步优先补齐国内运营商目录（尤其台湾长荣航空等尚未核实的条目）、呼号冲突检测、六席位接入；不扩展到海外航司。


## 国内机场数据库第一阶段（2026-12-13）
- 新增 DomesticAirportDirectory：机场 ICAO/IATA 双代码检索、中文/英文名/城市搜索、按大陆/香港/澳门/台湾分区筛选。
- 首批收录大陆主要枢纽机场及港澳台主要机场；同城多机场独立建档（北京 PEK/PKX、上海 PVG/SHA、成都 CTU/TFU）。
- 当前仅保存机场识别元数据；未填入未经 AIP 核实的跑道、频率、停机位、SID/STAR 或进近程序。
- 新增测试覆盖双代码查找、区域筛选、唯一性、中文/英文搜索和未知代码；CI run 49075380924：Build 成功，0 warnings、0 errors；53/53 tests passed。
- 数据口径参考 CAAC 2025 民用运输机场生产统计、香港 CAD 珠三角机场说明、IATA 对 IATA/ICAO 代码用途说明。公开汇编仅作开发期交叉核验；正式运行数据必须以后续官方 AIP 为准。


## ACC Core 第一版：专业模拟 + 自动化（2026-12-13）
- 新增 `ATCX.Core.Acc`：模拟扇区模型（多边形边界+高度层）、扇区目录、模拟航路/航路点目录、飞机轨迹输入、位置/高度自动扇区分配、相邻扇区移交建议、可配置水平/垂直近距告警。
- 自动化引擎只产生扇区分配、移交建议和冲突提示，不直接向飞机下发操纵/许可；无扇区覆盖时明确返回提示，不猜测分配。
- 所有扇区/航路均为用户可配置模拟数据，不代表真实中国空域、真实扇区或真实频率。冲突阈值默认 5 NM / 1000 ft，仅用于训练演示，不是认证间隔标准。
- 新增 ACC 单元测试：扇区覆盖/高度筛选、重复扇区拒绝、自动扇区分配、移交建议、无覆盖提示、近距告警、垂直间隔过滤、模拟航路查找及无效航路校验。
- 首次 CI run 49082604083：60/61 通过，失败原因是测试几何落入 Warning 子阈值；已修正测试场景。最新 CI run 49082701083：Build 成功，0 warnings、0 errors；61/61 tests passed。
- 尚未完成：MSFS 实时交通轨迹接入、航路跟踪/偏航检测、预测冲突、人工确认/移交状态机、ACC 雷达 UI、豆包语音对话联动、真实 Windows/MSFS 实机验证。


## 全国覆盖补充工程（2026-12-13）
- 用户明确要求此前所有非全国覆盖部分补齐，目标范围为 CN/HK/MO/TW。
- 新增 OurAirportsCsvImporter：从 airports.csv、runways.csv、airport-frequencies.csv、navaids.csv 导入四地区数据，并按 airport_ident 关联跑道/机场频率；导航设施按地区代码筛选。
- 新增 NationalAirportDataset：统一数据模型、地区筛选、机场关联跑道/频率查询、转为 ACC 空域生成输入。
- 新增 NationalAirspaceBuilder：按四地区机场坐标包络生成全国模拟网格；每格分 Low 0–18,000 ft、High 18,000–36,000 ft、Upper 36,000–60,000 ft 三层；合成 SIM-ACC 频率，不冒充真实频率。
- 当前上传 OurAirports 快照统计：CN 790、HK 153、MO 5、TW 125，共 1,073 条机场/设施记录；关联跑道 397、机场频率 293、导航设施 336。机场类型混合包含机场、直升机场、水上机场、气球港和关闭机场，并非运输机场总数。
- 本轮全国覆盖为模拟数据库/算法覆盖：网格以机场坐标包络生成矩形范围，会覆盖部分海面/非运行区域；不是官方 FIR/CTA 或精确空域边界。
- 新增 NationalCoverageTests；CI run 49086085427：Build 成功，0 warnings、0 errors；65/65 tests passed。
- 文档：docs/NATIONAL-COVERAGE-PLAN.md。
- 尚未完成：CSV 快照随产品打包/桌面导入 UI、全国航路网络生成、雷达 UI、实时 MSFS 交通接入、预测冲突和人工确认移交状态机、实机验证。不要宣称上述功能已完成。


## 统一 Windows 安装器第一版（2026-12-13）
- 新增 `installer/ATCX.iss`：统一 `ATCX-Setup.exe`，Windows x64，Inno Setup，当前用户级安装到 `%LOCALAPPDATA%\\Programs\\ATCX`，不要求管理员权限；提供开始菜单入口、可选桌面快捷方式和安装后启动。
- 安装器采用 .NET 8 self-contained 发布，不要求用户单独安装 .NET Runtime。
- 新增 `.github/workflows/windows-installer.yml`：Windows runner 构建解决方案、运行测试、发布 win-x64 自包含应用、生成 Inno Setup 安装包并上传 `ATCX-Windows-Installer` Actions artifact（保留 30 天）。
- 卸载只删除安装目录，保留 `%LOCALAPPDATA%\\ATCX` 用户配置。
- 实施说明：`docs/UNIFIED-INSTALLER-IMPLEMENTATION.md`。
- 限制：当前是 per-user 统一安装；尚无代码签名、云端配置同步、自动更新、DPAPI 凭据保险库、公共电脑退出清理及网吧还原环境验收。受限网吧策略可能阻止未签名程序、SimConnect 或网络连接，产品不绕过这些限制。
- Windows installer workflow run 49088090045 正在执行；未完成前不宣称安装包已成功生成。


## 按既有开发计划继续：全国模拟航路网络第一步（2026-12-13）
- 按用户要求暂停新增安装器/商业化功能，回到既有模拟飞行与全国 ACC 开发任务，按步骤逐项完成。
- 新增 `NationalRouteNetworkBuilder`：基于 CN/HK/MO/TW 导入机场坐标，生成机场航路点与最近邻模拟航段，支持最近邻数量、最大航段距离、是否允许跨区域连接；报告跨区连接和孤立机场；输出可载入 `SimulatedRouteDirectory`。
- 新增 `NationalRouteNetworkTests`，覆盖四区、跨区连接、目录集成、区域内限制、孤立机场和参数验证。
- 此阶段仅为机场之间的合成邻接网络，不是真实航路、航路走廊、SID/STAR 或官方航路资料。后续需要补充模拟中间航路点、航路折线、航路跟踪与偏航检测。
- 测试过程发现一项测试断言错误及一处换行转义编译错误，均已修复；最终 CI run 49089757527 正在执行，完成后再更新通过数量。


## 全国模拟航路路径与偏航监控第二步（2026-12-13）
- 按用户要求继续既有 ACC/航路开发，不扩展安装器或商业功能。
- 新增 `NationalRoutePathBuilder`：机场间合成航段按大圆插值生成中间模拟航路点，默认最大段长 80 NM；输出多点航路，可装入 `SimulatedRouteDirectory`。
- 新增 `AccRouteTracker`：基于 AssignedRoute 计算飞机到模拟航路最近段的横向距离、路线进度和下一航路点；超出配置阈值时生成偏航提示。未知/未分配航路不猜测，明确返回不可用。
- 新增 `NationalRoutePathAndTrackingTests`，覆盖中间点间距、目录集成、航路跟踪、偏航提示、未知航路和参数校验。
- CI run 49091922412：Build 成功，0 warnings、0 errors；75/75 tests passed。
- 以上均为模拟训练路径和偏航提示，不是官方航路/导航点，不控制飞机；偏航距离使用局部平面投影近似，需后续在地图/真实轨迹场景继续验证。
- 下一步：将 ACC 实时飞机轨迹接入路由跟踪，展示在雷达 UI，再做移交状态机；MSFS 2024 实机验证仍待进行。


## ACC 雷达第一版与 MSFS 用户飞机接入（2026-12-13）
- 新增 `AccRadarTrack` / `SimConnectAccTrackAdapter`：将现有 SimConnect 用户飞机遥测转换为 ACC 雷达目标模型。
- 新增 WPF `RadarWindow`：雷达网格、用户飞机航向标记、呼号占位 OWN、高度/速度/航向/坐标数据栏；主窗口新增“打开 ACC 雷达”入口。
- MainWindow 收到 SimConnect 遥测后实时更新雷达窗口；雷达可先打开，连接模拟器后更新目标。
- 新增 `AccRadarTrackTests`，覆盖遥测映射及无效坐标拒绝。CI run 49093506650：Build 成功，0 warnings、0 errors；81/81 tests passed。
- 明确限制：本阶段只接入 MSFS 用户控制飞机（Own Aircraft），没有 AI/多人交通源；雷达窗口暂时是以本机为中心的第一版显示，不是全国地理底图，也没有绘制全国航路、扇区多边形、其他交通目标或冲突标记。呼号暂用 OWN 占位，不代表真实 SimConnect 呼号字段。
- 下一步：补充 AI/多人交通数据源接口和轨迹缓存/去重，再接入全国航路/扇区叠加、目标列表和冲突提示；MSFS 2024 实机仍需用户端验证。


## ACC 雷达第一阶段：真实用户机显示与海里比例投影（2026-12-13）
- 新增 `AccRadarProjection`：以当前用户飞机为雷达中心，将经纬度转换为局部海里坐标；处理经度跨日期变更线，并对非法坐标校验。
- 改造 `RadarWindow`：显示 80 NM 默认范围及 20/40/60/80 NM 比例圈；以用户飞机为中心显示航迹方向、呼号、高度和速度；支持后续多目标批量输入 `UpdateTrafficTracks`，支持路线折线覆盖 `SetRoutePath` 和范围调整 `SetRange`。
- 修正雷达速度字段语义：当前 SimConnect 数据读取的是 `AIRSPEED INDICATED`，因此显示/模型命名改为 IAS，不再错误标为地速（GS）。
- 新增 `AccRadarProjectionTests`，覆盖中心原点、纬度距离、不同纬度经度缩放、日期变更线和非法坐标。
- CI run 49099194072：Build 成功，0 warnings、0 errors；86/86 tests passed。
- 限制：当前 SimConnect adapter 仍只接入用户自己的飞机；AI/多人交通尚未实现。当前雷达 UI 提供多目标接口但未接入外部目标源；航路折线接口已就绪但未绑定航班计划/航路选择界面。尚未完成实机 MSFS 2024 验收。
- 下一步：实现 SimConnect AI/多人交通目标源（先评估 SimConnect 可提供的 AI 对象枚举/跟踪能力），然后连接扇区分配、航路偏航、冲突提示到雷达目标标签。


## SimConnect AI 交通接入第一步（2026-12-13）
- 新增附近 AI 飞机对象类型快照查询：`SIMCONNECT_SIMOBJECT_TYPE_AIRCRAFT`，最大 200,000 米搜索半径，每两秒发起一次 one-shot 查询。
- 新增 AI 数据定义：位置、海拔、地速、真航向和固定宽度 `ATC ID`（STRING32）；无呼号时回退为 `AI-{objectId}`。
- 原生 host 识别并处理独立的 `SIMCONNECT_RECV_ID_SIMOBJECT_DATA_BYTYPE`（枚举值 9），不与用户飞机的 `SIMCONNECT_RECV_ID_SIMOBJECT_DATA`（枚举值 8）混淆。
- 新增 AI 轨迹映射、速度类型区分（AI GS / 用户 IAS）、六秒过期和雷达目标更新；雷达标注 AI 数据源，不宣称在线多人交通已接入。
- 新增 AI 轨迹适配器测试。CI run 49100195005：88/88 tests passed，0 warnings、0 errors；该 run 在最后修正 BYTYPE 消息识别前完成，因此最后修正后的 CI 需重新确认。
- 尚未完成 Windows x64 + MSFS 2024 实机验证；SimConnect 原生 ABI、字符串布局和目标枚举结果仍须在运行环境验收。在线多人玩家交通需单独设计与验证。

- 最终修正后的 CI run 49100397034：88/88 tests passed，0 warnings、0 errors；覆盖 Core 层 AI 轨迹映射和雷达投影逻辑。CI 不运行 MSFS 原生 SimConnect，因此仍不能替代实机测试。


## ACC 扇区识别与冲突提示第一阶段（2026-12-13）
- 新增 `AccRadarAutomationMonitor`：把雷达目标转换为 ACC 轨迹，调用现有 `AccAutomationEngine` 执行模拟扇区归属、首次分配/跨扇区移交建议和水平/垂直近距提示；按 TrackId 记忆扇区状态，目标消失后清理状态。
- 雷达增加 ACC 自动化状态面板，显示已分配扇区数量、移交建议数、冲突 caution/warning 数；目标标签可附带模拟扇区 ID；冲突目标间绘制黄色/红色连线和距离/高度差。
- 增加 `MainWindow.ConfigureRadarAirspace(NationalAirportDataset)`，可把已导入的 CN/HK/MO/TW 机场坐标转换为全国模拟网格扇区并配置雷达。当前启动流程尚未自动加载/注入 NationalAirportDataset，因此未导入数据前雷达会显示“尚未加载模拟扇区数据”。
- 新增 `AccRadarAutomationMonitorTests`，覆盖扇区归属、首次分配和跨区移交、冲突提示、目标消失后状态清理。
- CI run 49101244088：92/92 tests passed，0 warnings、0 errors。随后只调整雷达 UI 文案，最终提交的 CI 仍需确认。
- 扇区网格与频率均为模拟训练数据，不是真实 FIR/CTA/ACC 扇区或运行频率；冲突告警使用当前水平距离/垂直距离阈值，不是预测冲突，也不是经认证的航空间隔标准。
- 下一步：接入已导入机场数据的实际启动流程，并实现 CPA/TCPA 预测冲突告警与扇区移交状态展示；之后进行 MSFS 2024 实机验收。


## CPA/TCPA 预测冲突第一阶段（2026-12-13）
- `AccConflictDetector` 已从瞬时距离检测升级为恒定地速/真航向的相对运动 CPA 预测，默认预测未来 10 分钟，可配置 1–60 分钟窗口。
- 计算预计最近水平距离、到达最近点的时间（TCPA）和预测垂直间隔；当前版本假设飞机保持当前高度，不包含爬升/下降率，也不包含转弯、风场或航路意图预测。
- 仅当预测最近水平距离和预测垂直间隔均进入配置阈值时产生提示；雷达冲突标注显示 CPA 距离和分钟数。
- 修正 `AccRadarAutomationMonitor` 对过滤后目标数组的索引映射，避免非监控目标造成扇区状态写错；雷达每次接收 AI 交通快照时现在重新计算自动化结果。
- 新增收敛、发散、预测时间窗口和非法窗口测试。CI run 49102163203：96/96 tests passed，0 warnings、0 errors。
- 该预测为模拟训练辅助，不是经认证的安全告警或标准间隔判断。需进一步加入垂直速度、转弯/航路意图和数据时效质量评估，并在 MSFS 2024 Windows 实机验证。


## CPA 垂直速度预测第一阶段（2026-12-13）
- ACC 轨迹模型新增 `VerticalSpeedFpm`，将爬升/下降率纳入 CPA 时间点的预测高度差。
- 用户飞机继续使用已有 SimConnect `VERTICAL SPEED` 遥测；AI 快照新增同一变量，数据定义现在读取六个 double 值，并将 STRING32 呼号偏移调整到六个 double 之后。
- `SimConnectAccTrackAdapter` 和雷达主界面将用户飞机及 AI 飞机垂直速度送入 ACC 监控；雷达目标标签显示 V/S，冲突标签显示预测垂直间隔。
- `AccConflictDetector` 在 TCPA 时刻用两机垂直速度线性外推高度差；新增爬升/下降趋势测试。
- CI run 49103114354：98/98 tests passed，0 warnings、0 errors。后续新增的适配器断言和雷达标签格式修改已触发新 CI，待最终结果确认。
- 限制：假设垂直速度在预测窗口内保持恒定；未建模加速度、垂直速度变化、飞行阶段限制和高度层意图。仍为模拟训练提示，不是认证安全系统；原生 SimConnect AI 数据包布局需在 Windows + MSFS 2024 实机验证。


## 转弯轨迹预测第一阶段（2026-12-13）
- `AccAircraftTrack` 新增 `TurnRateDegreesPerMinute`。`AccRadarAutomationMonitor` 根据每架飞机连续雷达航向与时间戳计算航向变化率，按 TrackId 维护历史；目标离开活动集合后清理历史。
- `AccConflictDetector` 对存在转弯率的目标采用恒定转弯率圆弧轨迹，解析积分两机地面位移，并按 5 秒步长搜索预测窗口内最近水平距离；两机均无转弯率时保留原线性 CPA 算法。
- 转弯预测与已有垂直速度预测结合，输出 TCPA 和预测垂直间隔。
- 新增转弯轨迹与直线轨迹对照测试、转弯率异常值测试。CI run 49107677968：101/101 tests passed，0 warnings、0 errors。
- 转弯率来自相邻雷达航向样本，假设短期保持恒定；采样间隔异常时回退为直线预测。当前未建模加速度、风场、航路意图及真实飞行操纵动态，仍仅供模拟训练。

## ACC 自动化管制第二阶段（2026-12-13）
- 新增冲突持续跟踪器：按无序呼号对生成稳定冲突 ID，记录首次/最近出现时间和持续时长；单次快照丢失不立即清除，连续两次未出现才输出 Cleared。
- 告警等级扩展为 Information / Caution / Warning / Emergency；冲突生命周期区分 New / Active / Escalated / Deescalated / Cleared。
- 新增 per-TrackId 转弯率估算器：航向跨 360/0 处理、指数平滑、忽略乱序时间戳、超过采样间隔上限时重置、过滤不合理航向跳变，并清理离场目标状态。
- 新增扇区移交工作流：Pending -> Accepted -> Completed，或 Pending -> Rejected；未接受不能完成，终态不可重复操作；雷达提供呼号输入和接受/完成/拒绝按钮。
- 新增人工复核管制建议：提示复核速度、航向/向量、高度或继续监控；明确要求管制员批准，不直接控制飞机、不发射电台话音、不下发许可。
- 雷达自动化面板增加四级告警计数、待移交目标和人工复核建议；告警连线区分紧急、警告和注意颜色。
- 新增 AccAutomationLifecycleTests，覆盖冲突持续/清除滞回、四级告警升级、降级、移交状态转换、自动化集成、转弯率平滑/跨北向/乱序/异常值。
- 文档：docs/ACC-AUTOMATION-PHASE2.md。
- CI run 49109184473：107/107 tests passed，0 warnings、0 errors（该结果早于最后加入的转弯率平滑和降级测试）。最后提交 run 4038c0fc 对应 CI run 49109660791，待最终确认。
- 限制：告警阈值仅为模拟训练阈值，不是公布的航空间隔标准或认证安全标准；管制建议仅为人工复核提示；移交只是本地状态，不代表真实席位间移交；在线多人交通未接入；MSFS 2024 实机验证仍未完成。

- 阶段核心代码 CI run 49109846558：111/111 tests passed，0 warnings、0 errors；该结果覆盖转弯率平滑、四级告警生命周期、移交状态机和人工复核建议。随后只新增了雷达状态栏的 Information 级计数，最终提交 ae7ac364 的 CI/Windows installer workflow 待完成。
- Windows installer workflow run 49109585291：成功生成 ATCX-Windows-Installer artifact（约 50.8 MB）；该构建包含本阶段主要 WPF/ACC 功能，但早于最后的 Information 计数 UI 微调，最终提交需重新构建确认。

- 最终 CI run 49110406773：112/112 tests passed，0 warnings、0 errors。覆盖信息级外圈告警测试及此前冲突生命周期、四级升级/降级、移交状态机、人工复核和转弯率估算测试。
- Windows installer workflow run 49110099797：成功生成 ATCX-Windows-Installer artifact，大小约 50.8 MB；该构建包含本阶段雷达 UI 和 WPF 按钮。后续改动仅为 Core 测试/文档，不影响安装器 UI 构建。

- 最终默认分支复核 CI run 49110887135：112/112 tests passed，0 warnings、0 errors。
- 最终 Windows installer run 49110887177：成功，生成 ATCX-Windows-Installer artifact（约 50.8 MB），包含本阶段当前源码构建。该 artifact 保留期按 GitHub Actions 设置执行。

## ATCX 接管 · 2026-12-14
双分支基线、风险、分阶段开发计划与实机验收要求见 [审查报告](docs/FLIGHT-CONTINUITY.md)。基线两次历史 CI 各 112 项通过，未实飞。后续在 feature/flight-continuity 独立开发。

### 阶段 1 · 连续性核心
[阶段 0 复测](https://github.com/lzsg158/ATCX/actions/runs/49171344883) 112/112。新增 FlightInputs、NavigationEvidence、FlightContinuityEngine 和 FlightContinuityTests。CI 验证项目包括数据过期、单源失败、冲突、周期组合、重复帧、乱序、复飞和短航段。5 秒有效期、3 帧确认、60 秒联系间隔均为训练策略。计划标签相同也不表示程序有效。通用机型适配输入尚未接入专用 FMS。测试结果在下次提交回填。

### 阶段 2 · 只读主机与数据隔离
[阶段 1 结果](https://github.com/lzsg158/ATCX/actions/runs/49171532814) 3eec435 构建成功，124/124。阶段 2 隔离可选 COM、交通请求并显式使用 FLOAT64，加入地面标志和地速，修正断开徽标与故障后释放，后台导入排除坏坐标，雷达常显训练标签。TelemetryIsolationTests 在跨平台测试项目中编译同一解码器，覆盖合成数据映射、缺失/过期 COM、坏帧和 CSV。未加载原生 DLL，连接、异步异常、刷新率、重连与 UI 仍需 Windows 验证。

### 阶段 3 · 双语交互和语音输出
[阶段 2 结果](https://github.com/lzsg158/ATCX/actions/runs/49171685171) e147b1d，128/128。FlightDialogue 区分固定词汇报告与请求，增加最后进近、复飞、选择性训练目标和英文安全原因。FlightVoice 沿用原有六席位音色配置，支持超时、取消、故障文字降级。FlightDialogueTests 使用内存替身，不连接豆包、不播放真实声音。下一步接入 WPF 与麦克风。

### 阶段 4 · 桌面联接
[阶段 3 结果](https://github.com/lzsg158/ATCX/actions/runs/49171867268) 10f744c，136/136。新增双语训练窗口，连接只读遥测、独立秒钟、可选本地 JSON、手填机载周期、文字及 Windows 固定词汇收音、可选豆包席位播报。XAML XML 和事件处理器名称已静态核对。跨平台 CI 编译桌面项目，不能验收窗口运行、识别质量或付费 API。实时指单次语句交互，非连续自由语音。

### 阶段 5 · 全程合成回放
[阶段 4 结果](https://github.com/lzsg158/ATCX/actions/runs/49172066013) 007d0ba，136/136，编译 0 警告、0 错误。Cca1234AcceptanceTests 回放 7 组计划与机载周期组合、2 组全程人工报告。合成帧与相对时间只验证状态转换，不代表真实航迹和飞机性能。加入提前训练高度提示、目标高度稳定 15 秒转巡航、数据源切换清空连续帧判据，复飞与中断起飞要求明确报告。窗口、原生 DLL、实际收音和外部 TTS 均未实测。

### 阶段 5 补测 · 等待点移交与机场检索
[首次整合结果](https://github.com/lzsg158/ATCX/actions/runs/49172293830) dbb93c1，145/145，含九个全程回放。补齐推出完成与等待点报告、塔台接收及中断起飞退回地面，补测切换数据源不得拼接成连续爬升。新增济南遥墙目录检索，来源见国内机场目录文档。保留原有六席位和许可门控。

### 本轮结论 · 2026-12-14
代码提交 0e5a8f6 的 [Release 构建和 xUnit](https://github.com/lzsg158/ATCX/actions/runs/49172442639) 通过 148/148，编译 0 警告、0 错误。阶段明细、复现、双语通话表和未验项目见 [CCA1234 验收记录](docs/CCA1234-ACCEPTANCE.md)。[草稿 PR #2](https://github.com/lzsg158/ATCX/pull/2) 保留，包含 #1 的基线。下一步为 Windows 运行验收、原生通信和第三方机模适配，尚无实飞结论。

### 阶段 6 · 状态机时间顺序保护（2026-12-14）
- 检查 FlightContinuityEngine 的阶段报告与遥测 Tick，发现旧时间戳事件可能在较新的阶段记录之后再次进入状态处理。
- 新增单调时间保护：迟到的人工阶段报告被忽略并返回双语说明；时间倒退的 Tick 不触发阶段推进；地面报告和直接联系不会把最后联系时间回拨。
- 新增 OutOfOrderReportsAndTicksCannotMoveFlightStateOrClockBackwards 回归测试。
- CI run 49181337677（提交 b1ec17d）：Release 构建成功，0 warnings、0 errors；150/150 tests passed。
- 本阶段是 Core 状态机与跨平台自动化测试结果，不代表 SimConnect 原生连接/断线重连已在 Windows 实机验证。PR #2 继续保持 Draft，不合并。

### 阶段 7 · AIRAC 标签边界校验（2026-12-14）
- 复核导航周期标签校验规则，发现旧实现允许序号 14；AIRAC 年度序号应为 01–13。
- 将格式校验收紧为 YY01–YY13；无效的 YY14 不再被当作有效周期标签，而是进入 Partial 降级，不阻断训练通话。
- 新增 2613 有效、2614 无效的边界用例；既有 2001 旧周期、2610 较新周期、周期冲突、缺失周期和缺失航路点测试继续保留。
- CI run 49181598011（提交 0186b29）：Release 构建成功，0 warnings、0 errors；152/152 tests passed。
- 周期标签相同仍不证明航路点、SID/STAR、跑道或程序内容有效。SimBrief 在线计划与第三方 FMC/AIRAC 自动读取尚未接入；失配/缺失只触发提示与人工报告降级。

### 阶段 8 · SimConnect 原生故障注入与自动恢复（2026-12-14）
- 将原生 P/Invoke 包装在 ISimConnectNativeApi 适配器后，生产环境仍调用原生 SimConnect.dll；测试通过注入假 API，不加载原生 DLL。
- 新增连接打开失败、必需遥测注册失败、可选 COM/AI 注册失败、连接后 Dispatch 失败四类生命周期测试。
- 验证必需遥测启动失败会向 StartAsync 传播异常并关闭已打开句柄；COM/AI 可选请求失败不阻止必需遥测启动；Dispatch 失败后状态回到 Disconnected 并释放句柄。
- 暴露 Completion 任务，桌面端在连接循环退出后销毁旧客户端，5 秒后创建新客户端重连；模拟器 QUIT、启动失败和 Dispatch 异常均进入重试路径。关闭主窗口时取消监督循环并等待清理。
- 将原生状态事件的 UI 更新改为异步 Dispatcher 投递，避免关闭窗口时 UI 线程等待 worker、worker 又同步等待 UI 的死锁。
- CI run 49182456505（提交 20e8774）：Release 构建成功，0 warnings、0 errors；156/156 tests passed。
- 这些自动化测试证明托管生命周期与错误路径可控；不证明真实 SimConnect.dll 版本、MSFS 2024 进程退出行为、断线后实际重连成功或机模兼容。以上仍需 Windows 实机验证。

### 阶段 9 · SimConnect 生命周期收尾与并发释放（2026-12-14）
- 将 StartAsync 与 DisposeAsync 生命周期操作置于同一锁保护；DisposeAsync 共享单一释放任务，重复及并发调用不会重复关闭句柄或重复 Dispose CancellationTokenSource。
- 禁止释放后再次启动客户端；允许未启动客户端安全释放。
- RunAsync 在调用 SimConnect_Open 前检查取消令牌，避免已取消的启动请求仍打开原生句柄。
- 新增预取消启动、外部取消运行中 Dispatch、释放前启动保护，以及并发 Dispose 测试。
- CI run 49192978342（提交 7640a17）：159/159 tests passed，0 warnings、0 errors。
- CI run 49193101717（提交 89c5807）：159/159 tests passed，0 warnings、0 errors。
- 仍未进行 Windows/MSFS 实机故障注入；原生 API 是否会在异常关机时阻塞、驱动实际重连、真实 SDK ABI/数据布局，必须在实机验证。

### 阶段 10 · SimBrief 航班计划兼容导入（2026-12-14）
- 新增 `FlightPlanCompatibility` 离线解析层，支持 SimBrief JSON v2 常见结构、旧版/大小写差异 JSON 结构，以及 SimBrief OFP XML。
- 解析起飞机场、目的机场、AIRAC 标签、呼号、机型和 navlog 航路点标识；支持 JSON navlog 数组、`navlog.fix` 包装结构及 XML `navlog/fix`。
- WPF 导入窗口由仅 JSON 扩展为 JSON/XML；显示检测格式、起讫点、航路点数量；缺少 navlog 或计划字段不全时仍可继续通用遥测/机组报告训练。
- 输入文件限制 8 MB；畸形 JSON/XML、非对象 JSON 根节点、危险 DTD/XML 和超限输入均失败关闭，不抛出到 UI，不发起网络请求。
- 计划数据仅作为机场/周期标签证据，不从导入的航路、跑道、SID/STAR 或频率自动生成运行许可；周期一致不证明导航数据库内容有效。
- 新增 `FlightPlanCompatibilityTests`：覆盖 JSON v2、旧版结构、大小写差异、XML、navlog 变体、缺失航路点、畸形/危险文件和大小上限。
- [SimBrief OFP 结构说明](https://simbrief.mrlm.net/docs/ofp/)记载 JSON v2 的 Params/AIRAC、Origin/Destination、NavLog；[Navigraph 官方 API 文档](https://developers.navigraph.com/docs/simbrief/fetching-ofp-data)说明 fetcher 支持 XML 与 JSON。ATCX 当前仅做本地文件导入，尚未实现在线 fetcher、账号授权或轮询。
- CI run 49196951450（提交 f4c88ba）：165/165 tests passed，0 warnings、0 errors。此后增加 8 MB 输入限制及测试，最终提交 b13cda6 的 CI 需重新确认。
- 未完成：不同机模的真实 FMS/AIRAC 自动读取、实际导航点坐标/程序匹配、SimBrief 在线授权获取、Windows WPF 文件导入实机验证、MSFS 2024 全程实飞回归。

- 阶段 10 最终提交 `16ad607`：[CI run 49197684212](https://github.com/lzsg158/ATCX/actions/runs/49197684212) Build 成功，0 warnings、0 errors；167/167 tests passed。过程中先后修复了超大空白输入测试夹具及一次 using 指令换行转义，最终提交全绿。
- 桌面 FlightWindow 增加 `PublishAircraftAdapter(FlightSample?)` 公共输入接缝，允许未来机型专用 FMS/遥测适配器独立送入样本；与 SimConnect 源并存，冲突时暂停自动阶段推进，单源失效后按剩余来源/机组报告降级。当前尚未提供任何第三方机模专用 adapter，也未接入具体 FMS SDK。
- 当前计划格式兼容为本地文件导入，不包含 SimBrief 在线 API、账号认证、自动轮询、机载 AIRAC 自动读取或程序/航路有效性认证。

### 阶段 11 · 机模适配器注册与故障切换（2026-12-14）
- 新增 `IAircraftTelemetryAdapter` 统一只读接口：稳定 ID、显示名称、优先级和异步 FlightSample 流。适配器须把各机模/FMS SDK 的字段转换为 ATCX 统一单位（ft、ft/min、kt）及带时区时间戳，不得直接写模拟器变量或签发许可。
- 新增 `AircraftAdapterCoordinator`：并发监视多个已注册机模适配器，优先选择优先级最高且样本新鲜的健康适配器；优先适配器崩溃、流结束或样本过期时自动切换到下一个可用适配器；全部失效时撤销备用遥测，让 FlightContinuityEngine 回退到 SimConnect 或机组报告。
- 增加适配器健康状态（运行状态、最后样本时间、最近错误）和重复 ID 拒绝。
- FlightWindow 增加 `RegisterAircraftAdapter` 注册入口，并在航班开始/结束时启动/停止协调器；原有 `PublishAircraftAdapter` 低层接入仍保留。
- 新增 5 项自动化测试：优先级与异常故障切换、样本过期回退、坏帧过滤、重复 ID/重复启动保护、释放后撤销输入。
- 第一次 CI 暴露同一时间戳下切换适配器时 FlightInputs 不覆盖旧样本的问题，已允许等时间戳的有效样本替换；最终 [CI run 49213023596](https://github.com/lzsg158/ATCX/actions/runs/49213023596)：172/172 tests passed，0 warnings、0 errors。
- 适配器接口和协调器已接入桌面会话生命周期，但仓库目前没有 PMDG/Fenix/FBW 等具体供应商适配器实现；也未在 MSFS 2024 实机验证各 SDK 字段和单位映射。适配器注册由桌面宿主/后续插件集成代码调用，不会自动探测安装的机模。
- MSFS 2024 官方 SimConnect 文档建议采用 out-of-process 客户端，并指出 SimConnect 客户端当前并非线程安全；ATCX 原生调用仍集中在单一 worker 线程。多人模式下用户飞机遥测应使用 `SIMCONNECT_OBJECT_ID_USER`，不能依赖动态对象 ID。见 [SDK 概述](https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/simconnect-sdk/) 和 [RequestDataOnSimObject](https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/api-reference/events-and-data/simconnect_requestdataonsimobject/)。

### 阶段 12A · 多源遥测时间线连续性（2026-12-14）
- 审查发现 FlightContinuityEngine 使用单一 lastSample 水位线约束所有遥测来源；若 SimConnect 最后一帧时间晚于备用机模的首帧，切换后备用源的有效样本可能被全部当作乱序帧拒绝，导致自动阶段推进停滞。
- 修复：当有效遥测来源改变或当前无有效样本时，清空来源专属样本水位线及候选阶段证据；仍保留 entered 阶段进入时间约束，拒绝早于当前阶段的样本。
- 新增跨源时间线回归测试：备用源首帧早于原来源最后一帧，但晚于当前阶段进入时间；确认不混合两路确认次数，且备用源能在自身时间线上独立满足三帧及持续时间门槛。
- CI run 49213984863：https://github.com/lzsg158/ATCX/actions/runs/49213984863，173/173 tests passed，0 warnings、0 errors。
- 限制：样本时间必须是可比较的 UTC/offset-aware 时间；若机模适配器提供本地墙上时间或错误时钟，必须在适配器层转换/校验，不能由 Core 猜测时区。

### 六组独立开发与集成 · 2026-12-14
以 a1a0ae0 为基线，完成 [分支审查](docs/parallel/AUDIT.md) 和 [A–F 组独立交付、接口与验收](docs/parallel/RESULTS.md)。集成代码 5fc341d 的 Linux Release 构建与 290 项 xUnit 测试通过，Windows 独立 WPF 离线事件测试通过。保留草稿 [#9](https://github.com/lzsg158/ATCX/pull/9)。尚未实飞。实际账号、付费语音、真实多人和第三方机模数据不得依据此结果标为可用。
