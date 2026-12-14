# Issue #21 / 10：Windows + 豆包联调单（未实测）

这是 **MSFS 模拟器** 的自愿人工检查，不是现实管制系统。云端交叉编译和合成设备桩不证明服务可用。尚无 Windows 实机、已授权的真实账户或实体录放设备证据。工具不属于自动启动路径，不得在 CI 中执行真实调用。

## 在获准的 Windows 测试机手动运行

1. 安装 .NET 8 SDK，选择 Windows 默认录音和播放设备，开启桌面程序麦克风权限。建议耳机、低音量、安静空间，先用操作系统测试。不要在无关人员讲话时录音。
2. 从账户的安全配置向**当前进程**注入 `ATCX_SPEECH_DOUBAO_ASR_API_KEY`（Realtime ASR 2.0）、`ATCX_SPEECH_DOUBAO_API_KEY`（TTS）和 `ATCX_PROBE_VOICE_ID`（已授权的测试音色，每种语言分别选取）；可选 `ATCX_SPEECH_DOUBAO_RESOURCE_ID`（按账户授权）。不要把值放进提交、命令历史、日志或截图。测试后关闭会话、移除临时变量。
3. 在仓库根目录执行：

```powershell
dotnet build tools/ATCX.VoiceProbe -c Release
dotnet run --project tools/ATCX.VoiceProbe -c Release --no-build -- --preflight
```

预检只枚举设备数量、检查非空配置，不开麦，不联网，不代表凭据和权限有效。返回 2 代表前置条件不足、命令无效或未同意。Linux 下不得把预检当作 Windows 实测。

4. 确认可向豆包发送测试音频和固定合成文本、可承担服务费用，才分别运行：

```powershell
dotnet run --project tools/ATCX.VoiceProbe -c Release --no-build -- --live zh
dotnet run --project tools/ATCX.VoiceProbe -c Release --no-build -- --live en
```

在交互窗口键入 LIVE，等待连接约两秒，读“国航幺两三四”或 “Air China one two three four”，停顿。若连接较慢、未收音，稍后再读一次。每次上限 30 秒。工具使用 WindowsMicrophoneCapture、16 kHz 单声道 16 位 PCM、ContinuousSpeechSession、LiveVoiceRecognitionService、DoubaoRealtimeAsrProvider。首个 final 后停麦并排空；只将固定模拟测试短语通过 SpeechPlaybackService、DoubaoTtsProvider 和 WindowsAudioOutput 播放。无语音、无 final、超时、播放失败等均不得记作通过。返回 0 只代表链路执行完成，1 代表未通过；操作者必须另记左右声道、音量、语言、是否可懂、延迟和回声。**不回读 ASR 文本，不记录原始音频，不改许可。**

5. 用同一版本启动 ATCX 桌面端，分别配置六席中英文音色，开启语音后使用 PTT。检查对讲时麦克风与普通播报不重叠；更换席位时旧回调不再生效；未知置信度只请求重读或文字确认。分别在专用测试环境撤销麦克风权限、禁用播放设备、断开 ASR 或 TTS 服务，核实文字仍可见、计时与飞行事件继续、未确认消息未被误标已听、恢复后不重放旧许可。还原测试环境，用新一轮 PTT 核实恢复。勿用调试日志输出凭据、认证头、设备名称、音频或对话内容。

## 读数边界与记录

- 探针 Capture 为麦克风开始到首帧；Recognition 为发起识别至首个 final（含连接、发声和 VAD）；Synthesis 为合成请求到完整音频；Playback 为调用至播放设备完成；Session 含整轮、排空与清理。阶段可重叠，不能相加估计端到端延迟，也不能由播放完成推断听见或复诵。桌面端应以其自身的 PTT 周期统计为准。
- VoiceDiagnostics 默认仅保留最近 256 条事件（可设 1–4096），顺序号不随换代清零；Dropped 为历史淘汰，Stale 为旧代丢弃。窗口仅统计**当前代**内保留的成功时长（毫秒、最近秩分位数），故障、超时和取消分栏。某阶段最后的非取消结果独立于日志滚动；连接、设备、鉴权故障显示 Unavailable，其他错误为 Degraded，四段均有成功且无未清故障才 Healthy，证据不足为 Unknown。换代清空阶段健康证据。异常类型按可见类型分类，不通过解析服务错误文本臆测具体根因。
- 每次交接记录：提交 SHA、Windows/SDK 版本、驱动版本、服务版本、测试语言、场景、次数、分阶段时延、错误类别、实际听感、文字接管时间、恢复及未通过项。设备运行、服务联调、完整航班和语料测评分别签收。没有证据的项目一律保留未验。
