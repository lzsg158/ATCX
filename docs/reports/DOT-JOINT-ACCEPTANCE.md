# ATCX §9 — 联合验收候选审核报告

本变更仅进入 `integration/dot-joint-acceptance` 独立草稿，不修改 main、PR #20、Work Traffic 或项目总清单，也不合并任何 PR。仅用于 MSFS 模拟；涵盖合成训练行为，不是现实航空管制系统。

## 固定输入、可审核交付

| 范围 | 独立交付 | 固定版本 | 实际已执行 CI |
|---|---|---|---|
| Core / Vertical / Navigation | [PR #20](https://github.com/lzsg158/ATCX/pull/20) | `53201cca` | [Linux Release、Windows WPF](https://github.com/lzsg158/ATCX/actions/runs/49348564973) |
| Voice | [PR #22](https://github.com/lzsg158/ATCX/pull/22) | `a59b815e` | [Linux Release、Windows WPF](https://github.com/lzsg158/ATCX/actions/runs/49360363138) |
| Ground | [PR #10](https://github.com/lzsg158/ATCX/pull/10) | `a12c50d2` | [Windows Release](https://github.com/lzsg158/ATCX/actions/runs/49360563470) |
| Work Traffic 既有交付 | [PR #13](https://github.com/lzsg158/ATCX/pull/13#issuecomment-7709852873) | `34aa1d49` | [Work 原提交 Linux/Windows CI](https://github.com/lzsg158/ATCX/actions/runs/49362411465) |
| Recorder / Replay | [PR #26](https://github.com/lzsg158/ATCX/pull/26) / [PR #29](https://github.com/lzsg158/ATCX/pull/29) | `26499a24` / `02f39a99` | [Recorder](https://github.com/lzsg158/ATCX/actions/runs/49360234107) / [Replay](https://github.com/lzsg158/ATCX/actions/runs/49360413930) |
| Settings | [PR #28](https://github.com/lzsg158/ATCX/pull/28) | `ee1baaaa` | [Linux Release、Windows WPF](https://github.com/lzsg158/ATCX/actions/runs/49360356912) |
| 数据治理 | [PR #27](https://github.com/lzsg158/ATCX/pull/27) | `dabd3557` | [Linux Release](https://github.com/lzsg158/ATCX/actions/runs/49360279933) |
| Installer / Packaging | [PR #24](https://github.com/lzsg158/ATCX/pull/24) / [PR #25](https://github.com/lzsg158/ATCX/pull/25) | `d95c1e82` / `8a94d062` | [Windows 安装生命周期](https://github.com/lzsg158/ATCX/actions/runs/49359854968) / [Windows 候选包](https://github.com/lzsg158/ATCX/actions/runs/49360113828) |
| Cabin | [PR #23](https://github.com/lzsg158/ATCX/pull/23) | `da35c561` | 仅规格草稿，待批准后实现，不作为候选功能 |

Work Traffic 当前纳入最新版已正式交接的实机验收准备阶段，含原生 AI、默认关闭的合作式多人目录、离线压力、六席交通与降级告警边界、残缺扫描降级和默认关闭的耐久计数；不算真实长时间运行，不把其后续功能或真实在线交通验收记作完成。此分支只消解其与当前集成基线的接线冲突，不重造 Traffic Pro，也不写 Work 的分支。

## 共同文件冲突及授权边界

- 主窗口合并六席语音配置、独立监督教员窗口、地面图及双语会话；保留 SimConnect 来源代次/迟到防护。连接释放时同时撤销当前交通会话、清空本机地面图、撤销本机飞行观测：不是全局清空，外部有效源继续可见。交通使用原共享 TrafficPicture，记录器只读聚合计数。
- 原生 SimConnect 地面、导航和交通合并时，身份数据定义与 GPS 分开；本机身份跟随来源换代重发，旧回调不能被换代重标记。保留未知垂直率为未知，不补为零。保留 Work 的交通采样、单位及快照安全测试，测试桩从已注册定义读取编号而非硬编码。
- RadarWindow 保留原会过期的冲突审查与共享雷达；WPF 冒烟同时调用原始导航代次、冲突、双语通话、教员、回放及交通生命周期测试。
- 地面图的独立认证目录仅可显式注册；使用同一 SHA-256、地区、机场、版本、AIRAC 及有效期/许可判据。未注册时无真实包可启用。已验证的地面滑行许可或跑道状态只能来自既有 Core 许可及安全门；普通模拟/真实豆包无置信度路径仍为咨询及人工文字核对。
- 安装器与发布包仍是候选、非发行；校验策略不使用签名私钥。本轮没有生产签名、发行或用户设备安装。

## 云端实际验证

- .NET SDK 8.0.408 Release：0 警告、0 错误；**1215/1215**，0 跳过。
- 联合与 Traffic 专项 **62/62**，其中原合成联合 **16/16**：CCA1234 / A320 / ZBAD→ZSJN **14** 组双语门到门，覆盖跑道等待、起飞、爬升、巡航、下降、进近、复飞、着陆和滑入、六席，及新旧/混合/缺失/损坏计划。合成航班中串联地面建议和共享交通断开与恢复，并保留 ASR/TTS 故障、文字接管、过期复诵、空地许可联动断言。另有 **2** 组在同一场景同时验证地面拒绝过期数据、模拟器/交通源变化、文字接管、旧 ASR 排除及不产生许可。
- Python：评分器 **6/6**（含无 final 与关键参数不匹配的 unsafe_accept），安装策略 **5/5**，打包自检 **8/8**。Linux 上完成 Windows 冒烟项目交叉编译；候选本身是否在 Windows 运行须查本分支最终 CI。
- GitHub Actions 成功与否以本候选固定 SHA 的实际作业和日志为准。安装、签名及干净 Windows 客户端不得由 Windows Server Runner 的结果替代。

初版云端 1186/1186，但首个 GitHub Linux 作业重现原适配器 100 ms 时间窗偶发失败。候选增加可注入读取时钟，默认仍为系统时钟，未放宽生产有效期；同一测试固定时钟，先验证已选择有效适配器，再推进 101 ms，确保回退到机组报告。最终候选需重新跑实际 CI。

## 仍需验收或批准

1. Cabin 详细规格，未进入代码或候选。
2. 四地区真实权威几何、航路、程序与扇区的数据许可、完整覆盖、获准审核服务；现有 34 检索条目并非获准数据，没有发布真实资产。
3. 获准真实豆包账户及 Windows 音频设备；真实置信度、准确率、端到端时延及 360 条真人语料（已测 0）。教员与飞行员职责分离的实地验证，普通 ASR 未经人工确认不会授权。
4. **Work 待复核：** 在离线单独审计中，外部源的显式旧对象链接未更新，原生对象号同一呼号复用后仍被归类为原多人来源。新目录共享不使用该链接；在联合候选的 Desktop 外部接入边界也明确剥离链接并隔离显示目标，真实身份不得由此推断。已加回归，确认旧链接不再污染原生 ID，独立来源仍可显示。未改 Work 代码，建议总开发负责人把此边界交原模块修复；同时核对目录 ACL 和最后一帧文件留存，默认不共享本机。
5. 真实 MSFS 2020/2024 CCA1234 门到门路线、原生 DLL/数据源、多人流量/跑道图核对，及干净 Windows 10/11 客户端、生产签名、正式发布。保留全部草稿，等总开发负责人审核。

Work 六项已书面交接，真实 Microsoft Flight Simulator 2020/2024 长时间运行仍不可声称通过。验收用计数诊断只由明确选择启动，未记录身份、坐标或通话；残缺批次不会冒充完整覆盖。
