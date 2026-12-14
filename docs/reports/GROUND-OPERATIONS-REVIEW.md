# Airport Ground Guidance · PR #10 / 第二阶段交接

**仅用于 MSFS 训练；仍为草稿，未满足实机或真实机场数据验收。** 本报告补充此前的 [基础阶段](AIRPORT-GROUND-GUIDANCE-PHASE-HANDOFF.md)，不更新总清单。

## 来源、边界与实现

- 以集成提交 `53201cca5bf3137407d3370c5e059a1d75f63f2c` 和 #10 原版本 `4fd1e0c2273420eff22b21e7b20c959b507905e0` 为核对输入。保留已有 GeoJSON 导入、拓扑规划、地图绘制、引导器、等待点与限制区告警。只重放 #10 与其基线的变更，按新桌面遥测世代契约协调两个 MainWindow 文件。
- `GroundDeployment` 接受不超过 8 MiB 的 UTF-8 JSON，使用 `System.Text.Json` 默认属性名，字段见 `GroundPackage`、`AirportTaxiwayNetwork`、`GroundPath`。摘要为**完整原始字节**的 SHA-256 大写十六进制。GeoJson 字段是内嵌 GeoJSON 文本。Region + ICAO + Version + AIRAC + 摘要必须通过独立审核服务。外部服务负责数据来源、授权、有效期和覆盖面核验；文件本身不能给自己授权。现有导入器的 ImportedUnverified 标识不被改写为官方数据。失效、服务故障或撤销后须重新审核激活；只保留一份进程内可回滚历史，回滚也须通过当前审核。任何切换后旧许可均不能恢复图形引导。
- `GroundBoundary` 对本地机场尺度 WGS84 折线及简单闭合面做保守检测，端点、切边和包含都算冲突。机场资料应提供跑道占用**面**和限制面、机位及等待点，不能以中心线代替跑道边界。等待点/机位的 Feature.Id 与图节点一一对应，跑道 Name 为规范跑道方向，图边使用 Taxiway 的 Feature.Id。拒绝重复或无效拓扑、不连通路径、越过等待点、触碰或跨越跑道和限制范围的普通滑行路径。规划器可用于预览，授权指引只用经审核的逐节点有序路线，不能用最短路替换。
- `GroundOperations.Assign/Revoke` 仅供可信训练控制器在当前 `SimulationFrame` 生成候选，由 `SimulationControllerDriver` 和原 `ClearanceSession` 做最终核验。修改须撤销原 ID、在新帧重发更高 ID、再次精确复诵；不支持未复诵自动修改。VerifyReference 必须独立核实该路线实例（可调用 GroundDeployment.Resolve），且仍须当前独立运行上下文。无可信控制器不发令。
- `GroundOperations.Observe` 在航班线程读取已激活的 Ground 指令，核实使用的仍是同一模拟器观测对象、来源世代、席位/版本和当前航班阶段。推出自机位开始，滑出以跑道等待点结束，滑入以目的地机位结束。位置过期、飞行中、断线、越界、陈旧设备、偏离或许可失效均撤回箭头。25 米以内等待点强制停车；不得将到达机位、跑道空闲、无线电播完或经过某坐标作为许可/完成。Tower 只显示原跑道锁及已复诵的穿越/起飞状态；跑道进入、占用与退出仍由原始独立证据和共享 RunwaySafetyGate 处理。
- `ClearanceSession.GroundView.cs` 是只读世代检查，不改变原许可规则或许可状态。桌面 `FlightWindow.Ground.cs` 从现有飞行窗口取同一 FlightAutomation，不新增 SimConnect 客户端。地图定时重新检查数据和位置，不在缺数据时绘制虚构底图。
- **对接条件**：在开始训练和打开地图前，可信宿主调用 `mainWindow.RegisterGroundDeployment(new GroundDeployment(catalog.IsGroundCurrent))`；catalog 指第 8 项审核服务，必须有实际独立审查与许可资料。未注册则明确拒绝激活，仅显示可用的实时位置。第 4 项目前的教员面板不能凭手填路线代替可信 Ground/Tower 输入。本阶段未部署该外部服务、真实机场包或操作员的发布审批系统。

## 改动清单

| 模块 | 文件（相对仓库） |
| --- | --- |
| 数据与边界 | src/ATCX.Core/Airports/GroundDeployment.cs；GroundBoundary.cs |
| 联动 | src/ATCX.Core/Airports/GroundOperations.cs；src/ATCX.Core/Control/ClearanceSession.GroundView.cs |
| 桌面 | src/ATCX.Desktop/MainWindow.xaml、MainWindow.xaml.cs、FlightWindow.Ground.cs、AirportGroundMapWindow.xaml、AirportGroundMapWindow.xaml.cs |
| 新增测试 | tests/ATCX.Core.Tests/GroundOperationsTests.cs |

## 可复核证据

Dot Linux 云端 .NET 8，独立集成基线组合先行 **837/837**。新增回归首轮发现等待点误将 Tower 待复诵预约当作已失效，修复后新增 **31/31**，含旧 Ground 组合 **52/52**，全项目 Release **868/868**，无警告、错误及跳过。未删原测试、未改原断言。WPF 交叉编译仅说明编译成功，不是 Windows 实际 UI 验收。

```sh
dotnet build ATCX.sln -c Release
dotnet test ATCX.sln -c Release --no-build --filter 'FullyQualifiedName~GroundOperationsTests|FullyQualifiedName~AirportGroundGeoJsonImporterTests|FullyQualifiedName~GroundGuidanceTests|FullyQualifiedName~GroundTaxiwayRoutePlannerTests'
dotnet test ATCX.sln -c Release --no-build
```

## 保留未验收

- 没有获准分发的真实机场面数据、独立复核拓扑和运行期审核凭据。测试用 TEST/DEST、本地坐标和合成航线均为人工夹具，不是 ZBAD/ZSJN 或其他真实机场数据。
- 必须用授权 Windows 测试机分别启动 MSFS 2020 与 2024，按实际机场包记录版本、来源、AIRAC、授权范围、机模和模拟器构建；由独立审查人对照许可与真实地图核验机位推出、各路口、进入等待点、错误跑道、穿越、起飞与撤销，落地后核验脱离和进位。断开 SimConnect、换机、切换数据与撤销审核时核实无旧许可复活。未运行之前不得签收。
- 真实 GitHub Actions、最终提交 SHA、独立草稿状态由该版本的交接评论记录。最终发布和审批归总开发负责人。
