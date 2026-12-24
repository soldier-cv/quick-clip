# QuickClip

<p align="center">
  Windows 的剪贴板历史，按原来的 <code>Win + V</code> 打开，内容只留在这台电脑上。
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="License: MIT"></a>
  <a href="docs/SPECIFICATION.md#五-系统兼容性渲染降级与运行环境"><img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6.svg" alt="Windows 10 | 11"></a>
  <a href="https://github.com/soldier-cv/quick-clip/releases/latest"><img src="https://img.shields.io/github/v/release/soldier-cv/quick-clip?style=flat&labelColor=100F0F&label=release" alt="Latest Release"></a>
  <a href="https://github.com/soldier-cv/quick-clip/stargazers"><img src="https://img.shields.io/github/stars/soldier-cv/quick-clip?style=flat&labelColor=100F0F&label=stars" alt="GitHub Stars"></a>
</p>

<p align="center">
  <a href="https://github.com/soldier-cv/quick-clip/releases/latest"><strong>⬇️ 下载最新版（GitHub Releases）</strong></a>
  &nbsp;·&nbsp;
  <a href="https://gitee.com/huaxudong/quick-clip/releases"><strong>⬇️ Gitee 下载（国内）</strong></a>
</p>

<p align="center">
  <img src="docs/assets/preview.png" width="600" alt="QuickClip 主面板预览">
</p>

---

## 核心特性

- **原键接管**：还是按 `Win + V`，打开的是可搜索、可置顶、可写备注的完整历史。
- **快速找回**：记得复制过却想不起原句，打几个字就行，中文支持拼音首字母。
- **原样贴回**：富文本保留排版，`Shift + Enter` 只贴文字，图片和文字都能直接拖进目标窗口。
- **批量与常用**：收集栈按顺序连续粘贴多条；常用短语保存回复模板，支持 `{date}` 这类占位符。
- **图片与文字识别**：截图二维码直接解码、文字生成二维码给手机扫、截图识字和翻译。
- **只留在本机**：不上传、不要账号；退出或卸载后还原 Windows 原来的剪贴板设置。

---

## 是什么

Windows 自带的剪贴板历史用 `Win + V` 就够顺手，但我平时不够用：记不住几条，也搜不了。QuickClip 换成它的位置，这个键还是原来的键。

复制过的内容只存在这台电脑上，不上传，也没有账号。手机上的内容如果要过来，用微信输入法、搜狗输入法这一类工具就行，它们会把文字放进电脑的剪贴板，QuickClip 接着记下。

退出或卸载之后，Windows 原来的剪贴板设置会还原。

适用：经常在多个窗口之间复制粘贴、需要回头找之前复制过的内容的 Windows 用户。
不做：跨设备同步、云端备份和账号体系；手机内容要过来，借助输入法同步到电脑剪贴板后由 QuickClip 记录。

---

## 快速开始

**大多数人直接下载 `QuickClip-net8-win-x64.exe`**：在 [GitHub Releases](https://github.com/soldier-cv/quick-clip/releases/latest) 或 [Gitee 发行版](https://gitee.com/huaxudong/quick-clip/releases) 下载后双击安装即可。它需要 .NET 8 桌面运行时，没装也没关系，安装包会提示并打开官方下载页。

已经装了 .NET 10 桌面运行时的 Windows 11 用户，也可以选 `QuickClip-net10-win-x64.exe`。

装好后照常复制。要贴以前的内容时，按 `Win + V`，选中后按 `Enter`，或者双击。面板能弹出来，就说明安装成功。

<details>
<summary>三个安装包有什么区别？旧版本自动更新会拿到哪个？</summary>

同一个版本会同时发三个安装包，功能完全一致，只是要求的 .NET 桌面运行时不同，按你机器上已有的运行时选一个：

| 安装包 | 要求 | 适合谁 |
| --- | --- | --- |
| `QuickClip-Setup-win-x64.exe` | [.NET 8 桌面运行时 (x64)](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe) | **兼容别名**，和 net8 包是同一个文件；v1.4.13 及更早版本自动更新时拿到的就是它 |
| `QuickClip-net8-win-x64.exe` | [.NET 8 桌面运行时 (x64)](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe) | 已经装过 .NET 8 的用户 |
| `QuickClip-net10-win-x64.exe` | [.NET 10 桌面运行时 (x64)](https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe) | 已经装 .NET 10 或新装的用户 |

- 三个文件里**只有 `QuickClip-Setup-win-x64.exe` 名字带 `Setup`**：v1.4.13 及更早的客户端按「第一个名字含 Setup 的 exe」选包，而 Release 资产顺序不可依赖（GitHub 按文件名排序），所以旧客户端只会拿到这个 net8 兼容别名。
- 运行时没装也没关系：安装包会提示并打开官方下载页。
- 静默安装（`/SILENT`，自动更新用的就是它）在缺少对应运行时时会直接失败退出，所以自动更新只在运行时已就绪的机器上进行。
- Windows 10 家庭版/专业版不在 .NET 10 的官方支持列表里：net10 安装包在 Win10 上会弹一次确认提示，建议这类机器留在 net8 版本。
- 客户端只会下载与自身运行时匹配的那个包，不会跨运行时安装。

</details>

---

## 部署与升级

- 安装：按上面「快速开始」下载安装包，按向导完成即可，无需额外配置。
- 升级：在托盘图标右键菜单点「检查更新…」，或在「设置 → 关于」中检查；发现新版本会自动下载并升级。也可以直接下载新版安装包覆盖安装，历史记录保留在 `%LOCALAPPDATA%\QuickClip\`。
- 卸载：通过系统「应用和功能」卸载，卸载程序会还原 Windows 自带剪贴板设置。

---

## 配置

日常选项都在应用内「设置」里调整，包括接管系统剪贴板、面板出现位置、快捷键、识字与翻译使用的模型接口等，不需要手动改配置文件。

---

## 日常使用

- **打开和关掉。** 在任何窗口按 `Win + V`，选完就回到刚才的窗口。第一次按下不用等，开机时窗口已经准备好了。
- **搜索。** 记得复制过，但想不起原句。打几个字就行；中文可以打拼音首字母，`sjjg` 能找到「设计架构」。
- **贴回去。** 从网页复制的一段，贴回 Word 时排版还在。贴进终端或代码编辑器时按 `Shift + Enter`，只贴文字。前 9 条不用选，直接按 `1` 到 `9`。
- **拖出去。** 一张图要丢进聊天窗口，按住卡片拖过去，不用先保存成文件。文字拖进输入框也一样。拖动时内容跟着指针。
- **备注。** 同样一段配置复制了三次，过后分不清哪次是哪次。右键写一句「测试环境」。下次搜这句就能找到。备注只给你自己看，贴出去的还是原来的内容。
- **置顶。** 一个地址这周要反复贴。钉住之后它一直在最上面，不会被后面的复制挤走。顺序不对就上移、下移一位。
- **先别记。** 要复制密码了。先在托盘里暂停，贴完再打开，这条就不会留在历史里。

## 还可以

- **一次贴很多条。** 表格里有十个格子要填，内容散落在网页和聊天记录里。打开收集栈（`Ctrl + Shift + S`），按顺序复制好，到表格里连续按 `Ctrl + V`，一个格子一条。多行文字可以按行拆开。最后一条贴完后，再按一次不会重复贴。
- **常用短语。** 每天要发的那句回复，不用再翻上一封。保存成短语，下次点一下。里面写 `{date}`，贴出去就是今天的日期。偶尔要改两个字，贴之前改，保存的那一条不动。
- **图片。** 截图要留给同事，点一下就按日期存进文件夹，下次还能在文件夹里直接定位。对照着画图时，把图钉在桌面上，滚轮放大，按住 `Ctrl` 滚动把它调淡，底下的窗口还能看见。
- **二维码。** 电脑上操作，网页里是一个二维码，以前得截图、找解码网站、再打开链接。现在截完图，卡片上直接出现里面的文字，点一下就复制。反过来，电脑上的一段文字要给手机，悬停生成二维码，扫一下就到了。
- **识字。** 一张截图里有一段字，选不中、复制不了。点识别，改掉认错的字，再复制。
- **翻译。** 复制来的一段英文要贴进回复里。在卡片上翻成中文，确认后直接贴出去，不用再打开翻译网页。截图里的英文也一样，点一下「识别并翻译」就行。识字和翻译可以用系统自带的，也可以填你自己的模型接口。
- **面板位置。** 一块屏幕上窗口已经很多，面板每次都出现在屏幕右侧，不挡正在看的内容。也可以让它出现在鼠标旁边，或者记住上次放的地方。

---

## 界面

<p align="center">
  <img src="docs/assets/history.png" width="420" alt="更长的历史列表，文本和文件混在一起">
</p>

<p align="center">
  <img src="docs/assets/snippets.png" width="420" alt="常用短语，按分类保存回复和带占位符的模板">
</p>

<p align="center">
  <img src="docs/assets/snippet-edit.png" width="420" alt="编辑一条常用短语，点一下插入日期、时间这些占位符">
</p>

---

## 快捷键

| 按键 | 作用范围 | 说明 |
| :--- | :--- | :--- |
| `Win + V` | 全局 | 打开 / 隐藏 QuickClip 主面板 |
| `Enter` | 主面板 | 粘贴选中条目（保留富文本样式与文件对象） |
| `Shift + Enter` | 主面板 | 纯文本粘贴（剥离网页/Word 格式或提取文件纯路径） |
| `1` ~ `9` | 主面板 | 极速直贴列表第 1～9 项 |
| `↑` / `↓` | 主面板 | 顺次上下移动选中项 |
| `Ctrl + C` | 主面板 | 仅将选中项复制回系统剪贴板，不触发自动粘贴 |
| `Delete` | 主面板 | 删除选中条目（同步清理缩略图） |
| `Ctrl + P` | 主面板 | 切换窗口置顶（保持面板常驻，适合连续填表） |
| `Ctrl + Shift + V` | 全局 | 纯文本贴出当前剪贴板最新内容 |
| `Ctrl + Shift + S` | 全局 | 开启 / 关闭收集栈（顺次粘贴会话） |
| `Ctrl + V` | 收集栈激活时 | 按出栈顺序顺次贴出下一条 |
| `Esc` | 任意窗口 | 隐藏面板 / 退出收集栈 / 关闭贴图或弹窗 |

---

## 常见问题

<details>
<summary><strong>按 Win + V 无法呼出或弹出了 Windows 自带剪贴板？</strong></summary>

1. 检查桌面右下角系统托盘是否已有 QuickClip 图标；若未运行，从开始菜单启动。  
2. 若弹出的是系统自带剪贴板，请打开 QuickClip「设置 → 常规」，勾选「接管系统剪贴板」。  
3. 若目标窗口为管理员权限（高完整性级别），请将 QuickClip 也以管理员权限运行，以避免系统跨权限拦截快捷键。
</details>

<details>
<summary><strong>手机复制的内容，电脑上可以自动看到吗？</strong></summary>

QuickClip 自己不同步，也不上传。微信输入法、搜狗输入法这类工具可以把手机上的文字放进电脑剪贴板，放进来之后会被记进历史。
</details>

<details>
<summary><strong>剪贴板数据保存在哪里？如何彻底卸载？</strong></summary>

- **数据存放**：所有配置、数据库与图片缓存均保存在 `%LOCALAPPDATA%\QuickClip\` 目录中，不污染其他路径。  
- **安全卸载**：通过系统「应用和功能」正常卸载，卸载程序会自动按备份还原 Windows 系统自带剪贴板与注册表设置。
</details>

<details>
<summary><strong>如何检查与获取版本更新？</strong></summary>

在 QuickClip 托盘图标右键菜单中点击「检查更新…」，或在「设置 → 关于」中检查。发现新版本将通过国内高速镜像自动下载并无感升级。
</details>

---

## 已知限制

- 仅支持 Windows 10 / 11，没有 macOS、Linux 版本，也不做手机端或跨设备同步。
- 静默安装（`/SILENT`）在缺少对应 .NET 桌面运行时时会直接失败，自动更新只在运行时就绪的机器上进行。
- Windows 10 家庭版/专业版不在 .NET 10 官方支持列表内，建议这类机器使用 net8 安装包。
- 目标窗口以管理员权限运行时，需要 QuickClip 也以管理员权限运行，否则快捷键可能被系统拦截。
- 识字和翻译的效果取决于系统组件或你自己配置的模型接口。

---

## 📚 文档与开发

| 文档 | 内容 |
| :-- | :-- |
| [docs/SPECIFICATION.md](docs/SPECIFICATION.md) | 产品定位、功能全景矩阵、核心架构与系统兼容性基线 |
| [AGENTS.md](AGENTS.md) | Agent 规范、开发准则与命令速查 |
| [CHANGELOG.md](CHANGELOG.md) | 逐版本更新记录与修复明细 |
| [docs/preview.html](docs/preview.html) | 界面结构与配色预览页 |

### 从源码构建

开发运行环境需安装 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（编 net10 包再加装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)）及 Windows 10 (1809+) / Windows 11。

```powershell
# 本地运行与调试
dotnet run --project src/QuickClip/QuickClip.csproj

# 本地发布 Release 独立包（默认 net8）
dotnet publish src/QuickClip/QuickClip.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=false -o publish/fdd

# net10 版本：同一份源码换 TFM 再编一次
dotnet publish src/QuickClip/QuickClip.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=false -p:QuickClipTfm=net10.0-windows10.0.19041.0 -o publish/fdd-net10
```

两个 TFM 的编译与测试：

```powershell
dotnet test QuickClip.sln -p:QuickClipTfm=net8.0-windows10.0.19041.0
dotnet test QuickClip.sln -p:QuickClipTfm=net10.0-windows10.0.19041.0
```

安装包使用 Inno Setup 编译 `setup/QuickClip.iss`，运行时主版本与待打包目录通过环境变量传入：

```powershell
$env:QUICKCLIP_VERSION = '<version>'   # 要打包的版本号
$env:QUICKCLIP_RUNTIME_MAJOR = '8'                      # 或 10
$env:QUICKCLIP_PUBLISH_DIR = (Resolve-Path publish/fdd).Path
& 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe' setup\QuickClip.iss
# 产出 publish/setup/QuickClip-net8-win-x64.exe
```

---

## 🤝 参与贡献

欢迎提交缺陷修复与改进建议：

- **反馈问题**：通过 [Issue 模板](.github/ISSUE_TEMPLATE) 提交缺陷报告或功能建议，请尽量附上复现步骤与系统版本。
- **提交代码**：Fork 本仓库后开分支开发，按 [PR 模板](.github/pull_request_template.md) 提交 Pull Request，并确保本地 `dotnet build QuickClip.sln -c Debug` 零错误零警告。

---

## 🙏 致谢与开源协议

感谢 [@wlight](https://github.com/wlight) 以及所有提出反馈、贡献 Star 的朋友。 
在功能探索上，从 Linux.do OneClip作者分享了解到有收集栈（批量顺次粘贴）的使用需求。
界面采用 [WPF-UI](https://github.com/lepoco/wpfui) 现代化控件库构建。

本项目基于 [MIT 许可证](LICENSE) 开源发布。
