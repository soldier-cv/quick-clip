# 应用内更新待办

基于 `aba6a49` 的静态核查，尚未实施。Windows 安装版按当前 .NET 运行时选包。

## 优先复核落后但仍高于本机的镜像版本

- [ ] [CheckForUpdateAsync](../src/QuickClip/Services/UpdateService.cs) 在 Gitee 返回 `UpdateAvailable` 时直接采用，不再询问 GitHub。补充权威源复核：镜像版本高于本机、但仍可能落后于 GitHub 时，限时对照 GitHub，优先采用权威结果；复核失败标明仅查到的来源。Gitee 显示已最新时的现有复核路径保持不变。
- [ ] 验收：本机 1.0.0、Gitee 1.1.0、GitHub 1.2.0 时应得到 1.2.0；GitHub 不可达时说明仅确认到 Gitee 1.1.0；Gitee 与本机同为最新、GitHub 更高时仍按现有逻辑发现更新。

## 评估安装包真实性校验

- [ ] 下载与复用目前核对体积、包内 `FileVersion` 与 .NET 运行时标记，未见对发布摘要或 Authenticode 签名的校验。对照[发布流程](../.github/workflows/release.yml)评估是否生成并校验 `SHA256SUMS`（或等价摘要），失败丢弃异常文件，禁止进入可安装状态。
- [ ] 验收覆盖正常升级、同长度但内容不符的缓存、残留旧包，以及缺少当前运行时附件时的明确提示。异常包不能被复用或安装，失败后允许重试。
