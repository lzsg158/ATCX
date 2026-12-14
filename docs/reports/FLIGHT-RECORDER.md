# Flight Recorder · 草稿审核

基线 53201cca5bf3137407d3370c5e059a1d75f63f2c。仅 MSFS 训练事件，不是运行许可、导航资料或事故黑匣子。

- 每个 SimulationControllerDriver 拥有独立 FlightRecorder；首次事件生成起点，最终 Close 后不接收新事件。Tick/Receive 记录机组报告与 ATC 通话的语种、报告席位、阶段、追踪与导航模式、控制权变化、控制器输入结果和通信状态。ClearanceSession 仅在已有状态赋值和 TryReadback 返回时旁路记录，不改变许可判断。未进入 Core 的文本草稿、低置信度或被上游拒绝的语音不算核心复诵。
- MainWindow 的既有附近交通回调传入已转换快照；仅记录 AI、多人、训练、来源未明和陈旧目标计数变化。复用 TrafficAttribution.Fresh，不把附近目标推断为 AI；未知快照与已知空快照不同。没有修改 Work 的 Traffic Pro，尚未完成其真实多源身份和断线联验。
- 训练窗口“保存飞行记录 / Record”导出当前或最近已结束会话。在单调序号下使用相对时间；回拨保留顺序并标记。默认最后 32,768 条，允许 2–65,536 条，超出按最早顺序淘汰并报告 Dropped。非连续全量原始飞参录像；为保护隐私不保存输入内容、音频、账号、呼号、航路文本、设备名或坐标。历史状态没有回写核心的接口。
- 仅显式保存，未保存记录在关闭窗口后丢失，非断电恢复。文件为 ATCXREC1 + SHA-256 + 规范 JSON，最长 32 MiB。校验和检测意外损坏，不证明签名或来源。旁路导出在后台写入同目录临时文件再替换；未加密，使用受控目录。
- 验证命令：dotnet build ATCX.sln -c Release；dotnet test ATCX.sln -c Release --no-build --filter FullyQualifiedName~FlightRecorderTests；dotnet test ATCX.sln -c Release --no-build。专项使用离线 CCA1234、真实训练核心入口、受控交通样例，覆盖权限、退化、顺序、容量、异常版本和损坏归档。Windows 文件对话框、真实 SimConnect 及 MSFS 2020/2024 尚待验收。
