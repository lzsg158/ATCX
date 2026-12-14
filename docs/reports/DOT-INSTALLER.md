# Installer — review candidate、非发行版

基线：`53201cca5bf3137407d3370c5e059a1d75f63f2c`。保留单一 ATCX-Setup.exe、已有 AppId、当前用户、可选桌面快捷方式、开始菜单、配置保留。修改清单：`installer/ATCX.iss`、`build_candidate.py`、`lifecycle.py`、`test_installer.py`（均在 installer）、独立 `.github/workflows/dot-installer.yml`、本文件。不同版本分隔在 app/versions 下，应用设置仍在独立的 LocalAppData/ATCX；不会递归清理自选目录、专有 SDK 或模拟器。旧版本二进制保留至卸载，未设自动清理，测试机应预留空间。不会改写设置格式或把密钥打包。

## 运维与验证

- Python 3.12、Windows x64、.NET 8 SDK、Inno Setup 6.3+：`python -B installer/build_candidate.py 0.1.0 test-output`。版本为演练示例，非新发行承诺。输出目录必须不存在。独立临时目录发布，校验自包含必需文件，拒绝 SimConnect.dll、常见私钥、环境文件和调试符号。仅使用已审核源代码，不因扩展名过滤就免于许可证与敏感信息审查。
- 同版安装为修复；高版为升级。三个十进制版本段逐项数值比较。已审核的上一版安装器在独立校验签名和摘要后显式 `ATCX-Setup.exe /ROLLBACKFROM=0.2.0`（示例）。只能回到上一次记录的版本，且参数必须与当前版本完全一致；拒绝任意降级、参数错配、记录不一致。回滚后清除上一步，旧的无策略 0.1.0 包不作为可认证回滚目标。此前无策略安装器若被自行运行，不受新代码保护，必须从发行渠道撤下。回滚前备份个人配置，另行确认设置向后兼容；用户配置不回滚。注册表仅是当前用户的安装状态，不是密码学信任凭据。
- `python -B -m unittest discover -s installer -v` 是离线输入、目录、版本和矩阵约束自检，不等价于运行安装器。专用 Windows 工作流在新 GitHub 托管实例运行实际两次独立自包含编译、安装、升级、模拟缺失主程序、同版修复、两次拒绝降级、显式回滚、卸载和配置保留。脚本拒绝已有安装或配置；不会在用户电脑运行。安装包仅驻留临时目录。
- Windows runner 是预装开发工具的临时服务器，不代表干净 Windows 10/11 客户端。仍须在隔离干净系统上由标准用户、管理员、多用户、受限公共机分别验证安装/桌面启动/重启/更新失败/空间不足/配置迁移/修复/卸载，验证 MSFS 2020/2024 与 SimConnect 有/无的降级、签名和真实设备。不得将脚本自检或 CI 代替此项，也没有发布、自动升级或签名。
