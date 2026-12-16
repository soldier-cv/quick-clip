# 应用内更新待办

基于 `aba6a49` 的静态核查，并在本轮落地镜像新版本的权威源复核与摘要校验。Windows 安装版按当前 .NET 运行时选包。

## 优先复核落后但仍高于本机的镜像版本

- [x] [CheckForUpdateAsync](../src/QuickClip/Services/UpdateService.cs) 在 Gitee 返回 `UpdateAvailable` 时限时对照 GitHub（`StaleProbeTimeout`）；优先采用更高的权威结果；复核失败标明「仅确认到 Gitee」。Gitee 显示已最新时的现有复核路径保持不变。选择规则：`PreferAuthoritativeUpdate`。
- [x] 验收用例（单测）：本机逻辑上 Gitee 1.1.0 / GitHub 1.2.0 → 1.2.0；GitHub 失败 → 保留 Gitee 并带来源说明；GitHub 不更高 → 保留 Gitee。**运行时未在 Linux 执行**（需 WindowsDesktop.App）；已通过 `dotnet build -p:EnableWindowsTargeting=true` 编译。

## 评估安装包真实性校验

- [x] **结论**：原先下载/复用只核对体积、`FileVersion` 与运行时标记，不等于真实性验证。已：发布侧生成 LF 编码的 `SHA256SUMS`；客户端读取 GitHub asset `digest`（`sha256:`），同版本复核时将权威摘要与体积并入 Gitee 更新包，复用已有 `Pending` 包、回退 GitHub 直链及下载 `.part` 落盘前均校验 SHA-256，失败即丢弃并准确提示校验失败。无 digest 时改为读取同一 Release 的 `SHA256SUMS` 并按所选附件名校验；该 Release 已发布 `SHA256SUMS` 但取不到、解析不到或对不上时拒绝安装；本来就没有 `SHA256SUMS` 的旧 Release 仍走原长度+版本校验，旧客户端忽略 `SHA256SUMS` 与 digest 字段。未做 Authenticode（流水线无代码签名证书可钉扎）。
- [ ] 真实 Windows 上一公开版直升、安装器静默升级闭环：**未测**（待发版后实机验收）。

### 本轮验收记录

| 项 | 结果 |
|---|---|
| `dotnet build`（net8）+ `UpdateServiceTests`（含同版本合并摘要、同长度篡改缓存拒绝） | 通过 |
| `release.yml` 从 `CHANGELOG.md` 提取 `## [Unreleased]` 说明 | 已核验匹配 |
| 真实 Windows 上一公开版直升 | **未测** |
