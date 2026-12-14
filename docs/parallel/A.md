# A 组 · 训练飞行连续性

基线 a1a0ae0。原有十二个阶段、离地和接地确认、短航段、单源切换、中断起飞、报告及 60 秒联系继续沿用。审查发现上一版复飞返回爬升后会重用原离场训练高度，巡航中的等待可能被下降帧误判，且没有跨会话恢复机制。

## 改动与接口

- `src/ATCX.Core/Continuity/FlightContinuityEngine.cs` 提供 IsHolding、Unable 和 InGoAround。等待、无法执行和复飞期间继续按时联系，停止自动推进及原有高度提示。退出等待或恢复正常后重新积累遥测证据。复飞后允许显式重新报告进近。未生成等待航线、高度、许可或复飞程序。
- `src/ATCX.Core/Continuity/FlightDialogue.cs` 的 Vocabulary 和 Receive 同步增加“进入等待 / established in hold”“退出等待 / leaving hold”“无法执行 / unable”“恢复正常 / resuming normal operations”。保持 E 组现有语音入口。等待点与空中等待独立。
- `src/ATCX.Core/Continuity/FlightCheckpoint.cs` 是进程内不可变快照。原会话 Capture(now)，新会话在首次联系之前可先送入实时样本，再调用 TryResume(checkpoint, now, confirmed)。仅在明确确认、航班四字段相同、时间顺序有效、未到位、无实时冲突且地空状态相符时恢复。无遥测时按机组确认并继续报告。成功后调用 Tick。快照不携带旧遥测、训练目标、计划、导航验证或许可，宿主须重新核对来源。
- `tests/ATCX.Core.Tests/FlightRecoveryTests.cs` 为独立自动化测试，覆盖双语暂停、断流及恢复、乱序、复飞后重新进近、快照误用、塔台等待点恢复。构建与测试结果见总报告的 A 组 CI。

范围限于训练会话。未实现持久化恢复、跨进程恢复、具体机模验证或真实程序引导。宿主需显式接入恢复操作。未测试 MSFS、真实识别器及话音播放。
