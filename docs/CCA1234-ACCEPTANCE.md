# CCA1234 双语训练验收

> 此文保留首轮结果。最新验收矩阵、Windows 检查、SimBrief 在线查询与机载快照接入见[并行集成报告](parallel/RESULTS.md)。

北京大兴 ZBAD → 济南遥墙 ZSJN，A320。仅供模拟训练。测试采用虚构的场景几何、模拟航路、频率、扇区、训练目标与时间跳转。两场标识描述验收场景。合成航迹不飞越实际机场，不能据此判断真实航路符合性、间隔、飞行性能或机模兼容性。

## 复现路径

在有 .NET 8 的开发环境执行以下命令。测试与产品代码一同保存在 PR #2。CI 在 Ubuntu 上构建 Windows 目标，并运行跨平台测试。阶段记录见文末。

```sh
dotnet restore ATCX.sln
dotnet build ATCX.sln -c Release --no-restore
for suite in FlightContinuityTests TelemetryIsolationTests FlightDialogueTests Cca1234AcceptanceTests; do
  dotnet test tests/ATCX.Core.Tests -c Release --no-build --filter "FullyQualifiedName~$suite" || exit 1
done
dotnet test ATCX.sln -c Release --no-build --verbosity normal
```

## 桌面端走查

打开「双语训练通话」，确认四个航班字段。可选填两个训练目标，单位为英尺，下降目标必须低于巡航目标。不填时不会虚构高度或自动判定巡航。按「开始航班」，输入、下拉选择或单次收音。默认只显示文字。Windows 识别需要所选语言的本地识别器和可用的默认麦克风，固定词汇识别有误识别风险。勾选豆包播报会把管制文本发至外部服务，可能产生费用，需要用户配置密钥和席位音色。缺少对应音色时继续文字，不使用其他席位。

计划为可选本地 JSON。当前只读取 origin.icao_code、destination.icao_code、general.airac 或 params.airac。机载周期及缺点由用户标记。未连接 SimBrief 在线服务或专用 FMS。以下仅为解析测试数据。

```json
{"origin":{"icao_code":"ZBAD"},"destination":{"icao_code":"ZSJN"},"general":{"airac":"2001"}}
```

周期相同只代表标签匹配。起讫点不一致、周期冲突、缺点、解析失败或无计划时，不执行依赖程序的推断。没有一条回放依赖真实跑道、机场地面路线或进离场程序。

|席位|普通话报告或请求|English|应观察到的行为|
|---|---|---|---|
|放行|请求推出|request pushback|仅确认请求，尚未推出|
|地面|正在推出 → 推出完成|pushing back → pushback complete|等待滑行报告|
|地面|正在滑出|taxiing out|保持滑出阶段|
|塔台|到达等待点 → 请求起飞|at holding point → request takeoff|转入塔台通话，未签发许可|
|塔台|开始起飞滑跑|rolling|提示报告离地，条件满足时预告训练目标|
|离场|已离地|airborne|可由连续离地爬升帧触发|
|区调|进入巡航 → 请求下降|established in cruise → request descent|请求不推进阶段，预告可用的训练下降目标|
|区调|开始下降|descending|可由持续下降帧触发|
|进近|开始进近|on approach|等待最后进近或复飞报告|
|塔台|最后进近|on final|不推断跑道空闲|
|塔台|已接地|touchdown|可由连续地面帧触发|
|地面|已脱离跑道|runway vacated|滑入，等待到位|
|地面|已停稳到位|parked|新鲜地速仍大于 1 kt 时拒绝到位，确认后停止定时联系|

可另测「中断起飞 / rejecting takeoff」「复飞 / going around」。手动报告仅更新训练状态。实际起飞、落地及滑行许可、指定跑道、调频、机位分配均不由这条链路执行。

## 故障矩阵与证据边界

- 七组全程合成回放覆盖相同的较新标签、相同的较旧标签、新旧交叉两个方向、同周期缺点、计划损坏但机载有标签、双方缺失。每组覆盖 12 个阶段、6 个席位、无 COM、爬升时断流、定时联系、恢复、ACC 虚拟几何、双语词汇之一和内存语音替身。两组补充回放完全没有模拟器与计划，分别使用 A320 标签及未知机型标签。
- 通用遥测 5 秒后过期。飞行员报告模式保留阶段，无新事件时每 60 秒提示一次。自动离地、下降和接地需要至少三帧不同的有效样本且跨度至少两秒。自动巡航要求用户设置的目标高度附近持续平飞至少 15 秒。以上均为训练策略。桌面端接入通用 SimConnect，第二机模适配输入只在测试中注入。
- 语音及解码测试不打开麦克风、不调用真实 TTS、不加载 SimConnect.dll。计划读取有超时和大小限制。单个数据源异常可降级，但进程崩溃、UI 卡死、系统休眠、原生库崩溃及数据源持续返回看似有效的错误值不能据此排除。
- 未执行 Windows / MSFS 2024 实飞。下一轮记录系统和机模版本、实际新旧 AIRAC、导入文件格式、模拟器时间及 UTC 通话日志。分开验证干净环境安装、DLL 可用性、飞行全程、故障重连、六席双语识别与播放延迟、误识别、取消、反复复飞、落地滑行，并在四地区分别抽样。保留失败日志，未通过前保持草稿。

## 按阶段核对的 GitHub Actions 日志

以下为各次提交的全量测试数。相邻行包含同一批历史测试，不可相加。阶段报告中的通过只适用于所列代码和环境。

|阶段|提交|结果|覆盖|
|---|---|---|---|
|0|12b6692|[112/112](https://github.com/lzsg158/ATCX/actions/runs/49171344883)|复核接管基线|
|1|3eec435|[124/124](https://github.com/lzsg158/ATCX/actions/runs/49171532814)|连续性、计划标签、异常与恢复|
|2|e147b1d|[128/128](https://github.com/lzsg158/ATCX/actions/runs/49171685171)|只读遥测解码、可选源隔离、CSV|
|3|10f744c|[136/136](https://github.com/lzsg158/ATCX/actions/runs/49171867268)|双语意图、音色、超时和取消|
|4|007d0ba|[136/136](https://github.com/lzsg158/ATCX/actions/runs/49172066013)|桌面编译与既有自动化回归|
|5|dbb93c1|[145/145](https://github.com/lzsg158/ATCX/actions/runs/49172293830)|七组含遥测的回放与两组纯报告回放|
|5 补测|0e5a8f6|[148/148](https://github.com/lzsg158/ATCX/actions/runs/49172442639)|地面流程、切换数据源、目的地检索和整合回归|

按最后一次代码提交的日志核对，Release 编译 0 警告、0 错误。FlightContinuityTests 13 项、TelemetryIsolationTests 4 项、FlightDialogueTests 9 项、Cca1234AcceptanceTests 9 项，其他测试 113 项。各测试类由同一个 CI 作业执行。Windows 实机验收仍未执行。
