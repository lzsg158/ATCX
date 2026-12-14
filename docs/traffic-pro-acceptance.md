# Traffic Pro 交接与实机验收

2026-12-15 · Work · [草稿 PR #13](https://github.com/lzsg158/ATCX/pull/13) · 只供 MSFS 仿真训练

**实机验收仅限 MSFS 2024，尚未执行。** 最新[来源认证契约](traffic-evidence.md)适用于本 PR，以下联合测试记录为此前阶段。 保留 PR 的原目标 parallel/i-integration 和原有会话隔离。独立分支 test/traffic-pro-53201cca 在固定提交 53201cca5bf3137407d3370c5e059a1d75f63f2c 上组合测试。没有修改集成分支。该副本保留导航的换机代次、GPS、TITLE 和请求重建，保留垂直监控与冲突复核，同时向 SimulationFrame 传递当前持有管制权席位的只读交通视图。正式集成时请检查该副本与目标基线的差异，尤其是同一窗口、SimConnect 和桌面测试入口的重叠改动。不能直接把两份原始文件互相覆盖。

## 已验证的阶段

|阶段|提交|交通专项|Release 全量|证据|
|---|---|---:|---:|---|
|原生 AI 状态及身份复用|6c8cfcff|30/30|335/335|[Actions](https://github.com/lzsg158/ATCX/actions/runs/49360138377)|
|自愿参与的多人共享|98601b56|33/33|338/338|[Actions](https://github.com/lzsg158/ATCX/actions/runs/49360568537)|
|并发、重连、内存回收|6523121a|36/36|341/341|[Actions](https://github.com/lzsg158/ATCX/actions/runs/49360771542)|
|六席与许可条件|3f2574b4|43/43|348/348|[Actions](https://github.com/lzsg158/ATCX/actions/runs/49361153396)|
|混合交通接近与预测|11b7fb4d|50/50|355/355|[Actions](https://github.com/lzsg158/ATCX/actions/runs/49361677062)|
|实机计数器及残缺扫描|34aa1d49|52/52|357/357|[Actions](https://github.com/lzsg158/ATCX/actions/runs/49362411465)|
|联合基线与计数器|ab62312f|52/52|861/861|[Actions](https://github.com/lzsg158/ATCX/actions/runs/49362439973)|

专项包含在全量内。后续对象号复用加固提交及联合回归的 SHA、Windows 作业和结果见 [PR 会话](https://github.com/lzsg158/ATCX/pull/13)。Windows 作业实际运行 WPF 控件与训练事件，仅使用离线输入。并发测试在 8 个来源下同时送入 4,096 个目标，另有 100 轮重连竞争、14,400 轮两秒模拟步进以及旧引用回收检查。该测试没有测量八小时真实运行中的进程内存或画面帧率。

## 功能边界

- 原生目标使用同轮请求、对象号、ATC ID 和受支持的 [AI TRAFFIC STATE](https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simvars/miscellaneous-variables/)。仅有模型、外观、呼号或非本机标记时保持未确认。AI 状态是模拟器报告，注入交通可能也有 AI 状态。缺少 ATC ID 时显示 OBJ-编号。无法区分扫描间隙内完全同号、同呼号、同机型且运动连续的替换。
- 本机和附近数据分开处理。重连或观察到同号对象换身份时，旧关联的外部位置退回独立来源编号，须重新提供关联。缺失、过期、未来时间、不可信分类和异常运动会限制预测。原生真航向近似地面航迹，风、时差及转弯会影响 CPA。未获得完整覆盖时不能据此认定航路或跑道安全。AI 与多人身份冲突会降级，不能用同位置或同呼号猜测为同机。
- 飞行阶段使用原有 FlightContinuityEngine 的席位和等待点提示，进入 AtcEngine 的交通条件只能收紧。FlightContact 不改变席位所有权。真实授权、复诵、移交和跑道状态仍由原模块独立验证。当前 PR 的目标分支没有新版 SimulationControllerDriver，联合副本单独验证控制器接收交通信息。
- 仿真显示范围取放行 3、地面 5、塔台 15、离场与进近 60、区调 110 海里。最多对本机和最近的 95 个合格目标做两两预测，超限时显示降级。雷达限画 32 条高优先级冲突线。范围、速率与跳变筛选都是可复审的仿真假设，不能用作真实间隔标准。单次过大跳变后须有新的连贯观测。未配置扇区也可显示接近提示。

## 多人联测

[MSFS 开发支持的说明](https://devsupport.flightsimulator.com/t/multiplayer-traffic-not-ai-incorrect-values/17557)提示原生接口无法提供完整公共多人目标。本次采用自愿共享，每台计算机的 ATCX 读取约定参与者的独立文件。不会枚举公共大厅、读取玩家账号或验证真实姓名。房间的访问权限决定可信边界，文件不带独立签名。只在受控的私有共享目录使用。为每名参与者设置不同的目录写入权限。若无法确保参与者可信，请保持关闭。

在两台已同步 UTC 时钟的 Windows 电脑上，将同一私有目录挂载为本地可读写的 T 盘。以下示例由 A 端在启动 ATCX 前执行，B 端调换 A 与 B。路径按实机环境替换。

```powershell
$env:ATCX_TRAFFIC_ROOM = 'T:\FlightRoom'
$env:ATCX_TRAFFIC_PEER = 'A'
$env:ATCX_TRAFFIC_PEERS = 'B'
$env:ATCX_TRAFFIC_LOG = '1'
# 仅在同意分享本机遥测后启用下一行
$env:ATCX_TRAFFIC_SHARE = '1'
dotnet run --project src/ATCX.Desktop -c Release
```

名单支持用逗号分隔的 1 至 128 名其他参与者。未指定 ROOM 时关闭。未启用 SHARE 时只读。启用后会在该目录覆盖本机对应的 atcx-A.json，内容包括参与者代号、UTC、ATC ID、模型、坐标、高度、速度、航向及垂直速度。退出后最后一帧可能保留在磁盘，联测后按房间约定清理。接收端不延长原时间，位置超过 6 秒消失。已配置的参与者缺失时，MissingPeers 增加并触发席位和雷达降级。缺少可分享的本机标识时不生成虚构玩家。关闭在线端、共享目录断流和模拟器断线是三种不同事件，须分别测试。

## 证据采集与判定

环境变量 ATCX_TRAFFIC_LOG 设为 1 后，桌面程序每 5 秒向 %LOCALAPPDATA%\ATCX\TrafficLogs 下的独立 JSONL 文件写一次汇总，默认不写。记录 UTC、实际经过秒数、客户端创建和关闭次数、遥测与批次回调累计数、完整扫描标记、各类目标数、最长观测年龄、托管堆、专用字节与工作集。日志不含呼号、坐标或身份，不自动证明真实联网、版本或通过验收。客户端创建次数包括连接尝试，元数据补发也会产生回调。必须配合实际模拟器画面和独立对照。

|检查项|MSFS 2024|要求的证据|
|---|---|---|
|安装和连接|待测|Windows、MSFS、SimConnect DLL 版本，ATCX SHA 与开始时间|
|AI 与合作联机|待测|已知 AI 和第二台电脑对照，核对机型替代、身份变化、不可见与恢复|
|重连与延迟|待测|中断原生连接而保持多人更新，再中断多人，验证旧帧不复活且新帧可恢复|
|六席全航班|待测|CCA1234，A320，ZBAD 至 ZSJN，记录接近、复飞、交接和降级，确认没有越权许可|
|长时间及峰值|待测|建议连续 8 小时，记录起止时间、峰值密度、日志间隙、内存趋势和窗口响应|

对照每次中断与恢复前后的 UTC、回调增长和目标数。出现旧数据确定性告警、无故丢失其他来源、持续内存增长、长时间无刷新、崩溃或无响应时记录复现步骤并暂停验收。未获得MSFS 2024 实机及真实联机证据前保持草稿。
