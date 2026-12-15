# ATCX 豆包语音服务配置与验收

本说明适用于 ATCX Windows Desktop 的豆包 TTS 与 Realtime ASR 配置。ATCX 仅用于 Microsoft Flight Simulator 模拟训练，不用于真实航空运行。

## 1. 在火山引擎准备服务

1. 在火山引擎控制台创建或选择语音服务项目，并从「API Key 管理」获取 API Key。
2. 确认账户已开通豆包语音合成 2.0（TTS）以及流式语音识别 2.0（Realtime ASR）服务。两个产品的服务权限和计费可能分别管理。
3. TTS 资源 ID 使用账户实际开通的模型：
   - `seed-tts-2.0`：豆包语音合成大模型 2.0。
   - `seed-icl-2.0`：声音复刻大模型 2.0；只有账户已开通对应能力并使用匹配音色时才选用。
4. 从控制台音色库复制已授权的音色 ID。音色 ID 与资源 ID 不是同一个字段。

官方接口文档：
- [实时语音识别（Realtime ASR）](https://docs.volcengine.com/docs/doubao-voice/real-time-speech-recognition?lang=zh)
- [单向流式语音合成（WebSocket TTS）](https://docs.volcengine.com/docs/doubao-voice/unidirectional-streaming-text-to-speech-websocket?lang=zh)

## 2. 在 ATCX 中保存密钥

1. 在 Windows 电脑上启动 ATCX。
2. 在「豆包 API 配置」中分别填写 TTS API Key 和 ASR API Key。账户允许时可以使用同一个 API Key；如果两项服务权限分开，请分别填写对应密钥。
3. 填写 TTS Resource ID，通常为 `seed-tts-2.0`。
4. 点击「加密保存配置」。
5. 状态应显示已使用 Windows DPAPI 当前用户加密保存。

密钥保存位置：

`%LOCALAPPDATA%\\ATCX\\Secrets\\doubao.credentials.dpapi`

密钥由 Windows DPAPI 的 CurrentUser 范围加密。ATCX 不会把 API Key 写入普通音色配置 JSON、源码、诊断日志或发布包。密钥只对保存它的 Windows 用户配置可解密。不要把 API Key 粘贴到聊天、Issue、PR、截图或源码中。

如果要移除本机保存的密钥，点击「清除本机密钥」。若仍配置了旧环境变量，ATCX 会按界面提示继续将环境变量作为兼容备用凭据。

## 3. 分别测试 TTS 与 ASR

### TTS 合成测试

1. 在音色库中选择一个已授权音色，或先为当前席位填写音色 ID。
2. 点击「测试 TTS（合成试听）」。
3. 听到试听音频且界面提示成功，才表示当前 API Key、资源 ID、音色权限、网络及音频播放链路完成了这次测试。

### ASR 麦克风测试

1. 选择「中文」或「英文」。
2. 点击「测试 ASR（麦克风）」。
3. 在最多 15 秒内对麦克风说一句完整短句；中文测试使用普通话，英文测试使用清晰的航空英语。
4. 界面收到最终识别文本，才表示本次 ASR 会话成功。点击「停止 ASR 测试」会结束麦克风输入并等待服务端返回最终结果。

ASR 测试会将麦克风音频实时发送到火山引擎，不会由 ATCX 保存录音。TTS/ASR 服务调用可能产生费用；请在控制台确认账户、服务权限及计费情况。

## 4. 整机联调建议

依次完成以下检查，并记录测试日期、ATCX 提交版本、Windows 音频设备、语言、测试句子和结果：

- [ ] TTS 普通话合成及实际扬声器播放。
- [ ] TTS 英语合成及实际扬声器播放。
- [ ] ASR 普通话麦克风识别。
- [ ] ASR 英语航空通话识别。
- [ ] 六个管制席位的中英文音色分配与切换。
- [ ] 语音中断、停止、服务断开后文字回退。
- [ ] MSFS 2024 连接与完整模拟航程回归。

自动化 CI 和离线 Windows Smoke 不等于以上真实账户、设备或模拟器验收。识别文本只是输入数据；ATC 核心仍必须独立验证呼号、许可、复诵和运行状态，ASR 结果本身不是管制许可。

## 5. 故障排查

- **鉴权失败**：确认 API Key 没有多余空格，并确认账户已开通相应 TTS/ASR 服务。
- **TTS 资源或音色错误**：确认 Resource ID 与音色 ID 属于同一已授权模型；不要把音色 ID 填入 Resource ID。
- **ASR 没有最终文本**：检查 Windows 麦克风权限、默认输入设备、采样设备是否可用，以及账户 Realtime ASR 2.0 权限。
- **只有文字没有语音**：确认 TTS 测试成功、席位已分配音色、扬声器输出正常；语音故障时 ATCX 应保持文字通信可用。
- **密钥文件无法读取**：DPAPI 密钥绑定 Windows 当前用户。换 Windows 账户或迁移到另一台电脑后，需要在新账户重新输入并保存密钥。

