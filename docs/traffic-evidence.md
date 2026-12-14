# Traffic Pro 来源认证接入说明

供联合桌面维护者使用。对应 [PR #13 审核要求](https://github.com/lzsg158/ATCX/pull/13#issuecomment-7716208204)。本轮只改 feature/traffic-pro。实机验收只测 MSFS 2024。

## 授权范围

宿主创建交通快照时取得唯一注册入口。在私有组合代码中核对真实适配器，按来源和用途分配能力。注册名称一律由宿主决定，不能直接取自报文。注册表、可写 TrafficPicture 和 SimConnectSession 都留在宿主。席位使用 MainWindow.Traffic 的只读视图。不要把注册表、能力或观测句柄放到日志、共享文件、IPC 或快照里。

|接口|约束|
|---|---|
|TrafficRegistry.Register(name, source, access)|名称不区分大小写去重。保留 SimConnect 及其子名。每个能力只允许一种已确认类别，AI 或多人。|
|TrafficAccess.Positions|只能提交该提供方的完整位置帧。无依据的行使用 UnclassifiedAircraft。配置的 Peer.* 只有此权限。|
|TrafficAccess.Evidence|只能确认已捕获且仍有效的原生观测，不能写入位置。|
|TrafficAccess.NativeLink|必须与 Positions 同时授予。只给能独立核实对象对应关系的适配器。普通多人文件绝不授予。|
|TrafficRegistry.Revoke(provider)|立即撤销这个实例的权限、位置及证据。重注册同名会产生不同实例。|
|TrafficPicture.Reset()|全局清空并撤销注册与会话。重新注册提供方、重建共享房间及 SimConnect 会话。普通断线只调当前会话的 Disconnect()。|

能力以进程内对象身份验证。来自另一张快照的同名能力不通用。配置的共享房间仍依赖私有目录访问控制，无法验证文件签名或公共玩家账号。房间数据只能形成单独的来源目标，不得用其证明某个 SIM 对象的身份。当前桌面默认不注册任何外部身份证据签发者。

## 接入顺序

以下 C# 片段同属一个受信任的宿主。示例名称须替换为已审核的适配器。没有这样的来源时不注册，原生目标缺少可信状态时保留未确认。

```csharp
var picture = new TrafficPicture(out var registry);
var directory = registry.Register("verified-directory",
    AccTrafficSource.MultiplayerAircraft, TrafficAccess.Evidence);
var session = picture.OpenSimConnectSession();
```

每个原生客户端只创建一个 session。先在已核对客户端代次的批次回调中提交位置，再对本批实际采纳的目标取得观测句柄。必须在启动异步核验之前捕获，并对照原请求的呼号与原观测时间，避免从已拒收的批次意外取到其他观测。

```csharp
session.ReplaceNearby(capturedAt, rows, complete);
var observation = session.Capture(directory, row.Track.TrackId);
if (observation is null || observation.Callsign != row.Track.Callsign ||
    observation.ObservedAt != row.Track.UpdatedAtUtc) return;
```

异步回调只能提交原请求保存的 observation 和适配器独立核对后给出的 TrafficEvidence。逐项核对 Provider、Source、TrackId、Callsign、ObservedAt。时间必须精确等于该原生观测时间，无权使用返回时间延长有效期。验证失败或未获确认时不要创建肯定证据。

```csharp
bool accepted = picture.TryPublishEvidence(directory, observation, verifiedClaim);
```

失败返回 false，不改变已有证据。不得重取新句柄包装旧结果。相同提供方与观测只能成功一次。即使两个请求有相同文本或时间，旧会话、被替换的观测对象和已撤销的能力都不再有效。已采纳的证据最长保留原观测起 6 秒，不续期位置。撤回、超时、呼号或模型变化、运动异常、断线、换代会立即作废相应原生身份。连续多帧完全无法区分的同号同身份对象仍须由模拟器报告生命周期变化。

单独位置来源调用 `picture.TryReplaceProvider(writer, capturedAt, rows)`。严格递增的空帧撤销该来源的位置。普通来源不得附带 AiTrafficState、Binding 或 LinkedSimObjectId。获准原生关联时，逐行设置 LinkedSimObjectId 与该 writer 在当前会话捕获的 Binding，呼号、模型及时间须匹配。关联观测须晚于该来源上一帧。断线或对象复用时仍有效的外部位置退回独立编号及原始观测时间，不能继承原生身份证据。

旧的 ReplaceEvidence(list)、ReplaceProvider(string, ...)、同形态 MainWindow 接口及雷达写证据入口固定返回 false，包括匿名空帧。接入代码应检查返回值。主窗口提供三个参数的 UpdateTrafficEvidence(provider, observation, claim) 与能力版 UpdateTrafficProvider(provider, stamp, rows)。

## 给 Dot 的联合候选差异

只读核对 PR #30 的 `cff862b3f595e6a8d5ae5bf34dcaa091ce2df7f7`。本次没有更新联合分支。

1. 联合版本的 JointTrafficIntake.IsolateExternalRows 只移除 LinkedSimObjectId，不能认证独立证据。保留普通外部位置隔离并拒绝 Binding。新调用使用能力版入口，不能用提供方字符串查找或自动签发能力。
2. 同步 TrafficRegistration.cs 和完整 TrafficPicture.cs。候选副本还缺少提供方本地编号退回与 MissingPeers。同步 MultiplayerRoom 的注册表构造及 SeatTraffic、RadarWindow、TrafficRunLog 对缺席来源的处理。读取型调用毋须取得注册表。
3. 手工接入 MainWindow 构造函数、MainWindow.Traffic.cs 和 RadarWindow。保留候选的 ObserveNearbyTraffic、Generation、连接及时效检查、冲突复核过期处理和可空垂直速度。换机或重载导致原生代次变化时，撤销旧 session，并将新客户端或新代次与新 session 配对。旧回调必须闭包持有旧句柄。
4. 迁移原有测试的授权正例，保留联合测试及独立机场设施流程。不要用本分支的整个窗口文件覆盖联合版本。TrafficProAuthenticationTests 与 Windows WPF 离线冒烟分别验证核心与桌面拒绝路径。接线后在联合候选另行复测。

## 复现

```sh
dotnet restore ATCX.sln -p:Configuration=Release
dotnet build ATCX.sln -c Release --no-restore
dotnet test tests/ATCX.Core.Tests -c Release --no-build --filter "FullyQualifiedName~TrafficProAuthenticationTests"
dotnet test tests/ATCX.Core.Tests -c Release --no-build --filter "FullyQualifiedName~TrafficPro|FullyQualifiedName~TrafficCoordinationTests|FullyQualifiedName~Radar" --verbosity normal
dotnet test ATCX.sln -c Release --no-build --verbosity normal
# Windows x64
dotnet run --project tests/ATCX.Desktop.Smoke -c Release
```

自动化使用合成观测及本地文件。Windows 控件中的 CCA1234 / A320 / ZBAD → ZSJN 为离线训练。MSFS 2024 真实 AI、跨机多人、换机与断线恢复仍须实机核对，见[验收矩阵](traffic-pro-acceptance.md)。
