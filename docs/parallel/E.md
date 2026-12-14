# E 组 · 双语收发

## 审查与接口

基线 a1a0ae0 的 Windows 单句识别只加载固定短语，未包含呼号和变体。低置信度判断未覆盖非有限数。FlightVoice 的超时从调用者返回任务后才有机会接管同步阻塞，旧音频的取消依赖界面调用者。

- `src/ATCX.Core/Continuity/PilotSpeech.cs` 新增以现有 FlightDialogue.Vocabulary 为准的封闭词表。PilotSpeech.Vocabulary(language, callsign) 生成本机呼号和单句选择，PilotSpeech.Recognize(text, confidence, language, callsign) 返回可送入 FlightDialogue.Receive 的标准短语。整句比对，支持本机呼号前缀、无前缀短语、常用数字读法、已有呼号引擎读法及中英文变体。只接受 0.75 至 1 的有限分值。麦克风输入返回 null 时要求重说，不能把未通过的结果传给旧解析器。
- `src/ATCX.Speech/Audio/FlightVoice.cs` 保留 SpeakAsync 接口。每个会话独用一个实例。新一轮使旧合成失效，合成同步准备移出界面线程，超过时限或新一轮无音色时保留文字。仍使用现有席位、语言独立配置，不跨席位或语言替补，迟到的旧音频会被释放。本组不修改其他组负责的 WPF 文件，桌面识别词表与确认逻辑由集成分支接线。
- `tests/ATCX.Core.Tests/PilotSpeechTests.cs` 检查 21 项中英文变体、错呼号、否定、置信度、词表往返及阶段守卫。
- `tests/ATCX.Core.Tests/FlightVoiceChannelTests.cs` 检查 3 项模拟迟到、缺音色和异常语言，验证丢弃旧音频及释放流。
- `docs/parallel/E.md` 为本组接口说明及验收边界。

## 测试边界

本地缺少 .NET SDK。交付时以 GitHub Actions 编译和 xUnit 日志为准。上述用例使用内存替身，未连接收费服务。每轮仍合成完整文本后播放。未实现开放域 AI 通话、连续流式 ASR / TTS 或实测语音时延。Windows 识别器、麦克风、真实豆包协议、语音重叠时底层设备停播行为以及交互时延分位数仍需测量。识别引擎若把别机呼号或否定句误转为有效短语，文字层无法恢复原始语音，任何识别结果都不能作为运行许可。
