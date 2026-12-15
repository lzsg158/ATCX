# MSFS 2024 联合验收索引预检

只读、离线、Python 3.10+。**返回 0 仅表示索引自洽，不代表实测、验收或发布批准。** 结构正确的伪造记录也可能自洽。工具不联网、不签名、不打包、不填写验收记录。测试仅使用临时合成数据。

```text
python -B -m unittest discover -s tools/acceptance -v
python -B tools/acceptance/preflight.py <仓库外的脱敏证据目录> --candidate <独立锁定的40位小写提交SHA>
```

仅核对一个固定版本。使用 UTF-8 无 BOM 普通文件，每份不超过 1 MiB，哈希为原文件字节的 SHA-256 小写十六进制，时间为 UTC 秒 `YYYY-MM-DDTHH:MM:SSZ`。不得附密钥、个人信息、原始语音或上传证据目录。字段集合见 [preflight.py](preflight.py) 的常量。

- `index.json`：`schema` 为 `atcx-msfs2024-index-v1`，`candidate_sha` 与外部锁定值一致；`installer_sha256` 和 `previous_release_sha256` 分别指实测安装包和可信前一正式版。缺前版时保持阻塞，不用演练包补位。
- `jobs`：键为 `release`、`windows-offline`，值为各自同名 `.json` 文件的哈希。文件为本仓库 **Dot unified review** 同一运行、同一次尝试的 Actions 作业详情摘录，仅保留 `JOB` 列出的字段；`steps` 仅提取 `STEPS` 列出的步骤及其 `name/status/conclusion`。不得重写状态。必须逐项人工核对 GitHub 作业链接、SHA、运行器和完整日志。排队、未执行或跳过均不算通过。
- `records`：按 `SOURCES` 七个键分别记录 Windows 10/11 干净客户端安装升级回滚、自动门到门、独立故障跑次、豆包真实双语录放、原生 AI、双机联机。每条含相同的 `candidate_sha/installer_sha256`、对应 `source`、不同人员代号 `tester/reviewer`（2–32 位字母数字、下划线或短横线，首位字母数字）、`started_at/completed_at/reviewed_at`、实际 `result` 和同名 `.md` 的 `evidence_sha256`。仅 `pass` 能进入下一步人工核查；保留全部失败或缺测记录，不得改填。
- 报告首行为 `<!-- ATCX {source} {candidate_sha} {installer_sha256} -->`，花括号连同字段名替换成实值。下一行开始填写独立报告，按[门到门记录](../../docs/reports/MSFS2024-END-TO-END-EVIDENCE.md)、[双语验收矩阵](../../docs/reports/VOICE-BILINGUAL-ACCEPTANCE.md)、[交通验收](../../docs/traffic-pro-acceptance.md)逐条人工复核正文、原始佐证、人员资格、前版来源和签名。程序只核对报告头、字节摘要和非空去重，不解读正文、不读取安装包。合成、教员、建议模式和 Windows 离线冒烟绝不替代实测。
