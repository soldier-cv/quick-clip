# 应用内更新待办

基于 `aba6a49` 的静态核查，并在本轮落地镜像新版本的权威源复核与摘要校验。Windows 安装版按当前 .NET 运行时选包。

## 优先复核落后但仍高于本机的镜像版本

- [x] [CheckForUpdateAsync](../src/QuickClip/Services/UpdateService.cs) 在 Gitee 返回 `UpdateAvailable` 时限时对照 GitHub（`StaleProbeTimeout`）；优先采用更高的权威结果；复核失败标明「仅确认到 Gitee」。Gitee 显示已最新时的现有复核路径保持不变。选择规则：`PreferAuthoritativeUpdate`。
- [x] 验收用例（单测）：本机逻辑上 Gitee 1.1.0 / GitHub 1.2.0 → 1.2.0；GitHub 失败 → 保留 Gitee 并带来源说明；GitHub 不更高 → 保留 Gitee。**运行时未在 Linux 执行**（需 WindowsDesktop.App）；已通过 `dotnet build -p:EnableWindowsTargeting=true` 编译。

## 评估安装包真实性校验

- [x] **结论**：原先下载/复用只核对体积、`FileVersion` 与运行时标记，不等于真实性验证。已：发布侧生成 `SHA256SUMS`；客户端读取 GitHub asset `digest`（`sha256:`）并在复用与下载后校验，失败丢弃。无 digest 的旧 Release / Gitee 仍走原长度+版本校验，旧客户端忽略 `SHA256SUMS` 与 digest 字段。未做 Authenticode（流水线无代码签名证书可钉扎）。
- [ ] 真实 Windows 上一公开版直升、同长度不符缓存、残留旧包：**未测**（当前环境 Linux）。

### 本轮验收记录

| 项 | 结果 |
|---|---|
| `dotnet build`（EnableWindowsTargeting） | 通过 |
| `UpdateServiceTests` 执行 | **未跑通**：Linux 缺 `Microsoft.WindowsDesktop.App` |
| 真实 Windows 升级 | **未测** |
