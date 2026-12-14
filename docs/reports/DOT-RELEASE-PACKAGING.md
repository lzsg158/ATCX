# Release Packaging：供审核，不是正式发行

依赖 Installer 独立分支的 `installer/build_candidate.py` 和版本化 Inno Setup 配方。文件：`release/package.py`、`release/verify.ps1`、`release/notes-template.md`、`release/test_package.py`、`.github/workflows/dot-release-packaging.yml` 和本报告。正式版本、上一版、代码完整 SHA 由总开发与发行负责人指定。本分支未上传到公开发行渠道、未生成证书或读取私钥。

## 受控流程

1. 从审核过的独立源码路径，在获授权的 Windows x64 环境运行。需要 Python 3.12、.NET 8 SDK、Inno Setup 6.3+、PowerShell 7.2+。确认独立信任的版本、上一版与签名证书 SHA-256 指纹。不要从待验包读取受信来源。脚本不会下载上一版，不执行待审核二进制，也不接受签名私钥。
2. 当前 GitHub 工作流使用一次性演练版本 0.2.0 / 0.1.0，生成未签名候选件并验证清单、版本和拒绝无签名发行。验证方式如下，SHA 来自已审核签出的干净代码，示意登录环境的已批准变量：

```powershell
python -B release/package.py prepare candidate $Version $Commit $Previous
./release/verify.ps1 -Directory candidate -Version $Version -Commit $Commit -Previous $Previous -UnsignedCandidate
```

3. 由负责人复核报告模板中所有段落，替换示例内容。对比候选提交、构建环境、授权、安装和回滚证据。使用已批准的独立签名服务对安装器做经过受信时间戳的 Authenticode 签名。另建只含该安装器和已确认说明的只读交接副本，文件名 `ATCX-Setup.exe` 与 `RELEASE-NOTES.md`。在冻结目录前生成清单，并由发行服务用同一批准的发布方证书为清单原始字节生成单签名 SHA-256 分离 CMS（含证书，`ATCX-manifest.json.p7s`）。

```powershell
python -B release/package.py inventory reviewed $Version $Commit $Previous
./release/verify.ps1 -Directory reviewed -Version $Version -Commit $Commit -Previous $Previous -PublisherSha256 $ApprovedPublisherFingerprint
```

4. 缺少签名、证书链不受信、指纹不符、清单错配、额外文件、篡改、版本不符或说明缺项应停止发行。验证及随后传输之间目录必须保持不可修改。验证成功不等于授权发布。签名平台、时间戳、撤销检查和发行审批需另行记录，签名后再做干净 Windows 升级、回滚及设备复验。本分支不自动发布。

## 证据边界

`python -B -m unittest discover -s release -v` 使用不可执行合成字节测清单、提交、版本和篡改拒绝，既非签名自测也非实机安装。相同字节、版本和来源得到相同清单，不声称 Inno 生成的安装器可逐字节重现。实签验收仍需获准的外部署名服务和受控设备。请勿将私钥、凭据、SDK 或实际服务数据加入候选件。
