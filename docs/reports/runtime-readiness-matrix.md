# ATCX 运行接入与正式版验收依赖表

**未放行。** 这是[固定总表](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md)第 1–9 节的逐项交叉索引，不修改总表或替代审批。原表 147 行中 78 行有既有标记、69 行未勾；其中 **68 行需跟进，1 行为已排除的历史范围**。只验收 MSFS 2024。此处的分类是下一步，不是功能完成率，也不代表必须重写 69 个功能。

## 最新统一候选核对（2026-12-15 05:24 UTC）

- [Draft PR #48](https://github.com/lzsg158/ATCX/pull/48) 固定提交 `cd18e88978eb03b70eaab3e296d221fc4d3510f6`，父基线仍为 `integration/dot-joint-acceptance@5e63b9462dc2c2f7354a3212932ce3b0111041b0`。改动 102 个文件（约 +10,067 / -64 行）；将 #33–#47 的非工作流改动集中到同一候选，并以 `.github/workflows/dot-joint-review.yml` 取代四份旧分散工作流。
- [统一候选 push CI](https://github.com/lzsg158/ATCX/actions/runs/49470784333)：Release 构建通过，全量 **1625/1625**、专项 **458/458**，离线 Python 工具测试及 Windows WPF 离线冒烟通过。
- [PR 验证 CI](https://github.com/lzsg158/ATCX/actions/runs/49470789185)：Release、完整测试和 Windows 离线冒烟通过；`windows-installer-candidate` 为 skipped。没有生成正式安装包、签名或发布。
- #48 仍为 Draft、未合并、没有独立审核批准；`main` 仍为 `6b53e416`，联合基线仍为 `5e63b946`。来源 PR #33–#47 目前仍全部开放且为 Draft，尚未标记为 superseded/closed。
- 本候选只证明离线构建和自动化回归。城市名录有 720 个键，但随代码分发的真实市界为 **0/720**；默认桌面没有生产级垂直规划提供者，六席为受监督/手动接收流程；MSFS 2024 门到门、真实豆包设备、真实 AI 与双机联机仍未验收。
- 总清单仍为 **147 项：78 项有代码/CI 证据，69 项未完成**。本轮不因 #48 的 CI 通过而新增勾选。

## 已核对的起点

- [Draft #30](https://github.com/lzsg158/ATCX/pull/30) 基线 [5e63b946](https://github.com/lzsg158/ATCX/commit/5e63b9462dc2c2f7354a3212932ce3b0111041b0) 的 [Release 日志](https://github.com/lzsg158/ATCX/actions/runs/49442495803/job/152195198115)：0 警告、0 错误；全量 1279/1279，专项 132/132 是子集，Python 语音/安装/打包策略分别 6、5、10 项通过。[Windows 离线冒烟](https://github.com/lzsg158/ATCX/actions/runs/49442495803/job/152195197962) 与 [Runner 安装生命周期](https://github.com/lzsg158/ATCX/actions/runs/49442495803/job/152195197497) 实际执行通过；[打包检查](https://github.com/lzsg158/ATCX/actions/runs/49442495803/job/152196567094) 跳过。**以上均是基线，不是新提交或实测成绩。**
- 基线的 [MainWindow](https://github.com/lzsg158/ATCX/blob/5e63b9462dc2c2f7354a3212932ce3b0111041b0/src/ATCX.Desktop/MainWindow.xaml.cs#L81-L86) 仅按条件注册教员控制器，未绑定生产垂直源。优先并行核对 32–35、60、76、205–216 和 240，再验证 117、243 的默认宿主接线。数字指原表行号，不代表连续区间内每行都是任务。
- 对比 [#13 f6af4de8](https://github.com/lzsg158/ATCX/pull/13) 与该基线的 Git 文件摘要：TrafficPicture、TrafficRegistration、TrafficProAuthenticationTests 相同；MainWindow.Traffic、SimConnectNativeClient、TrafficProNativeTests 不同，需审实际接线。对比 [#27 a630d752](https://github.com/lzsg158/ATCX/pull/27)：ActiveSceneryAirportSnapshot、ActiveSceneryFacilityTests 相同，Desktop 诊断与原生客户端不同。**不能把代码相同视为全分支已合入或实机通过。**
- [#33](https://github.com/lzsg158/ATCX/pull/33) 的模拟频道目录不证明真实频率、沿途城市交接或 COM 调谐。第 8 节的实际加载地景规则优先于 4、6、9 节旧 CSV 合成描述；缺项须显式停用相关引导，不以估计数据补齐。

## 历史分支快照（2026-12-15 04:22:49 UTC；已由统一候选 #48 汇总，保留作来源记录）

以下五个 PR 均基于 #30 的 `5e63b946`，保持 Draft、未合并，本轮未打包或发布。表中为各自固定 SHA 的 push CI；通过指实际运行的 Release 全量、Python 策略及 Windows WPF 离线冒烟，不能相加为一次联合验收，也不代表实机通过。原表行号仅标示相关工作，未自动关闭。

|模块 / 对应行|固定提交|GitHub Actions|本次已交付|仍须验证|
|---|---|---|---|---|
|导航 [#34](https://github.com/lzsg158/ATCX/pull/34)：74–80|[`82e81f7b5bd6700924a24a781e89764e76cda758`](https://github.com/lzsg158/ATCX/commit/82e81f7b5bd6700924a24a781e89764e76cda758)|[1287/1287，Windows 通过](https://github.com/lzsg158/ATCX/actions/runs/49461953971)|SID/STAR/进近的排序、共享航点、混源和跑道标签冲突会使程序证据失效；保留人工报告。|真实 SimBrief、机载读取、经核验的程序数据及新旧周期实飞。|
|地面 [#35](https://github.com/lzsg158/ATCX/pull/35)：35、171–175、205–222|[`85968b89e9383a5ff7f9f7a88c8bbaa8d9197117`](https://github.com/lzsg158/ATCX/commit/85968b89e9383a5ff7f9f7a88c8bbaa8d9197117)|[1308/1308，Windows 通过](https://github.com/lzsg158/ATCX/actions/runs/49462016794)|拒绝越过等待点、限制区和跨界吸附；扩充跑道关联、等待点和机位连通性诊断。|核对两场四组合；诊断无许可权，仍缺端到端 Ground/Tower 接入与实时跑道占用。|
|垂直 [#36](https://github.com/lzsg158/ATCX/pull/36)：58、60、61|[`a913e4e63a21f60ec7a7317c3754a76bb3b386d5`](https://github.com/lzsg158/ATCX/commit/a913e4e63a21f60ec7a7317c3754a76bb3b386d5)|[1291/1291，Windows 通过](https://github.com/lzsg158/ATCX/actions/runs/49462068417)|主窗口注册垂直源；同源高度、指示空速及垂直速度输入，跨代/混源/过期不发建议。Windows 冒烟验证注册、隔离及缺数提示。|仍需可信航路、天气、过点限制、精确机型性能和交通覆盖；不是自动高度管理实飞通过。|
|六席 [#37](https://github.com/lzsg158/ATCX/pull/37)：32–36、41、44、117|[`e990339331b4c2135f135521028f1dad5711287f`](https://github.com/lzsg158/ATCX/commit/e990339331b4c2135f135521028f1dad5711287f)|[1308/1308，Windows 通过](https://github.com/lzsg158/ATCX/actions/runs/49462277844)|基于已完成许可与可信观测提议移交，仅注册席位可接收；防迟到、重放和跨代。合成 CCA1234 覆盖六席七次移交。|默认桌面缺生产证据接入；未证实无人干预连续管制。|
|交通 [#38](https://github.com/lzsg158/ATCX/pull/38)：145–149、240、242|[`894a14178ae492ae8092bf98b8cc54e15574497c`](https://github.com/lzsg158/ATCX/commit/894a14178ae492ae8092bf98b8cc54e15574497c)|[1284/1284，Windows 通过](https://github.com/lzsg158/ATCX/actions/runs/49462415206)|仅增断线重连、撤回、呼号/机型变化和对象编号复用回归；不改 #13 生产代码。|独立接线复核、真实 AI、联机身份、跨机可见性、8 小时压力测试。|

## 共 69 行

研发 30、实测 23、审核 10、改口径 2、审批 3、排除 1。每行按主要下一步归类；同一份合格证据可交叉引用。前置列是对本行生效所需输入，可先并行开发与做不具签收效力的离线验证。复核人须记录提交、运行链接、结果、残留缺项，再由负责人更新总表。

### 1. 六席和许可（10）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[32](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L32)|研发|Core 现有许可服务|放行、地面、塔台、离场、区调、进近逐席验证签发、复诵、更正、执行、撤销、失效和结束；同一许可只消费一次。|
|[33](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L33)|研发|32|交接前后分别拒绝越权席位，移交未确认时不抢权；重复、超时和拒绝可恢复，任一时刻至多一个发令席。|
|[34](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L34)|研发|32、33|漏呼、迟到、拒绝、失联分别给出可见的等待、重呼、纠正或中止；恢复不复活旧许可。|
|[35](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L35)|研发|32、173|占用或证据失效时拒绝进入、穿越、起飞、着陆；路线不是穿越许可，接地不等于跑道已清空。|
|[36](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L36)|实测|34、35、43、44、243|无教员代发、无手动跳段的正常航班连续到停稳；故障有原因、恢复和明确终态，不能静默卡住。|
|[41](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L41)|研发|33、76|按有效航段和扇区边界交接；跨界抖动无重复；缺扇区不靠最近城市或模拟频率猜测。城市播报称“区调”。|
|[42](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L42)|研发|35、45|多机冲突下的进近间隔、到达排序和跑道顺序一致，重排撤回不再适用的许可。|
|[43](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L43)|研发|42、60|复飞时取消原着陆许可、重新确定高度与接收席位、重新排队，不沿用过期指令。|
|[44](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L44)|研发|41、60|离场→区调→进近保留高度、限制和未决许可；短航段跨界不能漏发接收确认。|
|[45](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L45)|实测|145、240|用新鲜、来源可信的实际模拟器交通核对冲突、解脱与提示；覆盖缺失不得推断无冲突。|

### 2. 垂直管理（4）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[54](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L54)|审核|241|核对巡航高度监视器的来源差异、批准记录和目标集成提交；存在于候选不等于已获准纳入基线。|
|[58](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L58)|实测|机型资料和使用权|列机型、版本、参数来源和对应遥测误差；机型不匹配时不得套用默认性能曲线。|
|[60](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L60)|研发|58、61、80、205、240|默认 MainWindow→FlightWindow 绑定生产 IVerticalSimulationSource；同航班航路、两场、天气、过点、交通覆盖及准确机型齐备才启用，切源即失效。补实机轨迹验证。|
|[61](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L61)|研发|76|记录可追溯 STAR/进近高度和速度限制、方向及适用航段；逐点比对，冲突或缺值不擅补。|

### 3. 计划与导航（7）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[74](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L74)|实测|获准的 SimBrief 测试计划|核对导入、刷新、超时、拒绝、错航班及恢复；旧计划不得误当当前有效计划。|
|[75](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L75)|实测|78|按机型证实可读 FMC 航段及 AIRAC 版本；不支持或无授权时明确降级，不把 GPS 推算标为提取。|
|[76](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L76)|研发|程序来源和版本|逐段核对 SID、STAR、进近及过渡，含同名航点消歧、矢量、断点和跑道变更；不确定时告警。|
|[77](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L77)|研发|76、78|按机型 × 计划/机载/程序周期列新旧、混合、缺失、损坏输入及预期与实际；区分合成支持和实测支持。|
|[78](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L78)|研发|机模公开接口|逐一探测机模及可用读数，拒绝错误机型、迟到回调与旧代缓存；无适配时保持受限通信。|
|[79](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L79)|实测|36、77、80|旧导航组合完成连续一趟；不强制升级，不能静默；不具备发令依据时明确说明限制，不把保护停用计作成功航班。|
|[80](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L80)|实测|MSFS 2024|核对高度、位置、速度、航向、单位和时间戳；断流、换机、重连后旧代读数无效。|

### 4. AI Voice Pro（6）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[109](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L109)|实测|授权豆包和 Windows 设备|同一会话双语收音、真 ASR、TTS 与可闻回放，记录设备/驱动和失败类别，不保留凭据。|
|[110](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L110)|实测|109、118|按既有双语矩阵对 360 条真人样本双人复核，列误接受、漏参、无响应和延迟分位值；未达样本量不外推。|
|[111](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L111)|实测|109、117、118|在 MSFS 2024 飞行中逐席验证双语对话、紧急打断、语音转文字与恢复；无重复播放、无丢失。|
|[117](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L117)|研发|32、33、35、60、76、172、240|验证默认自动控制器确由 Core 发令，独立校验天气、跑道、交通与航路；环境变量、教员模式和语音都不是许可权。|
|[118](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L118)|实测|109|对照原始 final 是否存在及置信度是否可用；无可靠置信度只人工核对，缺参数/不匹配不得自动通过，手工确认单列。|
|[119](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L119)|实测|111、246|在同一 CCA1234 正常跑次关联真实录放、指令、复诵及六席交接记录，不能把独立设备探针拼成全航班。|

### 5. Traffic Pro（5）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[145](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L145)|实测|240|对照游戏中实际 AI 身份、目标编号及消失/复用；记录未知和误判，不凭呼号推断。|
|[146](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L146)|实测|244|获授权两台客户端交叉核对认证身份、可见性、传输和掉线恢复；共享目录不算正式联机。|
|[147](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L147)|实测|145、146|真实高密度连续 8 小时，记录流量、内存、帧时间、丢帧/丢目标和重连结果，不能用加速回放替代。|
|[148](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L148)|审核|交通负责人|#13 仍指向 parallel/i-integration；由原负责人核对与 53201cca 的差异、同步及复测。本分支不改交通分支。|
|[149](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L149)|审核|240、242|独立复核 f6af4de8 到联合候选的来源绑定、断线重连及迟到回调差异；附审查结论，不以 CI 自动代替。|

### 6. Ground Guidance（5）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[171](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L171)|改口径|198、205|依第 8 节，旧 CSV 只能作非运行目录提示；当前地景几何缺项报告缺失，不能手绘或基于 CSV 补全供发令。请负责人修订旧验收措辞。|
|[172](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L172)|改口径|171、218|审批目录绑定核验过的地景身份、指纹和有效期，撤销/到期后立即停用，回滚需匹配；不注册旧混合数据作运行依据。|
|[173](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L173)|研发|207、209、240|Tower 将有效场景跑道与独立实时占用、穿越及交通观测关联；缺任一必需证据时保持等待，复测跑道进出。|
|[174](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L174)|研发|35、172|机位分配、推出、滑出、滑入逐段核准，含路线修改/撤销、等待点、禁区和错误机位拦截。|
|[175](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L175)|实测|174、221|逐场景核对等待线、穿越、起飞、着陆、脱离及滑入轨迹；诊断导出不算引导可用。|

### 7. 其他产品（1）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[180](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L180)|审批|用户决定|#23 的 D1–D7、内容、语言及验收限值待批准；批准后再独立实现和测试，当前不开发、不视为通过。|

### 8. 地景数据（19）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[198](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L198)|研发|调用链盘点|从 Desktop、Ground、Tower 到地图逐个列明设施来源，切断所有指向旧 CSV 的运行决策路径。|
|[199](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L199)|研发|198|保留目录标注 LEGACY_REFERENCE_ONLY，只供名称/ICAO 提示，不向当前地景快照写入。|
|[200](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L200)|研发|198、199|逐类排除旧跑道、滑行道/点、机位、等待点、穿越及拓扑作为后备来源。|
|[201](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L201)|研发|200、205|禁止跨源字段拼接为完整机场；关键字段不全仍须返回不完整。|
|[202](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L202)|审批|213、214、215|先证明隔离与目录、区调和航路无回归；物理删除另需用户许可，本轮不删。|
|[205](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L205)|审核|#27 诊断实现|复核 ActiveSceneryAirportSnapshot 创建路径仅限通过校验的 SimConnect 适配器；快照不自证地景已核验。|
|[207](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L207)|研发|201、205、208|Ground、Tower 和实时地图只接收经核验且当前有效的快照；诊断、历史包和手工预览不能产生实时路线。|
|[208](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L208)|研发|205|缓存键含模拟器版本、ICAO、可核实的地景包、设施指纹和会话代；机场/地景/会话变更立即撤销旧引用。|
|[209](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L209)|研发|207|断线、超时、缺关键字段、第三方包不可核验时报告不支持/不完整；禁用依赖引导，不回退默认场景。|
|[210](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L210)|研发|来源分类|模拟频率/程序在数据层标明 ATCX_SIMULATED；#33 不作为自动换频、扇区边界或真实频率依据。|
|[213](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L213)|研发|207|用同机场互相冲突的两源数据，比较 Ground/Tower 最终输出和地图；只测捕获器不够。|
|[214](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L214)|研发|209|逐项注入失败、部分返回、超时和迟到响应，验证最终消费者不生成路线、穿越或许可。|
|[215](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L215)|研发|201、207|追溯构造器、公开 API 和引用边界；静态/结构测试阻止 CSV 进入快照及设施消费者。|
|[216](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L216)|研发|208|覆盖机场 A→B→A、同 ICAO 换包、重连、陈旧缓存和异步回调，检查旧引导同步撤销。|
|[217](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L217)|实测|205|默认和第三方分别对照游戏实际布局与导出，逐字段列覆盖和差异，缺包明确未测。|
|[218](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L218)|审核|217|独立复核按具体机场、包和版本记录核验状态；指纹相同不等于包身份已证实。|
|[221](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L221)|实测|217、218|ZBAD、ZSJN 各做默认及第三方四种组合，附版本、优先级、导出和截图；不得将一组结论外推。|
|[222](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L222)|审核|213、214、215、216、221|固定同一 SHA，汇集读取器、快照来源、缓存、失效验证、导出、Release、Windows 与实机记录。|
|[223](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L223)|审核|222|#27 保持 Draft，独立评审通过后另等总负责人授权；不自动合并。|

### 9. 联合验收（12）

|原表行|下一步|前置|验证及通过条件|
|---|---|---|---|
|[240](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L240)|审核|#13、#30|复核注册能力、会话代及对象复用；对照伪造新鲜证据、跨来源、重放、迟到回调和重连回归，检查旧 API 拒绝匿名调用。|
|[241](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L241)|审核|148|固定 53201cca，列分支基线、依赖及重复补丁；核对 #24→#25、#26→#29 和 #1–8 对 #9 的重叠，不重复摘取。|
|[242](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L242)|审核|240|对照 f6af4de8 与联合候选源文件和宿主接线差异；已有实现只复核，不以旧 485c121d 的 CI 放行。|
|[243](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L243)|研发|117、174、218|同会话组合自动管制、已审核导航程序、有效地景及新鲜天气/跑道/交通；按第 8 节否决混合 CSV 权威路径。|
|[244](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L244)|研发|具备授权的联机服务|实现服务端身份验证、跨机授权传输、过期撤销和重连；共享文件或同名呼号不能确认玩家账号。|
|[246](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L246)|实测|36、175、241|同一候选上 CCA1234/A320 大兴→济南门到门，逐段含滑出、爬升、巡航、下降点、进近、落地与滑入；不混用旧 CSV。|
|[247](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L247)|实测|243|单独跑旧/损坏导航、遥测过期、ASR/TTS 及交通中断、重连与重启；逐项记录降级、恢复、去重、许可失效。|
|[248](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L248)|排除|范围决定|MSFS 2020 仅保留历史行，按当前用户范围不运行、不报通过，不作为 2024 实测缺口。|
|[249](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L249)|实测|79、119、147、246、247|MSFS 2024 正常航班和各独立故障跑次分别签收；安全停用不能算正常跑次成功。|
|[250](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L250)|实测|110、119|关联 Windows 设备、授权服务、360 条语料统计、双语稳定性和实飞记录，按试前门槛复核。|
|[251](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L251)|实测|测试介质和可信前版获准|干净 Windows 10/11 分别安装、升级、回滚、卸载和核对数据；没有可信前版如实阻塞，不造版本。|
|[252](https://github.com/lzsg158/ATCX/blob/454dca1ff504222cfec2b964e887861b1601ed10/docs/MASTER-DEVELOPMENT-CHECKLIST.md#L252)|审批|其余适用项及独立评审|含全量回归、Windows 冒烟和必要 PR 的已授权合入。核准发布版本、发布者、签名和时间戳，核对最终字节哈希及客户端复验，另获发布批准后方可发布。|

## 只需实机或负责人补的证据

复用 [MSFS 2024 门到门验收记录](MSFS2024-END-TO-END-EVIDENCE.md)、[双语评测表](VOICE-BILINGUAL-ACCEPTANCE.md) 和 [现有发布门槛](DOT-MSFS2024-RELEASE-GATES.md)，不另造一次测试。每份记录写同一候选完整 SHA、UTC、版本、测试人和复核人、结果及脱敏证据编号。**不用提供密钥、原始语音、玩家账号或私钥。**

1. **先决策**：确认 [Cabin #23](https://github.com/lzsg158/ATCX/pull/23) 的 D1–D7；提供获准使用的机型/程序参考和测试条件，试前确定误差、延迟、性能门槛。不能用不明来源配置替代。
2. **Windows + MSFS 2024**：先做两场四组合地景比对和机型/导航读数验证。自动接入可信后，再填 CCA1234 正常全程时间线与独立故障跑次，含六席、垂直管理及断线恢复。现场未具备的地景或机型保留“未测”。
3. **真实语音与交通**：在获准测试端本机配置服务，交双语 360 条汇总及每种语言 60 分钟稳定性记录；另交双端联机、AI 身份、8 小时压力和重连证据。真人语料按原表仍为 0/360，合成不折算。
4. **发布前**：待各功能验证、独立评审和必要合入获批，确认可信前版、签名发布者与受控测试介质；在干净 Windows 10/11 验证安装和回滚，记录签名、哈希及最终复验。缺任何适用证据，保持 Draft，不能将测试包作为正式版发布。
