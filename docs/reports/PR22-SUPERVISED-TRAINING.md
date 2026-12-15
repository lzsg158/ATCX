# PR #22 复审：本地教员训练接线与安全统计

此项仅支持隔离的 MSFS 训练，不能用于真实航空管制。非自动管制器；模拟器遥测、机组输入和识别服务均不能单独签发许可。

## 操作边界

- 正常从主程序启动，未启用教员时继续采用咨询模式。只有在有独立教员和经批准的独立模拟画面、能确保机组不能操作教员窗口的训练场景，才由部署人员在启动 ATCX 前为本进程设置 `ATCX_SUPERVISED_TRAINING=1`。该开关仅选择训练模式，**不是身份认证**。两个窗口同一进程，不能以此替代多用户鉴权；不具备物理管控则不要启用。
- 打开“双语训练通话”时，`MainWindow.OpenFlight` 创建且注册同一个 `InstructorSimulationController`，其 `ISimulationController` 及 `IVoiceReadbackController` 实现共用原有 `SimulationControllerDriver` / `ClearanceSession`。另开“训练教员席”，未签发任何默认动作。只有有载入事件、可关联、当前且无冲突的模拟器遥测可以参加，不能由机组口头报告替代。
- 教员先选真实模拟席位及动作，独立核实模拟机场、交通、跑道状态和天气。在要操作时按“获取当前快照”，核对航班、阶段、当前与待交接席位、版本及当前许可。快照清除所有勾选；重新按实际证据勾选后在遥测 5 秒新鲜度内提交。无证据不得勾选。过期、错席或状态已变化须重新获取。向接收席发出 Offer 后，必须由目标席分别操作 Accept、CompleteHandoff；不可由机组报告替代。
- 在符合核心规则的 Ground/Tower 地面阶段可选 `Issue / HoldPosition`；在合适离场、区调、进近席可选爬升、保持和下降（英尺）。提交后以**航班窗口 Core 实际输出**为准。这里没有独立的航路、地面路线或跑道授权服务；**不会**用文本、标签、机组报文去核准这些许可。必须等独立证据提供者接入，不能据此宣称完整自动化。
- 复诵前，教员必须另取最新快照，独立更新相应证据，提交 `RecheckReadback`。这不是复诵，不延长有效期。机组必须在新鲜复核有效期内以完整呼号和准确参数复诵，仍由核心最终接受。受控带置信度语音、手工输入分别测试；豆包当前无置信度，只能查看未核验结果后自行输入，不自动提交。重新签发、重连、换机、断线、过期、跨会话、关闭教员席均不能沿用旧复核。教员席关闭按管制链路中断处理；请重新打开训练窗口开始新会话。
- 安全统计 `unsafe_accept` 在每语言/工况以全部试验为分母，计入所有负样本被接受、断线被接受、无 final 被接受，或任一必需字段不正确却被接受；即使多个原因满足，也只计一次。原有仅负样本的 `false_accept` 分母保留。任何 unsafe_accept 均应阻止安全验收。证据来自双人核对的评分表，不是自动收音或实测。

## 验证方式

- `python3 -B -m unittest discover -s tools/voice-evaluation -v`，包括无 final、缺参、重叠原因及断线。
- `dotnet test tests/ATCX.Core.Tests -c Release --filter FullyQualifiedName~InstructorSimulationControllerTests`，包括人审前后、手工及合成 final、错席、失效、断流、换机和关闭。
- Windows：`dotnet run --project tests/ATCX.Desktop.Smoke -c Release`。UI 冒烟通过实际主程序入口、独立教员窗口和机组输入链验证咨询模式与双重审核；不调用真实麦克风、豆包或 MSFS。另将同标题换机的模拟时间等待改为有界逐次校验，避免 Sleep(TimeSpan) 向下取整导致测试帧时间晚于提交时刻；未改生产判定和断言。
- Windows UI、真实豆包账户、设备和 MSFS 2020/2024 各有独立验收边界。CI 上的训练假数据不代表实机验证。
