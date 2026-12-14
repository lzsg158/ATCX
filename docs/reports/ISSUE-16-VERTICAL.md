# ATCX Issue #16：垂直管理第二轮交接

模拟训练专用，不发实际运行许可。开发分支 `feature/dot-vertical-management` 从 PR #15 固定提交 `35430794db6351d9e0246ca9e37634fa400d833f` 派生；Draft PR 以 `feature/dot-atc-core` 为目标。未修改父分支、main、原集成分支、规划分支或总清单，没有合并操作。

从总开发规划版本 `3d8cf7bf70c608710b227d9ed38482ed5fdcd218` 只复制 `CruiseAltitudeMonitor`、`AltitudeClearanceManager`、`AircraftVerticalPerformanceModel` 及对应测试，保留 [来源提交及导入记录](https://github.com/lzsg158/ATCX/commit/e64426a12fbbd3a7ac98f22c69e6c78a8c7dc790)。未并入该分支的总清单或 CI；专用 CI 在当前分支配置。

## 使用边界

- 模拟许可只有一个权威：当前签发端及有效转移后的结构化 `ClearanceSession`。高度管理器是内部核对投影、非独立发令方。历史恢复保留审计和 ID 水位，不恢复旧指令或复诵。
- `FlightAutomation.EvaluateVertical` 与 WPF 监控条显示模拟参考。宿主可显式提供帧绑定的可信数据；没有默认实机提供方，不能从计划、标签或未核验输入发出指令。旧帧和关联不匹配不用于建议。
- TOD 距离是从目的地向回量的估算距离，按当前遥测及明确的性能数据重算。实测地速不重复叠加当下的风；未来沿航迹风变化是另一个预测量。没有有效计算就不显示虚构时间。默认不认可未核验外部性能库。
- 过点限制需要可追溯独立来源及匹配航段、AIRAC、单位和有效期。速度限制用 IAS，不以地速代替。合成测试栅格和程序均不是实际 A320/B737 或中国机场数据。
- 交通复用 PR #15 快照覆盖及 CPA。未完整核验时仅保留可观察告警，不能把缺失速度当零、也不能生成模型解脱许可。
- MSFS 2020/2024 实机、真实机模/导航数据的授权和校准、真实交通和气象/程序源，以及最终总开发合并与勾选均未验收。

## 逐项证据

| 项目 | 提交 | Release 专项 | 验证内容 |
| --- | --- | --- | --- |
| 1. 巡航高度监控接入 | [`09cd1076`](https://github.com/lzsg158/ATCX/commit/09cd1076f91e63e1553baee6480ff8f8cc4954a6) | 20/20 | 复用 CruiseAltitudeMonitor，由有效许可而不是计划巡航高度判定偏差；测试 ±300 ft 边界及遥测恢复。 |
| 2. 许可唯一权威、审计和恢复 | [`55b1ebee`](https://github.com/lzsg158/ATCX/commit/55b1ebee8fbdf132dfd5bc05e0134fcea3e57ea7) | 112/112 | AltitudeClearanceManager 仅在会话内部做核对；覆盖复诵、修订撤销、过期、旧消息、倒时钟、审计及断点恢复。恢复不会复活许可。 |
| 3. 机型性能与可追溯数据 | [`75b8e3b6`](https://github.com/lzsg158/ATCX/commit/75b8e3b653f4941d590af6e958d41fa37b5bf629) | 21/21 | 复用原性能表；验证来源、授权标记、单位、机型和完整覆盖，用真实输入地速而不叠加同一段风，无可核实数据时不编造性能。 |
| 4. TOD 场景变化重算 | [`c9b681f6`](https://github.com/lzsg158/ATCX/commit/c9b681f6cf6e5487fd993ee9b5de17c9a2272afa) | 12/12 | 根据航路版本、目的地、导航/性能版本、高度、速度和风重算；只有算出结果才显示时间，估算不构成许可。 |
| 5. 已核验 STAR／进近限制 | [`c7876c71`](https://github.com/lzsg158/ATCX/commit/c7876c71ac589fe1c3df371eaee0852615ac30f0) | 36/36 | 只接受明确 FT／IAS KT、匹配航段及已核验来源；冲突、过期及新旧 AIRAC 不匹配时不猜测限制值，继续报告与协调。 |
| 6. 下降许可与高度／速度符合性 | [`84231f3d`](https://github.com/lzsg158/ATCX/commit/84231f3d51e8caf21b4432fe21ef74a9c8e42c87) | 23/23 | 侦测未许可下降、低于下限及已核验过点限制超限。遥测、IAS、数据版本或许可失效时明确提示重新协调。 |
| 7. 垂直冲突与可信交通 | [`8932c3d3`](https://github.com/lzsg158/ATCX/commit/8932c3d348a002cae754fabd085d21fb2a3e2660) | 10/10 | 复用 CPA 和完整交通快照，覆盖水平 CPA 前后发生的垂直冲突。无可信覆盖或速度不完整时只保留观察告警。 |
| 8. 复飞垂直重置 | [`89553c47`](https://github.com/lzsg158/ATCX/commit/89553c470197429d14a9ae0d00507eab899ac6c7) | 3/3 | 旧下降许可和剖面不恢复；需要新的进近复核、签发及复诵才能重入。 |
| 9. ACC／Approach 垂直管制权移交 | [`7e6a088d`](https://github.com/lzsg158/ATCX/commit/7e6a088dd7db0badba5720c1361d284d73516f40) | 16/16 | 复用显式接受/完成；签发、修订和撤销等核对本次席位及扇区身份，不重戳旧消息。 |
| 10. CCA1234 全航班合成联动 | [`b927ed74`](https://github.com/lzsg158/ATCX/commit/b927ed745e4fd8fab5f5ebe6372629b96c2334a9) | 6/6 | 六组从爬升经巡航、TOD、下降、进近、复飞和重新落地；验证新旧／混用／缺失数据、断流、许可修订及撤销，桌面监控不自行发令。 |

最终 Dot 云端 .NET 8 Release 全量 **695/695**（0 警告、0 错误、0 跳过）；组合专项 **154/154**。Windows WPF 冒烟项目交叉编译通过，不等同于 Windows 运行。在桌面可显式保存历史高度审计；恢复只走已登记宿主的可信档案通道，不恢复有效许可。GitHub 远端 CI 以最终提交实际运行结果为准，不能以云端 Linux 结果代替。
