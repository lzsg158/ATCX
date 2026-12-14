# ATCX

面向 Microsoft Flight Simulator 2020 / 2024 的独立模拟空管客户端。

仅用于模拟飞行，不用于真实航空运行。

## 目标

- 中文普通话与国际航空英语实时语音交互
- 放行、地面、塔台、进近、离场和区调
- SimConnect 只读遥测及可用交通数据
- 确定性管制规则负责许可，AI 不独立签发许可
- C# / .NET 8，Windows 客户端，独立核心与自动化测试

## 状态

开发中的 Windows 训练客户端，优先面向 MSFS 2024。已有 ACC 雷达、只读 SimConnect 接口、航班连续性引擎与中英文训练通话。模拟频率、航路、扇区及高度目标均为训练数据。Windows WPF 离线控件测试已通过，实际机模和外部语音服务仍待联调。

- [六组集成报告、CI 与交付清单](docs/parallel/RESULTS.md)
- [仓库审查与实施计划](docs/FLIGHT-CONTINUITY.md)
- [北京大兴至济南遥墙 CCA1234 双语训练操作与测试报告](docs/CCA1234-ACCEPTANCE.md)
- [分阶段开发记录](DEVELOPMENT_STATUS.md)

缺失、过期或无效数据不得用于签发模拟许可。在线网络初期仅只读接入，不承诺所有网络交通可见。
