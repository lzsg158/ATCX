# ATCX 统一安装程序实施记录

## 当前实现

- 单一安装包名称：`ATCX-Setup.exe`。
- Windows x64，.NET 8 self-contained 发布，目标电脑无需单独安装 .NET Runtime。
- Inno Setup 安装器使用 `PrivilegesRequired=lowest`，默认安装到当前 Windows 用户的 `%LOCALAPPDATA%\Programs\ATCX`，不请求管理员权限。
- 可选创建桌面快捷方式；始终创建开始菜单快捷方式。
- 安装完成可直接启动 ATCX。
- 卸载仅移除 ATCX 安装目录；保留用户设置目录 `%LOCALAPPDATA%\ATCX`，避免误删个人配置。
- GitHub Actions Windows runner 自动构建、运行测试、发布 self-contained 文件并打包安装器，生成 30 天有效的 Actions artifact。

## 公共电脑/网吧的安全边界

- 当前安装是 per-user 安装。Windows 不同登录用户天然使用不同 LocalAppData 配置目录。
- 不需要管理员权限；但若网吧策略禁止运行未签名程序、阻止 SimConnect/DLL 加载或限制网络，安装器不能绕过这些策略。
- 当前还没有账号云同步、凭据自动清理、用户退出时清理会话、自动更新、数字签名或网吧还原环境测试。
- 豆包 API Key 不能放入安装包或提交到仓库。后续需实现 Windows DPAPI/Credential Manager 安全保存；公共电脑退出时清理本机凭据。
- 安装器暂时没有数字签名，Windows SmartScreen 可能显示未知发布者提示。正式发布前需要代码签名证书。

## 获取安装包

每次相关代码推送后，打开 GitHub Actions 的 Windows installer build 工作流，下载 `ATCX-Windows-Installer` artifact。它是测试构建，不是已签名的公开发行版。

## 真实验收矩阵

1. Windows 10/11 x64 标准用户，无管理员权限。
2. Windows 10/11 x64 管理员账户（仍以当前用户安装）。
3. 多个 Windows 用户账户分别安装，验证配置隔离。
4. 安装、覆盖升级、修复、卸载及保留用户配置。
5. 网吧还原环境重启后，验证本机数据清理和账号重新登录。
6. MSFS 2024 未启动、已启动、SimConnect 缺失/可用时的行为。
7. 受限网络/安全软件环境的错误提示。

此版本只实现统一 per-user 安装流程与 CI 打包。没有声称已完成上述全部验收。

## 首次成功构建（2026-12-13）
- Windows installer workflow run: https://github.com/lzsg158/ATCX/actions/runs/49088549627
- Artifact: `ATCX-Windows-Installer`，大小约 50.8 MB，保留至 2027-01-12。
- Windows x64 self-contained publish 成功；Inno Setup 编译成功；artifact 上传成功。
- 该 artifact 是 CI 测试安装包，不是签名正式发行版。尚未在真实 Windows 电脑/网吧环境安装验收。
