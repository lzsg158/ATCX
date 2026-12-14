# 第 7 项：User Settings / 本机配置交接

基线：`53201cca5bf3137407d3370c5e059a1d75f63f2c`。本次只处理 Windows 本机偏好及运行参数，不涉及真实账户登录、云同步、凭据托管、自动开启麦克风或跨设备迁移。

## 使用与变更

- `src/ATCX.Desktop/MainWindow.xaml` 和 `MainWindow.xaml.cs`：主界面提供 3 个独立本机配置槽，启动默认读取第 1 槽。选择槽号后点击“读取”明确放弃未保存的编辑；当前使用的槽独立显示，禁止选中其他槽后直接覆盖。训练窗口或试听未结束时不切换。
- 沿用 ControllerVoiceAssignments 与 ControllerSeatVoiceSelection：每槽可设置六席的中英文音色 ID、试听语种及语速（0.5–2 倍）、SimConnect 重连初始间隔（5–60 秒，上限仍为 60 秒）。未分配的音色保持空白。语言与语速是试听偏好，不是飞行许可、自动播报同意或识别授权。
- `src/ATCX.Speech/Settings/UserProfileStore.cs`：仅使用当前用户的 `%LOCALAPPDATA%\ATCX\Profiles\settings-{1,2,3}.json`。默认槽首次读取可识别原 `voices.json` 数组，只在用户明确保存时创建 v1 配置，不覆盖原文件。旧版本程序不会读到 v1 后续更改，回退后需手动核对音色。
- 每个文件上限 32 KiB，固定字段及受限层级，拒绝重复字段、未知字段、无效席位/参数、疑似凭据和已知进程中的豆包密钥。此配置文件**非加密保险箱**，仅允许公开音色 ID，禁止向输入框粘贴 API 密钥。程序没有 API 密钥配置字段，不导出用户输入和错误细节。
- 写入使用同目录临时文件、刷新、原子替换与上一版本备份，协作写锁和内容指纹保护并发编辑。主文件损坏时优先读取可验证备份，显式保存后恢复，不让坏文件覆盖备份。未知版本不自动降级；无法恢复时保留现有文件、显示诊断并禁止覆盖，可改用其他槽。不同槽是偏好选择，不是同一 Windows 账号内的访问隔离。

## 验证

`tests/ATCX.Core.Tests/UserProfileStoreTests.cs`：25 个专项用例涵盖六席保真、隔离、旧版迁移、错槽、重复、版本、损坏、取消、备份恢复、并发陈旧写与错误处理。

云端 Linux，.NET 8 Release：全方案构建 0 警告、0 错误，设置专项 25/25。首次全量 840/841，原有 `AircraftAdapterCoordinatorTests.ExpiredAdapterSampleIsWithdrawnAndPilotReportFallbackRemainsAvailable` 在等待 100 ms 新鲜度样本的选择时超时；未修改任何原有测试或超时门限。保持同一构建，适配器专项 5/5，随后完整回归 841/841，无跳过。CI 单独核查。

## 尚待验证

Windows 设备上需验证正常用户和受限用户读写、启动读取、试听、SimConnect 实际重连、断电恢复、安装升级及回退。此处未运行真实 Windows 桌面或 MSFS。与其他专项共同修改 MainWindow 时按基线逐段合并，不覆盖语音控制器接入和交通变更。当前没有账户身份来源，所以不声称具备多账户登录、共享 Windows 账号下按应用账号隔离、远程同步或凭据保管能力。
