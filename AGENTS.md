# QuickClip — Agent 工作规约

技能入口：先读 `skill-ops`，再读 `dev-commons`，再读 `app-desktop`（技能包 github.com/soldier-cv/skills）。
提交钩子：clone 后执行 `git config core.hooksPath .githooks`（中文提交说明由 commit-msg 钩子检查）。

## 0. 项目定位

- **定位**：专为 Windows 打造的现代化、极速、纯本地剪贴板历史与生产力增强工具（替代系统 `Win + V`，数据 100% 留存本地 SQLite，不联网上传隐私数据）。
- **代码仓库**：`https://github.com/soldier-cv/quick-clip`（Gitee 镜像：`https://gitee.com/huaxudong/quick-clip`）。
- **主开发分支**：`master`。

## 1. 运行环境事实

- **操作系统与架构**：Windows 10 (1809+, build 17763+) / Windows 11，架构为 `win-x64`。
- **运行时与技术栈**：.NET 8 SDK（默认 TFM `net8.0-windows10.0.19041.0`）与 .NET 10 SDK（`-p:QuickClipTfm=net10.0-windows10.0.19041.0`），同一份源码编两份安装包；WPF + WPF-UI 4.3.0 + Windows Forms 混合桌面架构。
- **本地持久化与数据路径**（统一由 `QuickClip.Services.AppPaths` 维护，禁止硬编码）：
  - 数据根目录：`%LOCALAPPDATA%\QuickClip\`（即 `Environment.SpecialFolder.LocalApplicationData` + `QuickClip`）
  - 本地 SQLite 数据库：`%LOCALAPPDATA%\QuickClip\quickclip.db`（核心表：`clipboard_items`、`snippets`、`image_save_counters`）
  - 应用配置文件：`%LOCALAPPDATA%\QuickClip\settings.json`（GUI 实时热加载与热写入）
  - 缩略图与卡片预览缓存：`%LOCALAPPDATA%\QuickClip\previews\`
  - 图片快速保存目录：`%LOCALAPPDATA%\QuickClip\images\`（独立存储，绝不与 previews 预览缓存混用）
  - 更新安装包缓存：`%LOCALAPPDATA%\QuickClip\updates\`
  - 本地 OCR 离线模型包：`%LOCALAPPDATA%\QuickClip\ocr\`
- **生产入口与端口事实**：
  - 生产入口可执行文件：`QuickClip.exe`
  - 单实例互斥机制：系统级 Win32 Mutex `Local\QuickClip_SingleInstance`（带重试与废弃锁容错），非网络端口监听（无本地 Web/RPC 服务端监听端口，外部暴露端口数为 0）。
  - 安装包工程：`setup/QuickClip.iss`（使用 Inno Setup 6 编译，通过 `QUICKCLIP_RUNTIME_MAJOR` / `QUICKCLIP_PUBLISH_DIR` 参数化；产物为 `publish/setup/QuickClip-net8-win-x64.exe`、`QuickClip-net10-win-x64.exe`，发布时另复制一份与 net8 包字节相同的兼容别名 `QuickClip-Setup-win-x64.exe`）。
  - 更新包落盘目录 `updates\` 由两个运行时共用，本地文件名必须带运行时（`QuickClip-net{8|10}-{版本}.exe`），恢复/复用/安装前都要核对运行时。
- **外部网络与依赖真源**：
  - 无自建云端后端；更新检测直连 Gitee Releases API（`https://gitee.com/api/v5/repos/huaxudong/quick-clip/releases/latest`），GitHub Releases 备用降级；
  - 翻译与 OCR：支持 Windows 原生 OCR / 本地 RapidOcrNet 离线引擎，以及可选配置的 OpenAI 兼容第三方模型接口。

## 2. 硬规则

1. **界面严禁堆砌需求说明式自我叙述**：
   - 界面所有标签、按钮、ToolTip、设置项严禁出现「本功能实现」「为了满足需求」「免密」「直连」等开发者视角叙述或多余修饰；
   - 错误提示一句话说明「发生了什么+怎么办」，不解释内部实现原理；
   - 验证方式：`git grep -inE '(本功能|为了满足|免密|直连)' src/QuickClip/*.xaml src/QuickClip/Views/*.xaml` 必须 0 命中。
2. **严禁在代码中滥用全限定类名**：
   - 命名空间必须在文件顶部显式 `using` 引入，类正文内只使用简单类名，仅在同名歧义冲突时允许使用全限定名；
   - 验证方式：`git grep -nE '(QuickClip\.Services\.[A-Z]|QuickClip\.Models\.[A-Z])' src/QuickClip/` 除全局命名声明外无内部滥用。
3. **严禁阻塞 UI 线程与无超时网络请求**：
   - 所有涉及文件 I/O、SQLite 读写、图片编码/解码、OCR 计算及剪贴板交互的操作必须走异步（`*Async`）或后台 `StaTask` 调度；
   - 所有 `HttpClient` 网络请求必须显式配置包含 `CancellationToken` 的超时时间，严禁无超时的无限期挂起；
   - 验证方式：`git grep -n "HttpClient" src/QuickClip/` 审查所有 HTTP 调用必有超时或 Cancellation 控制。
4. **测试严禁污染全局系统剪贴板与生产数据**：
   - 单元测试与冒烟测试必须在独立临时目录与 Mock 数据库上运行，严禁在自动化测试中向 Windows 系统剪贴板发送真实 Win32 消息流；
   - 验证方式：运行 `dotnet test src/QuickClip.Tests/QuickClip.Tests.csproj` 必须全部通过且无注册表/全局剪贴板副作用。
5. **严禁写死绝对开发路径与敏感凭据**：
   - 路径统一通过 `AppPaths` 动态获取；
   - 验证方式：`git grep -iE 'C:\\\\Users' src/` 必须为空；`git ls-files | grep -E '\.env$|\.pem$|\.key$'` 必须为空。

## 3. 开发与验证流程

- **开工第一步（拉齐远端）**：
  ```bash
  git fetch origin master && git pull --ff-only origin master
  ```
- **Windows 构建与测试验证**：
  ```powershell
  # 1. 还原与 Debug 严格编译（0 错误 0 警告）
  dotnet restore QuickClip.sln
  dotnet build QuickClip.sln -c Debug --no-restore -warnaserror

  # 2. 全量单元测试运行
  dotnet test src/QuickClip.Tests/QuickClip.Tests.csproj -c Debug --no-build

  # 3. 框架依赖发布冒烟验证
  dotnet publish src/QuickClip/QuickClip.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o publish/fdd
  ```
- **Linux 维护自检命令（无 .NET 编译环境时）**：
  ```bash
  git ls-files | grep -E '\.env$|\.pem$|\.key$' && echo "❌ 凭据入库" || echo "✅ 凭据干净"
  git grep -inE '(本功能|为了满足)' src/QuickClip/ && echo "❌ 文本违规" || echo "✅ 文本干净"
  ```
- **版本发布准则**：
  - 遵循 SemVer 规范，版本号固定写入 `src/QuickClip/QuickClip.csproj` 的 `<Version>`、`<AssemblyVersion>` 及 `CHANGELOG.md`；
  - 只有打 `vX.Y.Z` 格式的 git tag 才会触发 GitHub Actions 发布流水线（`.github/workflows/release.yml`）；普通 master push 仅触发 CI 冒烟测试与 Gitee 镜像同步（`.github/workflows/sync-gitee.yml`）。
  - 禁止无实质改动频繁发版，发版必须在 `CHANGELOG.md` 中详实记录。

## 4. 已知坑

1. **升级器本地残留安装包冒充检查结论（v1.4.12 修复）**：
   - 现象：更新检查若先读取本地已下载安装包，会把旧版本当成「已就绪」重复弹出升级提示，甚至把已安装的新版本回退覆盖。
   - 规矩：远端版本查询结论绝对优先；磁盘残留仅当版本与远端完全一致时才复用；程序启动时必须自动清理超过 1 小时或版本落后的过期安装包（见 `UpdateService.cs`）。
2. **收集栈出栈模拟按键与浏览器密码插件/原生输入焦点冲突（v1.4.11 修复）**：
   - 现象：收集栈出栈若自己模拟合成 `Ctrl+V`（SendInput），浏览器密码扩展插件因修饰符抖动判定异常，导致输入框失焦、页面闪烁且内容未能写入。
   - 规矩：出栈改为同步回填系统剪贴板后**放行用户自己的物理 Ctrl+V 击键**；出栈结束以「系统剪贴板清空完成即解除守卫」（见 `StackPasteService.cs`）。
3. **Win32 前台窗口锁（Foreground Lock Timeout）导致唤起面板失焦立刻关闭**：
   - 现象：热键唤起主面板时，若前台被其他程序锁定，WPF `Window.Activate()` 失败导致触发 `Deactivated` 事件将面板误关闭。
   - 规矩：唤起时必须调用 Win32 `SetForegroundWindow` 与 `AttachThreadInput` 原生激活链路锁定前台输入（见 `MainWindow.xaml.cs`）。
4. **SQLite 异常断电/强退文件损坏自愈**：
   - 现象：异常断电可能导致 SQLite 抛出 Error 11/26 malformed 错误。
   - 规矩：启动捕获 `IsCorruptDatabase` 后自动重命名备份为 `quickclip.db.corrupt-{timestamp}` 并连同 `-wal`/`-shm` 移走后安全重建空库，确保应用可启动且原始文件可人工抢救（见 `DatabaseService.cs`）。
5. **RapidOcr 模型捆绑打包导致体积膨胀**：
   - 现象：RapidOcrNet 依赖包默认在构建时会拷贝全量拉丁/中文模型至输出目录。
   - 规矩：在 `QuickClip.csproj` 中配置 `RemoveBundledRapidOcrModels` Target 移除内置模型，中文 OCR 统一走按需下载机制。
6. **两个运行时共用 `updates\` 目录导致跨运行时复用（v1.5.1 修复）**：
   - 现象：net8 / net10 两个安装共用同一个 `%LOCALAPPDATA%\QuickClip\updates\`；早期落盘名 `QuickClip-Setup-{版本}.exe` 不带运行时，先落盘的 net10 包会被 net8 客户端当成自己的包复用，装到没有 .NET 10 的机器上。
   - 规矩：本地落盘名必须为 `QuickClip-net{8|10}-{版本}.exe`；`FindRestorableUpdate` / `IsReusablePackage` / `TryApplyPending` 都要核对文件名里的运行时与包内 `VersionInfoOriginalFileName` 的 `-net{N}-` 标记；旧名字只对 net8 生效。
7. **Release 资产顺序不可依赖（v1.5.1 修复）**：
   - 现象：GitHub 的 `assets` 按文件名排序而非上传顺序，旧客户端按「第一个名字含 Setup 的 exe」选包时会误选到另一个运行时的包。
   - 规矩：三个产物里只允许兼容别名 `QuickClip-Setup-win-x64.exe` 含 `Setup`，运行时包命名为 `QuickClip-net8/10-win-x64.exe`，靠命名而不是顺序保证旧客户端只命中别名。

## 5. 需求台账 / 决策日志

- **2026-11-12 (v1.4.13)**：图片卡片增加「识别并翻译」一步流，直接复用卡片内翻译抽屉展示，无需弹出独立 OCR 识别窗口再中转。
- **2026-11-05 (v1.4.12)**：更新检查按磁盘实际安装版本判断，启动时清理过期残留安装包，禁止本地旧包冒充新版本。
- **2026-10-23 (v1.4.11)**：收集栈出栈放行物理 Ctrl+V 键，锁存物理按键连击，解决密码插件下粘贴跳焦点问题。
- **2026-10-22 (v1.4.10)**：条目支持本地右键添加「备注」（支持拼音检索，粘贴不附带）；卡片支持拖出到其他窗口；置顶调整改为显式上移/下移一位。
- **2026-10-21 (v1.4.9)**：增加图片快速保存功能（目录 `images/`，序号由 `image_save_counters` 维护每日自增）；主面板唤起位置支持配置「记住上次位置 / 鼠标处 / 屏幕右侧」。
- **2026-09-19 (v1.0.0)**：确立「100% 纯本地离线，不做云同步」隐私基线，多端流转依赖本地输入法写剪贴板机制；主快捷键接管 Windows 原生 `Win + V`。
