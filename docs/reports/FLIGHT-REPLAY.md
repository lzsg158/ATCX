# Flight Replay · 草稿审核

依赖独立的 Flight Recorder 分支及 ATCXREC1，不依赖 Voice 或 Traffic 专项。仅供 MSFS 离线训练回顾，不是可写入的会话恢复工具。

- 在 Flight training 窗口选择“事件回放 / Replay”打开手动保存的 .atcxrec。另开离线事件表，支持播放/暂停、复位、单步、时间轴定位、选择历史事件、导出诊断 CSV。损坏、格式不兼容及过大记录拒绝载入，不改变当前航班。
- 时间位置使用记录的相对 tick。跳转到某时刻选择不晚于目标的最后一项；早于保留窗口时不虚构起始状态。单步逐条查看同时间事件，连续推进按原序返回所有新事件，保留 Dropped 和时钟回拨标记。
- 诊断 CSV 使用固定字段及与地区无关的数值，不含会话 ID、账号、原始语音、通话文本或位置。不可作为许可来源，不能重播音频、驱动 MSFS 或恢复历史许可。回放的是操作事件，非驾驶舱视频、轨迹飞参或真实管制记录。
- 使用 dotnet build ATCX.sln -c Release 和 dotnet test ATCX.sln -c Release --no-build --filter FullyQualifiedName~FlightReplayTests 复验，另跑无筛选全量测试。专项覆盖时间跳转、同刻事件、记录上限前的缺口、故障归档、匿名导出、时序隔离及空记录。Windows 交互、真实长航班采样及 MSFS 实机均需另验。
