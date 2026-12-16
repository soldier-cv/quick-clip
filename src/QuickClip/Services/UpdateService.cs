using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace QuickClip.Services;

/// <summary>
/// 发布渠道：统一采用依赖运行时的轻量安装包。
/// </summary>
public enum ReleaseChannel
{
    Setup
}

/// <summary>已下载、等待用户安装的更新。</summary>
public sealed class PendingUpdate
{
    public required string Version { get; init; }
    public required string TagName { get; init; }
    public required string LocalPath { get; init; }
    public required ReleaseChannel Channel { get; init; }

    /// <summary>
    /// 这个安装包对应的 .NET 主版本（8 / 10）。
    /// updates 目录是两个运行时共用的，必须显式记录：跨运行时复用包会装到缺运行时的机器上。
    /// </summary>
    public required int RuntimeMajor { get; init; }
}

/// <summary>自动下载更新失败的信息。</summary>
public sealed class DownloadFailedInfo
{
    public required string Version { get; init; }
    public required string TagName { get; init; }
    public required string DownloadUrl { get; init; }
    public required string ErrorMessage { get; init; }
    public required DateTime FailedTimeUtc { get; init; }
}

/// <summary>更新流程当前阶段（检查与下载拆开，避免界面长时间停在「正在检查」）。</summary>
public enum UpdatePhase
{
    Idle,
    Checking,
    Downloading,
    Ready,
    Failed,
    UpToDate
}

/// <summary>下载地址预检结果：附件被清理时（404/410）要改道，其他异常照旧尝试下载。</summary>
internal enum DownloadUrlState
{
    Unknown,
    Available,
    Missing
}

/// <summary>更新流程快照，供设置页/托盘即时刷新。</summary>
public sealed class UpdateActivity
{
    public UpdatePhase Phase { get; init; } = UpdatePhase.Idle;
    public string Message { get; init; } = string.Empty;
    public string? TagName { get; init; }
    public long BytesReceived { get; init; }
    public long BytesTotal { get; init; }
}

/// <summary>
/// 版本检查、安装包下载、12小时调度与7次重试。
/// 
/// @author xudong.hua,gemini
/// @since 2026-08-19 16:18 星期三
/// </summary>
public sealed class UpdateService : IDisposable
{
    private const string RepoOwner = "soldier-cv";
    private const string RepoName = "quick-clip";
    private const string LatestReleaseApi = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    private const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    private const string LatestReleasePageUrl = $"{ReleasesPageUrl}/latest";

    // Gitee 镜像通道（国内优先）
    private const string GiteeOwner = "huaxudong";
    private const string GiteeRepo = "quick-clip";
    private const string GiteeLatestReleaseApi = $"https://gitee.com/api/v5/repos/{GiteeOwner}/{GiteeRepo}/releases/latest";
    private const string GiteeReleasesPageUrl = $"https://gitee.com/{GiteeOwner}/{GiteeRepo}/releases";
    internal const string InstalledMarkerFileName = "QuickClip.installed";
    private const string AutoApplyStampFileName = "auto-apply.stamp";
    private static readonly TimeSpan AutoApplyDeferral = TimeSpan.FromHours(24);
    private const long MaxDownloadBytes = 400L * 1024 * 1024;

    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan NormalInterval = TimeSpan.FromHours(12);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(3);
    private const int MaxRetryAttempts = 7;

    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(6);
    /// <summary>镜像已有可用新版本时的 GitHub 复核超时。</summary>
    private static readonly TimeSpan StaleProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PageFallbackTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DownloadProbeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan ProgressUiInterval = TimeSpan.FromMilliseconds(200);

    private readonly HttpClient _http = CreateHttpClient();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppPaths? _paths;
    private SettingsService? _settings;
    private System.Threading.Timer? _scheduleTimer;
    private int _consecutiveFailures;
    private string? _notifiedFoundTag;
    private string? _notifiedFailTag;
    private string? _notifiedReadyTag;
    private DateTime _lastProgressUiUtc = DateTime.MinValue;

    /// <summary>当前进程内程序集版本（真正在跑的代码版本）。</summary>
    public static string CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    /// <summary>
    /// 当前进程真正运行的 .NET 主版本（net8 安装跑在 8，net10 安装跑在 10）。
    /// 同一版本会同时发布 net8/net10 两个安装包，更新时必须按它选包：
    /// net8 客户端绝不安装 net10 包，反之亦然。
    /// </summary>
    public static int CurrentRuntimeMajor => Environment.Version.Major;

    /// <summary>
    /// 磁盘上已安装的版本：取「运行中程序集版本」与「exe 文件版本」中较大者。
    ///
    /// 更新包写入磁盘后，旧进程会一直运行到用户退出/重启为止；此时运行版本已经落后于磁盘版本。
    /// 判断「有没有新版本、能不能安装」必须按磁盘版本算，否则旧进程会把已经装好的版本
    /// 当成新版本重复提示、重复下载，甚至把新版降级回旧版。
    /// </summary>
    public static string InstalledVersion => PickInstalledVersion(CurrentVersion, ResolveOnDiskExePath());

    /// <summary>
    /// 磁盘上正在生效的程序 exe：优先取程序集所在目录（安装目录/绿色目录）里的 QuickClip.exe，
    /// 取不到再退回当前进程路径。不能用进程路径兜底测试宿主等场景。
    /// </summary>
    private static string? ResolveOnDiskExePath()
    {
        try
        {
            string local = Path.Combine(AppContext.BaseDirectory, "QuickClip.exe");
            if (File.Exists(local))
            {
                return local;
            }
        }
        catch
        {
            // 目录不可读时不阻塞更新判断
        }

        return Environment.ProcessPath;
    }

    /// <summary>按运行版本与指定 exe 的文件版本挑选更高者（便于测试）。</summary>
    internal static string PickInstalledVersion(string runningVersion, string? exePath)
    {
        try
        {
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                string? fileVersion = NormalizeVersion(FileVersionInfo.GetVersionInfo(exePath).FileVersion);
                if (fileVersion != null && IsNewer(fileVersion, runningVersion))
                {
                    return fileVersion;
                }
            }
        }
        catch
        {
            // 读不到文件版本（权限/损坏）时退回运行版本
        }

        return runningVersion;
    }

    /// <summary>把 "1.4.11.0"、"v1.4.11" 之类规范化为 "1.4.11"；无法解析返回 null。</summary>
    internal static string? NormalizeVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        return TryParseVersion(value, out int[] parts) ? $"{parts[0]}.{parts[1]}.{parts[2]}" : null;
    }

    /// <summary>判断安装包文件的版本号是否与目标版本一致（防止复用同名旧包）。</summary>
    internal static bool MatchesFileVersion(string path, string expectedVersion)
    {
        try
        {
            string? actual = NormalizeVersion(FileVersionInfo.GetVersionInfo(path).FileVersion);
            string? expected = NormalizeVersion(expectedVersion);
            return actual != null && expected != null &&
                   string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 已下载的安装包能否直接复用：运行时标记必须一致、包内版本能读就必须与期望一致；
    /// 读不到版本资源时只能靠发布体积确认（否则宁可重下）。
    /// </summary>
    internal static bool IsReusablePackage(
        string path, string expectedVersion, long expectedSize, int runtimeMajor, string? expectedSha256 = null)
    {
        try
        {
            if (!IsUsablePackageFile(path) || !PackageMatchesRuntime(path, runtimeMajor))
            {
                return false;
            }

            long size = new FileInfo(path).Length;
            string? actual = NormalizeVersion(FileVersionInfo.GetVersionInfo(path).FileVersion);
            if (actual == null)
            {
                if (expectedSize <= 0 || size != expectedSize)
                {
                    return false;
                }

                return MatchesSha256(path, expectedSha256);
            }

            string? expected = NormalizeVersion(expectedVersion);
            if (expected == null || !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (expectedSize > 0 && size != expectedSize)
            {
                return false;
            }

            return MatchesSha256(path, expectedSha256);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 安装包版本是否可接受：能读到版本号就必须与期望一致；
    /// 读不到版本资源（1.2.1 之前的老包/被剥离版本信息）时不阻断，避免更新链彻底失效。
    /// </summary>
    internal static bool PackageVersionAccepts(string path, string expectedVersion)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            string? actual = NormalizeVersion(FileVersionInfo.GetVersionInfo(path).FileVersion);
            if (actual == null)
            {
                return true;
            }

            string? expected = NormalizeVersion(expectedVersion);
            return expected != null && string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>安装包文件是否可用：存在且不是空壳（中断的下载/占位文件不能当安装包）。</summary>
    internal static bool IsUsablePackageFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        try
        {
            return File.Exists(path) && new FileInfo(path).Length >= 1024;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>本地落盘名：QuickClip-net{运行时}-{版本}.exe。</summary>
    internal const string LocalPackagePrefix = "QuickClip-net";

    /// <summary>
    /// updates 目录由 net8 / net10 两个安装共用，落盘名必须带运行时，
    /// 否则先落盘的 net10 包会被 net8 客户端当成自己的包复用。
    /// </summary>
    internal static string LocalPackageFileName(int runtimeMajor, string version) =>
        $"{LocalPackagePrefix}{runtimeMajor}-{version}.exe";

    /// <summary>安装包内嵌的运行时标记（来自安装器 VERSIONINFO 的 OriginalFileName）。</summary>
    internal static int? ReadEmbeddedRuntimeMajor(string path)
    {
        try
        {
            string? original = FileVersionInfo.GetVersionInfo(path).OriginalFilename;
            return ParseRuntimeMajorFromName(original);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>从文件名里取 -net{8|10}- 标记；没有标记返回 null。</summary>
    internal static int? ParseRuntimeMajorFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string value = Path.GetFileName(name.Trim());
        int marker = value.IndexOf("-net", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            return null;
        }

        int start = marker + 4;
        int end = start;
        while (end < value.Length && char.IsDigit(value[end]))
        {
            end++;
        }

        if (end == start || end >= value.Length || value[end] != '-')
        {
            return null;
        }

        return int.TryParse(value[start..end], out int major) ? major : null;
    }

    /// <summary>
    /// 包内嵌的运行时标记是否与当前运行时一致。
    /// 读到标记就必须相等（把 net10 包改名成 net8 也不会被误用）；
    /// 读不到标记（老包装器/测试替身）时放行，交给文件名与安装器自身的运行时检测兜底。
    /// </summary>
    internal static bool PackageMatchesRuntime(string path, int runtimeMajor)
    {
        int? embedded = ReadEmbeddedRuntimeMajor(path);
        return embedded == null || embedded == runtimeMajor;
    }

    /// <summary>
    /// 解析本地安装包名：QuickClip-net{运行时}-{版本}.exe。
    /// v1.5.0 及更早保存的是 QuickClip-Setup-{版本}.exe，内容固定是 net8 包，只对 net8 放行（避免重下）。
    /// </summary>
    internal static bool TryParseLocalPackage(string path, int runtimeMajor, out string version)
    {
        version = string.Empty;
        string name = Path.GetFileName(path);
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string prefix = $"{LocalPackagePrefix}{runtimeMajor}-";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length + 4)
        {
            version = name[prefix.Length..^4];
            return true;
        }

        const string legacyPrefix = "QuickClip-Setup-";
        if (runtimeMajor == 8 &&
            name.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase) &&
            name.Length > legacyPrefix.Length + 4)
        {
            version = name[legacyPrefix.Length..^4];
            return true;
        }

        return false;
    }

    /// <summary>
    /// 这个待安装包能否给指定运行时用：运行时一致（结构 + 包内容）+ 文件可用 + 版本更高。
    /// 纯函数，跨运行时复用场景直接用它做回归测试。
    /// </summary>
    internal static bool CanApplyPending(PendingUpdate pending, int runtimeMajor, string installedVersion) =>
        pending.RuntimeMajor == runtimeMajor &&
        IsUsablePackageFile(pending.LocalPath) &&
        PackageMatchesRuntime(pending.LocalPath, runtimeMajor) &&
        IsNewer(pending.Version, installedVersion);

    /// <summary>是否存在「版本高于磁盘上已安装版本」且属于当前运行时的待安装包，可安全提示/安装。</summary>
    public bool HasActionablePending =>
        Pending is { } pending && CanApplyPending(pending, CurrentRuntimeMajor, InstalledVersion);

    /// <summary>安装目录旁有 QuickClip.installed 才视为安装版（绿色版不得改写自启动）。</summary>
    public static bool IsInstalledCopy()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return false;
        }

        string? dir = Path.GetDirectoryName(exe);
        return !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, InstalledMarkerFileName));
    }

    /// <summary>启动时是否应自动安装已下载包（开机自启、24h 内已尝试过则否）。</summary>
    public bool ShouldAutoApplyOnStartup()
    {
        if (!HasActionablePending)
        {
            return false;
        }

        return !IsAutoApplyDeferred(Pending!.Version);
    }

    /// <summary>当前发布渠道：固定为安装版。</summary>
    public static ReleaseChannel CurrentChannel => ReleaseChannel.Setup;

    public static string ChannelLabel => "安装版";

    /// <summary>已下载更新后的动作文案：启动 Setup 安装程序。</summary>
    public static string ApplyActionLabel => "立即更新";

    /// <summary>下载完成后的托盘/设置提示。</summary>
    public static string ReadyNotifyText(string tagName) =>
        $"发现新版本 {tagName}，已下载。点击即可安装，或下次手动启动自动安装";

    public static string FoundNotifyText(string tagName) =>
        $"发现新版本 {tagName}，正在下载";

    public static string ReadyStatusText(string tagName) =>
        $"新版本 {tagName} 已下载就绪。点击「立即更新」将退出并静默安装；下次手动启动也会自动安装。";

    public static string DownloadFailedStatusText(string tagName) =>
        $"发现新版本 {tagName}，自动下载失败。可点击右侧按钮直接在浏览器中下载安装包。";

    /// <summary>设置页「关于」区更新状态文案；空字符串表示保持当前显示。</summary>
    public static string ResolveStatusText(
        PendingUpdate? pending,
        bool pendingFileExists,
        DownloadFailedInfo? failed,
        UpdateActivity activity)
    {
        if (pending != null && pendingFileExists && IsNewer(pending.Version, InstalledVersion))
        {
            return ReadyStatusText(pending.TagName);
        }

        return activity.Phase switch
        {
            UpdatePhase.Checking => string.IsNullOrEmpty(activity.Message) ? "正在检查更新…" : activity.Message,
            UpdatePhase.Downloading => string.IsNullOrEmpty(activity.Message)
                ? FoundNotifyText(activity.TagName ?? "")
                : activity.Message,
            UpdatePhase.Failed => failed != null
                ? DownloadFailedStatusText(failed.TagName)
                : (string.IsNullOrEmpty(activity.Message) ? "检查更新失败" : activity.Message),
            UpdatePhase.UpToDate => string.IsNullOrEmpty(activity.Message)
                ? $"当前已是最新版本 v{InstalledVersion}"
                : activity.Message,
            UpdatePhase.Ready => activity.TagName != null
                ? ReadyStatusText(activity.TagName)
                : (string.IsNullOrEmpty(activity.Message) ? "新版本已下载就绪" : activity.Message),
            _ => activity.Message
        };
    }

    public PendingUpdate? Pending { get; private set; }

    /// <summary>自动下载失败时的标记信息（为 null 表示无失败）。</summary>
    public DownloadFailedInfo? DownloadFailed { get; private set; }

    public UpdateActivity Activity { get; private set; } = new() { Phase = UpdatePhase.Idle };

    /// <summary>待安装更新变化（可能来自后台线程，订阅方需切回 UI）。</summary>
    public event Action<PendingUpdate?>? PendingChanged;

    /// <summary>下载失败状态变化。</summary>
    public event Action<DownloadFailedInfo?>? DownloadFailedChanged;

    /// <summary>检查/下载阶段变化（可能来自后台线程）。</summary>
    public event Action<UpdateActivity>? ActivityChanged;

    /// <summary>需要提示用户时触发（title, message）。</summary>
    public event Action<string, string>? UserNotify;

    /// <summary>已下载的更新就绪、可点击安装时触发（可能来自后台线程，订阅方需切回 UI）。</summary>
    public event Action<PendingUpdate>? InstallReady;

    public void Attach(AppPaths paths, SettingsService settings)
    {
        _paths = paths;
        _settings = settings;
        paths.EnsureCreated();
        TryRestorePending();
    }

    /// <summary>启动后台自动更新调度任务（启动 8 秒后首次执行，通过后每 12 小时一次，失败最多重试 7 次）。</summary>
    public void StartSilentChecks()
    {
        _scheduleTimer?.Dispose();
        _consecutiveFailures = 0;
        _scheduleTimer = new System.Threading.Timer(
            _ => _ = ExecuteScheduledCheckAsync(),
            null,
            InitialDelay,
            Timeout.InfiniteTimeSpan);
        DebugLog.Log($"已启动自动更新调度器：将在 {InitialDelay.TotalSeconds} 秒后执行首次检查");
    }

    /// <summary>
    /// 执行定时检查任务：成功则 12 小时后再次检查；失败重试，7 次失败后暂停重试等待下一次 12 小时常规任务。
    /// 无论成功、失败还是抛异常，都必须排下一次检查——一次未处置的异常不能让它从此不再检查更新。
    /// </summary>
    private async Task ExecuteScheduledCheckAsync()
    {
        var settings = _settings;
        if (settings == null || !settings.AutoCheckUpdates)
        {
            _scheduleTimer?.Change(NormalInterval, Timeout.InfiniteTimeSpan);
            return;
        }

        TimeSpan next = NormalInterval;
        try
        {
            DebugLog.Log($"开始执行自动更新检查 (连续失败重试计数: {_consecutiveFailures}/{MaxRetryAttempts})");
            var result = await CheckAndDownloadAsync(interactive: false);

            if (result.Status is UpdateCheckStatus.UpToDate or UpdateCheckStatus.Ready)
            {
                _consecutiveFailures = 0;
                next = NormalInterval;
                settings.SetLastUpdateCheckUtc(DateTime.UtcNow);
                DebugLog.Log($"自动更新检查通过（状态: {result.Status}），安排下一次检查在 {NormalInterval.TotalHours} 小时后");

                if (result.Status == UpdateCheckStatus.Ready && result.Pending != null)
                {
                    NotifyReadyOnce(result.Pending);
                }
                return;
            }

            // 失败分支（接口失败或下载失败）
            _consecutiveFailures++;
            if (_consecutiveFailures <= MaxRetryAttempts)
            {
                next = RetryInterval;
                DebugLog.Log($"自动检查更新失败 ({_consecutiveFailures}/{MaxRetryAttempts})：{result.Message}，将在 {RetryInterval.TotalMinutes} 分钟后重试");
            }
            else
            {
                _consecutiveFailures = 0;
                next = NormalInterval;
                DebugLog.Log($"自动检查更新已连续失败 {MaxRetryAttempts} 次，暂停重试，等待下个 12 小时常规调度周期");
                settings.SetLastUpdateCheckUtc(DateTime.UtcNow);
            }
        }
        catch (Exception ex)
        {
            DebugLog.LogException("自动更新检查异常，按失败处理并继续调度", ex);
            _consecutiveFailures++;
            next = _consecutiveFailures <= MaxRetryAttempts ? RetryInterval : NormalInterval;
            if (_consecutiveFailures > MaxRetryAttempts)
            {
                _consecutiveFailures = 0;
            }
        }
        finally
        {
            _scheduleTimer?.Change(next, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// 检查是否有更新版本。
    /// 策略：Gitee API 优先（国内毫秒级直连）；失败时自动降级到 GitHub API 与 GitHub Releases 页面回退。
    /// Gitee 返回可用新版本或「已是最新」时都会限时复核 GitHub：镜像可能落后但仍高于本机，
    /// 只信 Gitee 会把国内用户按在中间版本上。
    /// </summary>
    public async Task<UpdateCheckResult> CheckForUpdateAsync()
    {
        // 1. 优先尝试 Gitee API（国内无障碍、速度极快）
        var gitee = await TryCheckViaGiteeApiAsync();
        if (gitee.Status == UpdateCheckStatus.UpdateAvailable)
        {
            // 镜像高于本机但仍可能落后权威源：限时对照 GitHub。
            var probe = await TryCheckViaApiAsync(StaleProbeTimeout);
            return PreferAuthoritativeUpdate(gitee, probe);
        }

        if (gitee.Status == UpdateCheckStatus.UpToDate)
        {
            var mirror = await TryCheckViaApiAsync();
            if (mirror.Status == UpdateCheckStatus.UpdateAvailable)
            {
                DebugLog.Log($"Gitee 显示已是最新，但 GitHub 有 {mirror.Release?.TagName}，按 GitHub 结果更新");
                return mirror;
            }

            return gitee;
        }

        DebugLog.Log($"Gitee 检查更新未成功，降级尝试 GitHub API: {gitee.Message}");

        // 2. 备选尝试 GitHub API
        var api = await TryCheckViaApiAsync();
        if (api.Status != UpdateCheckStatus.Failed)
        {
            return api;
        }

        DebugLog.Log($"GitHub API 不可用，回退 Releases 页面: {api.Message}");

        // 3. 备选尝试 GitHub Releases 页面解析回退
        var page = await TryCheckViaLatestPageAsync();
        if (page.Status != UpdateCheckStatus.Failed)
        {
            return page;
        }

        return UpdateCheckResult.Fail(
            $"检查更新失败（已尝试 Gitee 与 GitHub）：{gitee.Message} / {api.Message}。可手动访问 {GiteeReleasesPageUrl} 或 {ReleasesPageUrl}");
    }

    /// <summary>
    /// Gitee 已返回可用新版本时，如何对待 GitHub 复核结果。
    /// 权威源更高 → 采用权威源；复核失败 → 维持镜像并标明仅确认到来源。
    /// </summary>
    internal static UpdateCheckResult PreferAuthoritativeUpdate(
        UpdateCheckResult mirrorAvailable, UpdateCheckResult probe)
    {
        if (mirrorAvailable.Status != UpdateCheckStatus.UpdateAvailable || mirrorAvailable.Release == null)
        {
            return mirrorAvailable;
        }

        if (probe.Status == UpdateCheckStatus.UpdateAvailable && probe.Release != null)
        {
            if (IsNewer(probe.Release.Version, mirrorAvailable.Release.Version))
            {
                return probe;
            }

            // 同版本时保留 Gitee 下载地址，把 GitHub 权威摘要与体积并入（两侧安装包字节完全一致）。
            if (string.Equals(
                NormalizeVersion(probe.Release.Version),
                NormalizeVersion(mirrorAvailable.Release.Version),
                StringComparison.OrdinalIgnoreCase))
            {
                string? mergedSha = string.IsNullOrWhiteSpace(mirrorAvailable.Release.Sha256)
                    ? probe.Release.Sha256
                    : mirrorAvailable.Release.Sha256;
                long mergedSize = mirrorAvailable.Release.AssetSize > 0
                    ? mirrorAvailable.Release.AssetSize
                    : probe.Release.AssetSize;
                if (mergedSha != mirrorAvailable.Release.Sha256 || mergedSize != mirrorAvailable.Release.AssetSize)
                {
                    return UpdateCheckResult.UpdateAvailable(new ReleaseInfo
                    {
                        Version = mirrorAvailable.Release.Version,
                        TagName = mirrorAvailable.Release.TagName,
                        DownloadUrl = mirrorAvailable.Release.DownloadUrl,
                        AssetSize = mergedSize,
                        Notes = mirrorAvailable.Release.Notes,
                        AssetNames = mirrorAvailable.Release.AssetNames,
                        Sha256 = mergedSha,
                        AssetName = mirrorAvailable.Release.AssetName
                    });
                }
            }
        }

        if (probe.Status == UpdateCheckStatus.Failed)
        {
            string tag = mirrorAvailable.Release.TagName;
            string detail = string.IsNullOrWhiteSpace(probe.Message) ? "未完成" : probe.Message!;
            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.UpdateAvailable,
                Release = mirrorAvailable.Release,
                Message = $"发现新版本 {tag}（仅确认到 Gitee；GitHub 复核未完成：{detail}）"
            };
        }

        return mirrorAvailable;
    }

    private async Task<UpdateCheckResult> TryCheckViaGiteeApiAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, GiteeLatestReleaseApi);
            request.Headers.TryAddWithoutValidation("User-Agent", $"QuickClip/{CurrentVersion}");
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            using var cts = new CancellationTokenSource(ApiTimeout);
            using var response = await _http.SendAsync(request, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                DebugLog.Log($"检查 Gitee 更新 API 失败: HTTP {code}");
                return UpdateCheckResult.Fail($"Gitee HTTP {code}");
            }

            var dto = await response.Content.ReadFromJsonAsync<GitHubReleaseDto>();
            if (dto == null || string.IsNullOrEmpty(dto.TagName))
            {
                return UpdateCheckResult.Fail("无法解析 Gitee API 响应");
            }

            return FinishCheck(BuildReleaseInfo(dto), "Gitee API");
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException or OperationCanceledException)
        {
            DebugLog.LogException("检查 Gitee 更新 API 超时", ex);
            return UpdateCheckResult.Fail("连接 Gitee API 超时");
        }
        catch (Exception ex)
        {
            DebugLog.LogException("检查 Gitee 更新 API 异常", ex);
            return UpdateCheckResult.Fail(ex.Message);
        }
    }

    private Task<UpdateCheckResult> TryCheckViaApiAsync() =>
        TryCheckViaApiAsync(ApiTimeout);

    private async Task<UpdateCheckResult> TryCheckViaApiAsync(TimeSpan timeout)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            ApplyGitHubHeaders(request, api: true);

            using var cts = new CancellationTokenSource(timeout);
            using var response = await _http.SendAsync(request, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                string body = await ReadBodySnippetAsync(response);
                string limit = response.Headers.TryGetValues("X-RateLimit-Remaining", out var rem)
                    ? $" remaining={string.Join(',', rem)}"
                    : string.Empty;
                DebugLog.Log($"检查更新 API 失败: HTTP {code}{limit} {body}");
                string detail = code == 404
                    ? "仓库尚无 Releases 或地址不可用"
                    : code == 403
                        ? "HTTP 403（接口被拒或额度用尽）"
                        : $"HTTP {code}";
                return UpdateCheckResult.Fail(detail);
            }

            var dto = await response.Content.ReadFromJsonAsync<GitHubReleaseDto>();
            if (dto == null || string.IsNullOrEmpty(dto.TagName))
            {
                return UpdateCheckResult.Fail("无法解析 GitHub API 响应");
            }

            return FinishCheck(BuildReleaseInfo(dto), "API");
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException or OperationCanceledException)
        {
            DebugLog.LogException("检查更新 API 超时", ex);
            return UpdateCheckResult.Fail("连接 GitHub API 超时");
        }
        catch (Exception ex)
        {
            DebugLog.LogException("检查更新 API 异常", ex);
            return UpdateCheckResult.Fail(ex.Message);
        }
    }

    /// <summary>不经过 api.github.com：跟随 /releases/latest 跳转到 /releases/tag/vX.Y.Z。</summary>
    private async Task<UpdateCheckResult> TryCheckViaLatestPageAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleasePageUrl);
            ApplyGitHubHeaders(request, api: false);

            using var cts = new CancellationTokenSource(PageFallbackTimeout);
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                DebugLog.Log($"检查更新页面失败: HTTP {(int)response.StatusCode}");
                return UpdateCheckResult.Fail($"HTTP {(int)response.StatusCode}");
            }

            string? final = response.RequestMessage?.RequestUri?.AbsolutePath
                            ?? response.Headers.Location?.OriginalString;
            if (!TryParseTagFromLatestUrl(final, out string tag, out string version))
            {
                return UpdateCheckResult.Fail("无法从 Releases 页面解析版本号");
            }

            var release = new ReleaseInfo
            {
                Version = version,
                TagName = tag,
                DownloadUrl = BuildDirectDownloadUrl(tag, CurrentRuntimeMajor),
                AssetSize = 0,
                AssetName = SetupAssetName(CurrentRuntimeMajor)
            };
            return FinishCheck(release, "页面");
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException or OperationCanceledException)
        {
            DebugLog.LogException("检查更新页面超时", ex);
            return UpdateCheckResult.Fail("连接 GitHub 页面超时");
        }
        catch (Exception ex)
        {
            DebugLog.LogException("检查更新页面异常", ex);
            return UpdateCheckResult.Fail(ex.Message);
        }
    }

    private UpdateCheckResult FinishCheck(ReleaseInfo release, string source)
    {
        DebugLog.Log(
            $"检查更新完成({source}): 最新 {release.TagName}，当前 v{CurrentVersion}，磁盘 v{InstalledVersion}，" +
            $"渠道 {CurrentChannel}，运行时 .NET {CurrentRuntimeMajor}");

        // 以磁盘上的版本为准：旧进程（更新包已落盘但尚未重启）不能再把已安装版本当成新版本。
        if (!IsNewer(release.Version, InstalledVersion))
        {
            return UpdateCheckResult.UpToDate();
        }

        if (string.IsNullOrEmpty(release.DownloadUrl))
        {
            // 同一版本会同时发 net8/net10 两个包：只缺当前运行时那个时必须说清楚，绝不跨运行时安装。
            return UpdateCheckResult.Fail(
                BuildMissingRuntimeAssetMessage(release.TagName, CurrentRuntimeMajor, release.AssetNames));
        }

        return UpdateCheckResult.UpdateAvailable(release);
    }

    /// <summary>「该版本没有当前运行时的安装包」提示文案（纯函数，便于测试）。</summary>
    internal static string BuildMissingRuntimeAssetMessage(
        string tagName, int runtimeMajor, IReadOnlyList<string>? assetNames)
    {
        if (assetNames is { Count: > 0 })
        {
            return $"发现新版本 {tagName}，但没有为 .NET {runtimeMajor} 准备的「{ChannelLabel}」安装包" +
                   $"（该版本发布了: {string.Join("、", assetNames)}）。程序不会跨运行时安装，请等待对应版本发布。";
        }

        return $"发现新版本 {tagName}，但该版本没有发布「{ChannelLabel}」安装包。可手动访问 {ReleasesPageUrl}";
    }

    /// <summary>检查并按当前渠道下载。查到新版本会立刻推状态，再后台拉安装包。</summary>
    public async Task<UpdateCheckResult> CheckAndDownloadAsync(bool interactive)
    {
        if (!await _gate.WaitAsync(TimeSpan.Zero))
        {
            return new UpdateCheckResult
            {
                Status = Activity.Phase == UpdatePhase.Downloading
                    ? UpdateCheckStatus.UpdateAvailable
                    : UpdateCheckStatus.Failed,
                Message = string.IsNullOrEmpty(Activity.Message) ? "正在处理更新…" : Activity.Message
            };
        }

        try
        {
            // 内存里可能残留着旧版本进程下载的包：磁盘已经升级后，它不再是「新版本」。
            if (Pending is { } stale && !HasActionablePending)
            {
                DebugLog.Log($"丢弃已过期的更新包: {stale.TagName}（磁盘已是 v{InstalledVersion}）");
                TryDeleteFile(stale.LocalPath);
                SetPending(null);
            }

            // 磁盘上已有「比当前版本新」的安装包：仍然要联网确认一次。
            // 否则昨天下的旧包会把用户顶在旧版本上（例如远端已经发了更高版本，
            // 或旧包内容被替换），12 小时一次的自动检查也永远发现不了新版本。
            PendingUpdate? existing = HasActionablePending ? Pending : null;

            PublishActivity(new UpdateActivity
            {
                Phase = UpdatePhase.Checking,
                Message = "正在检查更新…"
            });

            var check = await CheckForUpdateAsync();

            // 检查失败（离线/接口不可用）时不推翻已经下载好的包，按就绪继续等用户安装。
            if (check.Status == UpdateCheckStatus.Failed && existing != null)
            {
                DebugLog.Log($"检查更新失败，沿用已下载的 {existing.TagName}: {check.Message}");
                SetDownloadFailed(null);
                PublishActivity(new UpdateActivity
                {
                    Phase = UpdatePhase.Ready,
                    Message = $"新版本 {existing.TagName} 已下载",
                    TagName = existing.TagName
                });
                return UpdateCheckResult.Ready(existing);
            }

            if (check.Status != UpdateCheckStatus.UpdateAvailable || check.Release == null)
            {
                // 远端没有更高的版本：本地残留包必须作废，不能一直停在「待安装」。
                if (existing != null)
                {
                    DebugLog.Log($"丢弃旧版本更新包 {existing.TagName}（远端结果: {check.Status}）");
                    TryDeleteFile(existing.LocalPath);
                    SetPending(null);
                }

                if (check.Status == UpdateCheckStatus.UpToDate)
                {
                    PublishActivity(new UpdateActivity
                    {
                        Phase = UpdatePhase.UpToDate,
                        Message = check.Message ?? $"当前已是最新版本 v{InstalledVersion}"
                    });
                    if (interactive)
                    {
                        UserNotify?.Invoke("QuickClip", check.Message ?? $"当前已是最新版本 v{InstalledVersion}");
                    }
                }
                else if (check.Status == UpdateCheckStatus.Failed)
                {
                    PublishActivity(new UpdateActivity
                    {
                        Phase = UpdatePhase.Failed,
                        Message = check.Message ?? "检查更新失败"
                    });
                    if (interactive)
                    {
                        UserNotify?.Invoke("QuickClip", check.Message ?? "检查更新失败");
                    }
                }

                return check;
            }

            if (!string.IsNullOrWhiteSpace(check.Message))
            {
                DebugLog.Log(check.Message);
            }

            // 附件没有 digest（Gitee 附件、GitHub 页面回退）时改读同一 Release 的 SHA256SUMS。
            var (resolvedRelease, checksumReject, checksumAbsent) = await ResolveReleaseChecksumAsync(check.Release);
            if (checksumReject != null)
            {
                if (existing != null)
                {
                    TryDeleteFile(existing.LocalPath);
                    SetPending(null);
                }

                var rejected = new DownloadFailedInfo
                {
                    Version = check.Release.Version,
                    TagName = check.Release.TagName,
                    DownloadUrl = check.Release.DownloadUrl ?? BuildDirectDownloadUrl(check.Release.TagName, CurrentRuntimeMajor),
                    ErrorMessage = $"发现新版本 {check.Release.TagName}，但{checksumReject}，已拒绝安装",
                    FailedTimeUtc = DateTime.UtcNow
                };
                SetDownloadFailed(rejected);
                PublishActivity(new UpdateActivity
                {
                    Phase = UpdatePhase.Failed,
                    Message = rejected.ErrorMessage,
                    TagName = check.Release.TagName
                });
                NotifyFailOnce(check.Release.TagName, rejected.ErrorMessage);
                return UpdateCheckResult.Fail(rejected.ErrorMessage);
            }

            check = new UpdateCheckResult
            {
                Status = check.Status,
                Release = resolvedRelease,
                Pending = check.Pending,
                Message = check.Message
            };
            _pendingChecksumAbsent = checksumAbsent;

            // 远端版本与已下载包一致：校验通过（含 SHA-256 与体积）才复用；远端更高：旧包作废，重新下载。
            if (existing != null)
            {
                if (CanReuseDownloadedPackage(existing.Version, check.Release.Version))
                {
                    bool sameVersion = string.Equals(
                        NormalizeVersion(existing.Version),
                        NormalizeVersion(check.Release.Version),
                        StringComparison.OrdinalIgnoreCase);
                    bool canReuse = sameVersion
                        ? IsReusablePackage(
                            existing.LocalPath,
                            check.Release.Version,
                            check.Release.AssetSize,
                            CurrentRuntimeMajor,
                            check.Release.Sha256)
                        : PackageVersionAccepts(existing.LocalPath, existing.Version);
                    if (canReuse)
                    {
                        if (sameVersion)
                        {
                            WriteChecksumSidecar(existing.LocalPath, check.Release.Sha256, checksumAbsent);
                        }

                        DebugLog.Log($"复用已下载更新: {existing.TagName}");
                        SetDownloadFailed(null);
                        PublishActivity(new UpdateActivity
                        {
                            Phase = UpdatePhase.Ready,
                            Message = $"新版本 {existing.TagName} 已下载",
                            TagName = existing.TagName
                        });
                        return UpdateCheckResult.Ready(existing);
                    }

                    DebugLog.Log($"已下载包校验未通过（摘要/体积/版本不符），重新下载: {existing.LocalPath}");
                }
                else
                {
                    DebugLog.Log($"远端已是 {check.Release.TagName}，丢弃旧包 {existing.TagName} 后重新下载");
                }

                TryDeleteFile(existing.LocalPath);
                SetPending(null);
            }

            if (_paths == null)
            {
                return UpdateCheckResult.Fail("内部错误：更新目录未初始化");
            }

            SetDownloadFailed(null);
            string downloadingMsg = !string.IsNullOrWhiteSpace(check.Message)
                && check.Message.Contains("仅确认到 Gitee", StringComparison.Ordinal)
                ? $"{check.Message}，正在下载…"
                : FoundNotifyText(check.Release.TagName);
            PublishActivity(new UpdateActivity
            {
                Phase = UpdatePhase.Downloading,
                Message = downloadingMsg,
                TagName = check.Release.TagName
            });
            DebugLog.Log($"发现新版本 {check.Release.TagName}，开始下载 {check.Release.DownloadUrl}");
            NotifyFoundOnce(check.Release.TagName);

            _lastDownloadFailureReason = null;
            var (local, downloaded) = await DownloadWithFallbackAsync(check.Release, _paths);
            if (string.IsNullOrEmpty(local))
            {
                string reason = string.IsNullOrWhiteSpace(_lastDownloadFailureReason)
                    ? "网络异常或超时"
                    : _lastDownloadFailureReason;
                var failedInfo = new DownloadFailedInfo
                {
                    Version = downloaded.Version,
                    TagName = downloaded.TagName,
                    DownloadUrl = downloaded.DownloadUrl ?? BuildDirectDownloadUrl(downloaded.TagName, CurrentRuntimeMajor),
                    ErrorMessage = $"发现新版本 {downloaded.TagName}，但自动下载失败（{reason}）",
                    FailedTimeUtc = DateTime.UtcNow
                };
                SetDownloadFailed(failedInfo);
                PublishActivity(new UpdateActivity
                {
                    Phase = UpdatePhase.Failed,
                    Message = failedInfo.ErrorMessage,
                    TagName = downloaded.TagName
                });

                var fail = UpdateCheckResult.Fail(failedInfo.ErrorMessage);
                NotifyFailOnce(downloaded.TagName, fail.Message ?? "下载失败");
                return fail;
            }

            SetDownloadFailed(null);
            SetPending(new PendingUpdate
            {
                Version = downloaded.Version,
                TagName = downloaded.TagName,
                LocalPath = local,
                Channel = CurrentChannel,
                RuntimeMajor = CurrentRuntimeMajor
            });
            PublishActivity(new UpdateActivity
            {
                Phase = UpdatePhase.Ready,
                Message = $"新版本 {downloaded.TagName} 已下载",
                TagName = downloaded.TagName
            });

            return UpdateCheckResult.Ready(Pending!);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void NotifyFoundOnce(string tagName)
    {
        if (string.Equals(_notifiedFoundTag, tagName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _notifiedFoundTag = tagName;
        UserNotify?.Invoke("QuickClip", FoundNotifyText(tagName));
    }

    private void NotifyFailOnce(string tagName, string message)
    {
        if (string.Equals(_notifiedFailTag, tagName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _notifiedFailTag = tagName;
        UserNotify?.Invoke("QuickClip", message);
    }

    /// <summary>
    /// 「新版本已下载」提示每个进程只弹一次：待安装包会一直留在磁盘上，
    /// 每 12 小时重复弹一次会让用户以为又下载了新版本。
    /// </summary>
    private void NotifyReadyOnce(PendingUpdate pending)
    {
        if (!IsNewer(pending.Version, InstalledVersion))
        {
            return;
        }

        if (string.Equals(_notifiedReadyTag, pending.Version, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _notifiedReadyTag = pending.Version;
        InstallReady?.Invoke(pending);
    }

    private void PublishActivity(UpdateActivity activity)
    {
        Activity = activity;
        ActivityChanged?.Invoke(activity);
    }

    private void PublishDownloadProgress(string tagName, long received, long total)
    {
        var now = DateTime.UtcNow;
        if (now - _lastProgressUiUtc < ProgressUiInterval && received != total)
        {
            return;
        }

        _lastProgressUiUtc = now;
        PublishActivity(new UpdateActivity
        {
            Phase = UpdatePhase.Downloading,
            Message = FormatDownloadMessage(tagName, received, total),
            TagName = tagName,
            BytesReceived = received,
            BytesTotal = total
        });
    }

    internal static string FormatDownloadMessage(string tagName, long received, long total)
    {
        if (total > 0)
        {
            int pct = (int)Math.Clamp(received * 100 / total, 0, 100);
            return $"发现新版本 {tagName}，正在下载 {pct}%（{FormatBytes(received)}/{FormatBytes(total)}）";
        }

        return $"发现新版本 {tagName}，正在下载 {FormatBytes(received)}";
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0.#} KB";
        }

        return $"{bytes / (1024.0 * 1024):0.0} MB";
    }

    internal const string SilentSetupArgs =
        "/SILENT /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /SUPPRESSMSGBOXES";

    /// <summary>启动已下载的 Setup 静默安装。成功时 shouldExit 为 true，调用方必须退出。</summary>
    public bool TryApplyPending(out string message, out bool shouldExit)
    {
        shouldExit = false;
        var pending = Pending;
        if (pending == null || !IsUsablePackageFile(pending.LocalPath))
        {
            message = "还没有已下载的更新";
            return false;
        }

        // 拒绝安装不高于磁盘版本的包：避免旧进程把已升级的安装回退成旧版本。
        if (!IsNewer(pending.Version, InstalledVersion))
        {
            DebugLog.Log(
                $"忽略已过期的更新包: {pending.TagName}（磁盘已是 v{InstalledVersion}）");
            TryDeleteFile(pending.LocalPath);
            SetPending(null);
            message = $"当前已是 v{InstalledVersion}，无需安装 {pending.TagName}";
            return false;
        }

        // 跨运行时安装会直接装不上（安装器会检测对应主版本的桌面运行时）：
        // 在拉起安装器之前就挡下，并删掉不属于当前运行时的包。
        if (pending.RuntimeMajor != CurrentRuntimeMajor ||
            !PackageMatchesRuntime(pending.LocalPath, CurrentRuntimeMajor))
        {
            DebugLog.Log(
                $"忽略其它运行时的安装包: {pending.LocalPath}（包 .NET {pending.RuntimeMajor}，当前 .NET {CurrentRuntimeMajor}）");
            TryDeleteFile(pending.LocalPath);
            SetPending(null);
            message = $"该安装包是给 .NET {pending.RuntimeMajor} 准备的，当前运行的是 .NET {CurrentRuntimeMajor}，已丢弃";
            return false;
        }

        // 文件名可以残留、也可以被重命名：安装前确认包内版本；读不到版本信息（老包）时不阻断。
        if (!PackageVersionAccepts(pending.LocalPath, pending.Version))
        {
            DebugLog.Log(
                $"安装包版本与待安装版本不符，已丢弃: {pending.LocalPath}（期望 {pending.Version}）");
            TryDeleteFile(pending.LocalPath);
            SetPending(null);
            message = $"下载的安装包版本不符（期望 {pending.TagName}），已丢弃，请重新检查更新";
            return false;
        }

        string? checksumProblem = VerifyPendingBeforeInstall(pending);
        if (checksumProblem != null)
        {
            TryDeleteFile(pending.LocalPath);
            SetPending(null);
            message = checksumProblem;
            return false;
        }

        try
        {
            var started = Process.Start(new ProcessStartInfo
            {
                FileName = pending.LocalPath,
                Arguments = SilentSetupArgs,
                UseShellExecute = true
            });
            if (started == null)
            {
                message = "无法启动安装程序";
                return false;
            }

            RememberAutoApplyAttempt(pending.Version);
            shouldExit = true;
            message = "正在安装更新，程序将退出";
            DebugLog.Log($"已启动静默安装: {pending.LocalPath} ({pending.TagName})");
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.LogException("应用更新失败", ex);
            RememberAutoApplyAttempt(pending.Version);
            message = ex is System.ComponentModel.Win32Exception
                ? "无法启动安装程序（可能已取消 UAC）"
                : "无法启动安装程序";
            return false;
        }
    }

    private bool IsAutoApplyDeferred(string version)
    {
        if (_paths == null)
        {
            return false;
        }

        string stamp = Path.Combine(_paths.UpdatesDir, AutoApplyStampFileName);
        if (!File.Exists(stamp))
        {
            return false;
        }

        try
        {
            string text = File.ReadAllText(stamp).Trim();
            string[] parts = text.Split('|');
            if (parts.Length < 2
                || !string.Equals(parts[0].Trim(), version, StringComparison.OrdinalIgnoreCase)
                || !long.TryParse(parts[1].Trim(), out long ticks))
            {
                return false;
            }

            var when = new DateTime(ticks, DateTimeKind.Utc);
            return DateTime.UtcNow - when < AutoApplyDeferral;
        }
        catch
        {
            return false;
        }
    }

    private void RememberAutoApplyAttempt(string version)
    {
        if (_paths == null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_paths.UpdatesDir);
            File.WriteAllText(
                Path.Combine(_paths.UpdatesDir, AutoApplyStampFileName),
                version + "|" + DateTime.UtcNow.Ticks);
        }
        catch (Exception ex)
        {
            DebugLog.LogException("写入自动安装标记失败", ex);
        }
    }

    private void SetDownloadFailed(DownloadFailedInfo? failed)
    {
        DownloadFailed = failed;
        DownloadFailedChanged?.Invoke(failed);
    }

    /// <summary>在系统默认浏览器中打开指定下载链接或 Releases 页面。</summary>
    public static void OpenUrlInBrowser(string? url)
    {
        string target = string.IsNullOrWhiteSpace(url) ? ReleasesPageUrl : url;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            });
            DebugLog.Log($"已在浏览器中打开链接: {target}");
        }
        catch (Exception ex)
        {
            DebugLog.LogException($"打开浏览器链接失败: {target}", ex);
        }
    }

    /// <summary>
    /// 「在浏览器中下载」入口：缓存里的直链可能已经随旧 Release 附件被清理而失效，
    /// 所以先用 HEAD 确认；失效就重新查一次 latest，最差退回 Releases 页面。
    /// </summary>
    public async Task OpenDownloadFallbackInBrowserAsync()
    {
        string? cached = DownloadFailed?.DownloadUrl;
        if (!string.IsNullOrEmpty(cached) &&
            await ProbeDownloadUrlAsync(cached) == DownloadUrlState.Available)
        {
            OpenUrlInBrowser(cached);
            return;
        }

        var check = await CheckForUpdateAsync();
        if (check.Status == UpdateCheckStatus.UpdateAvailable
            && check.Release?.DownloadUrl != null)
        {
            OpenUrlInBrowser(check.Release.DownloadUrl);
            return;
        }

        OpenUrlInBrowser(null);
    }

    private void TryRestorePending()
    {
        if (_paths == null || !Directory.Exists(_paths.UpdatesDir))
        {
            return;
        }

        try
        {
            string installed = InstalledVersion;
            // updates 目录是 net8/net10 共用的：这里把两种运行时的包都列出来，
            // 只挑属于当前运行时的那个，其余的（包括过期/损坏/另一个运行时的）一律清掉。
            string[] packages = Directory.GetFiles(_paths.UpdatesDir, "QuickClip-*.exe");
            PendingUpdate? best = FindRestorableUpdate(packages, installed, CurrentRuntimeMajor);

            // 旧版本/损坏的安装包只占空间，还可能被误当成「已下载的新版本」，启动时一并清掉。
            foreach (string file in packages)
            {
                if (best != null &&
                    string.Equals(file, best.LocalPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(file) && TryDeleteFile(file))
                {
                    DebugLog.Log($"已清理过期更新包: {Path.GetFileName(file)}（磁盘版本 v{installed}）");
                }
            }

            CleanupPartialDownloads(_paths.UpdatesDir);

            if (best != null)
            {
                SetPending(best);
                DebugLog.Log($"恢复已下载更新: {best.LocalPath}");
            }
        }
        catch (Exception ex)
        {
            DebugLog.LogException("扫描已下载更新失败", ex);
        }
    }

    /// <summary>
    /// 从更新目录里挑出版本高于 <paramref name="installedVersion"/>、且属于 <paramref name="runtimeMajor"/>
    /// 的最佳安装包。两个运行时共用 updates 目录，跨运行时复用会把包装到缺运行时的机器上。
    /// </summary>
    internal static PendingUpdate? FindRestorableUpdate(
        IEnumerable<string> files, string installedVersion, int runtimeMajor)
    {
        PendingUpdate? best = null;
        foreach (string file in files)
        {
            if (!TryParseLocalPackage(file, runtimeMajor, out string versionPart))
            {
                continue;
            }

            if (!IsNewer(versionPart, installedVersion) || !IsUsablePackageFile(file))
            {
                continue;
            }

            // 文件名与包内嵌标记都必须指向同一个运行时（把 net10 包改名成 net8 名字也会被这里挡下）。
            if (!PackageMatchesRuntime(file, runtimeMajor))
            {
                DebugLog.Log($"跳过其它运行时的安装包: {Path.GetFileName(file)}（当前 .NET {runtimeMajor}）");
                continue;
            }

            // 文件名里的版本号可以残留、可以伪造：必须和安装包内部记录的版本一致，
            // 否则旧包会被当成新版本一直顶在「待安装」上（v0.1.25 式劫持）。
            if (!MatchesFileVersion(file, versionPart))
            {
                DebugLog.Log($"跳过版本不符的残留安装包: {Path.GetFileName(file)}（期望 {versionPart}）");
                continue;
            }

            if (best == null || IsNewer(versionPart, best.Version))
            {
                best = new PendingUpdate
                {
                    Version = versionPart,
                    TagName = "v" + versionPart,
                    LocalPath = file,
                    Channel = ReleaseChannel.Setup,
                    RuntimeMajor = runtimeMajor
                };
            }
        }

        return best;
    }

    /// <summary>删除一小时前的下载残留（保留别的实例可能正在写的 .part）。</summary>
    private static void CleanupPartialDownloads(string dir)
    {
        try
        {
            foreach (string file in Directory.GetFiles(dir, "QuickClip-*.part"))
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromHours(1))
                {
                    continue;
                }

                if (TryDeleteFile(file))
                {
                    DebugLog.Log($"已清理未完成的下载: {Path.GetFileName(file)}");
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.LogException("清理未完成下载失败", ex);
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (File.Exists(SidecarPath(path)))
                    {
                        File.Delete(SidecarPath(path));
                    }
                }
                catch
                {
                    // 摘要记录删不掉不影响安装包清理
                }
            }

            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch
        {
            // 文件被占用时下次启动再清
        }

        return false;
    }

    private void SetPending(PendingUpdate? pending)
    {
        Pending = pending;
        if (pending == null)
        {
            _notifiedReadyTag = null;
        }

        PendingChanged?.Invoke(pending);
    }

    /// <summary>
    /// 下载安装包，地址或版本失效时按顺序兜底：
    /// 1) 同一 tag 改用 GitHub 直链（Gitee 旧附件被清理、附件签名过期）；
    /// 2) 重新查询 latest（不复用任何缓存），新版本出现就改下新版本。
    /// 返回实际下载成功的发布信息，调用方按它记录待安装版本，避免把旧版本号写进 Pending。
    /// </summary>
    private async Task<(string? LocalPath, ReleaseInfo Release)> DownloadWithFallbackAsync(
        ReleaseInfo release, AppPaths paths)
    {
        // 下载前先确认链接还有效：Gitee 会清理旧 Release 的附件，
        // 拿着 404 的旧地址死磕只会让「正在下载」一直失败。
        DownloadUrlState state = await ProbeDownloadUrlAsync(release.DownloadUrl);
        if (state != DownloadUrlState.Missing)
        {
            _lastDownloadFailureReason = null;
            string? local = await DownloadReleaseAsync(release, paths);
            if (local != null)
            {
                return (local, release);
            }
        }
        else
        {
            DebugLog.Log($"下载地址已失效（404/410），跳过旧链接: {release.DownloadUrl}");
        }

        string? fallbackUrl = ResolveFallbackDownloadUrl(release, CurrentRuntimeMajor);
        if (!string.IsNullOrEmpty(fallbackUrl))
        {
            DebugLog.Log($"改用 GitHub 直链重试 {release.TagName}: {fallbackUrl}");
            var fallback = new ReleaseInfo
            {
                Version = release.Version,
                TagName = release.TagName,
                DownloadUrl = fallbackUrl,
                AssetSize = release.AssetSize,
                Notes = release.Notes,
                AssetNames = release.AssetNames,
                Sha256 = release.Sha256,
                AssetName = release.AssetName
            };
            _lastDownloadFailureReason = null;
            string? local = await DownloadReleaseAsync(fallback, paths);
            if (local != null)
            {
                return (local, fallback);
            }
        }

        // 旧版本的地址真的没了：重新查询 latest，避免把用户一直按在过期版本上。
        DebugLog.Log("下载失败，重新查询最新版本后重试");
        var fresh = await CheckForUpdateAsync();
        if (fresh.Status == UpdateCheckStatus.UpdateAvailable
            && fresh.Release != null
            && IsNewer(fresh.Release.Version, release.Version))
        {
            DebugLog.Log($"最新版本已是 {fresh.Release.TagName}，改为下载该版本");
            _lastDownloadFailureReason = null;
            string? local = await DownloadReleaseAsync(fresh.Release, paths);
            if (local != null)
            {
                return (local, fresh.Release);
            }
        }

        return (null, release);
    }

    /// <summary>HEAD 预检下载地址：只把 404/410 当成「附件已删」，其他异常照旧尝试下载。</summary>
    private async Task<DownloadUrlState> ProbeDownloadUrlAsync(string? url)
    {
        if (string.IsNullOrEmpty(url) || !IsTrustedDownloadUrl(url))
        {
            return DownloadUrlState.Missing;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            ApplyGitHubHeaders(request, api: false);
            using var cts = new CancellationTokenSource(DownloadProbeTimeout);
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            int code = (int)response.StatusCode;
            if (code is 404 or 410)
            {
                DebugLog.Log($"下载地址预检: HTTP {code} {url}");
                return DownloadUrlState.Missing;
            }

            if (response.IsSuccessStatusCode)
            {
                return DownloadUrlState.Available;
            }

            DebugLog.Log($"下载地址预检未通过（继续尝试下载）: HTTP {code} {url}");
            return DownloadUrlState.Unknown;
        }
        catch (Exception ex)
        {
            DebugLog.LogException("下载地址预检异常（继续尝试下载）", ex);
            return DownloadUrlState.Unknown;
        }
    }

    /// <summary>是否为 GitHub 域名的下载地址（GitHub 就是最后一路，没有可换的镜像）。</summary>
    private static bool IsGitHubDownloadUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
         || uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
         || uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
         || uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
         || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 下载地址失效时的兜底地址：Gitee 附件被清理/签名过期后，改走 GitHub 同一 tag、同一运行时的直链。
    /// 本身就是 GitHub 地址时返回 null（没有第二个来源）。
    /// </summary>
    internal static string? ResolveFallbackDownloadUrl(ReleaseInfo release, int runtimeMajor)
    {
        if (string.IsNullOrEmpty(release.TagName) || IsGitHubDownloadUrl(release.DownloadUrl))
        {
            return null;
        }

        string direct = BuildDirectDownloadUrl(release.TagName, runtimeMajor);
        return IsTrustedDownloadUrl(direct) ? direct : null;
    }

    private async Task<string?> DownloadReleaseAsync(ReleaseInfo release, AppPaths paths)
    {
        if (string.IsNullOrEmpty(release.DownloadUrl) || !IsTrustedDownloadUrl(release.DownloadUrl))
        {
            DebugLog.Log("拒绝下载：地址不受信任");
            return null;
        }

        bool checksumAbsent = _pendingChecksumAbsent;
        if (string.IsNullOrWhiteSpace(release.Sha256))
        {
            var (resolved, reject, absent) = await ResolveReleaseChecksumAsync(release);
            if (reject != null)
            {
                _lastDownloadFailureReason = reject;
                DebugLog.Log($"拒绝下载 {release.TagName}：{reject}");
                return null;
            }

            release = resolved;
            checksumAbsent = absent;
        }

        Directory.CreateDirectory(paths.UpdatesDir);
        // 落盘名带运行时：updates 目录由 net8/net10 共用，同名会互相覆盖、互相复用。
        string destName = LocalPackageFileName(CurrentRuntimeMajor, release.Version);
        string dest = Path.Combine(paths.UpdatesDir, destName);
        if (File.Exists(dest))
        {
            long existing = new FileInfo(dest).Length;
            // 运行时标记、体积和包内版本都要对得上才算命中，避免把同名旧包/半截包当成新版本复用。
            if (IsReusablePackage(dest, release.Version, release.AssetSize, CurrentRuntimeMajor, release.Sha256))
            {
                WriteChecksumSidecar(dest, release.Sha256, checksumAbsent);
                DebugLog.Log($"复用已下载更新: {destName} ({existing} 字节)");
                return dest;
            }

            DebugLog.Log($"已下载文件与 {release.TagName} 不匹配，重新下载: {destName}");
            TryDeleteFile(dest);
        }

        // 每个进程用自己的临时文件：多会话同时检查更新时不能互相覆盖同一个 .part。
        string part = $"{dest}.{Environment.ProcessId}.part";
        try
        {
            if (File.Exists(part))
            {
                File.Delete(part);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, release.DownloadUrl);
            ApplyGitHubHeaders(request, api: false);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
            {
                DebugLog.Log($"下载更新失败: HTTP {(int)response.StatusCode}");
                return null;
            }

            long? length = response.Content.Headers.ContentLength;
            if (length is > MaxDownloadBytes || release.AssetSize > MaxDownloadBytes)
            {
                DebugLog.Log($"拒绝下载：体积过大 length={length} asset={release.AssetSize}");
                return null;
            }

            long expected = length ?? (release.AssetSize > 0 ? release.AssetSize : 0);
            DebugLog.Log($"下载响应已到达: HTTP {(int)response.StatusCode} ContentLength={length} asset={release.AssetSize}");
            PublishDownloadProgress(release.TagName, 0, expected);

            long total = 0;
            await using (var input = await response.Content.ReadAsStreamAsync())
            await using (var output = File.Create(part))
            {
                var buffer = new byte[81920];
                int lastLoggedPct = -1;
                var lastLogUtc = DateTime.UtcNow;
                while (true)
                {
                    int read;
                    using (var stallCts = new CancellationTokenSource(DownloadStallTimeout))
                    {
                        try
                        {
                            read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), stallCts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            DebugLog.Log($"下载停滞：{DownloadStallTimeout.TotalSeconds:0} 秒未收到数据（已收 {FormatBytes(total)}）");
                            return null;
                        }
                    }

                    if (read <= 0)
                    {
                        break;
                    }

                    total += read;
                    if (total > MaxDownloadBytes)
                    {
                        DebugLog.Log("拒绝下载：超过体积上限");
                        return null;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read));
                    PublishDownloadProgress(release.TagName, total, expected);

                    int pct = expected > 0 ? (int)(total * 100 / expected) : -1;
                    var now = DateTime.UtcNow;
                    if ((pct >= 0 && pct / 10 > lastLoggedPct / 10) || now - lastLogUtc >= TimeSpan.FromSeconds(5))
                    {
                        lastLoggedPct = pct;
                        lastLogUtc = now;
                        DebugLog.Log(pct >= 0
                            ? $"下载进度 {pct}%（{FormatBytes(total)}/{FormatBytes(expected)}）"
                            : $"下载进度 {FormatBytes(total)}");
                    }
                }
            }

            // 传输被中断时可能读不到预期的总字节数：半截安装包不能落盘成「已下载」。
            if (expected > 0 && total != expected)
            {
                DebugLog.Log(
                    $"下载不完整：期望 {FormatBytes(expected)}，实际 {FormatBytes(total)}，已丢弃");
                TryDeleteFile(part);
                return null;
            }

            // 先对 .part 完成全部完整性校验再原子改名为正式 .exe，避免杀软锁文件残留未校验坏包。
            if (!MatchesSha256(part, release.Sha256, out string? actualSha))
            {
                DebugLog.Log(
                    $"下载后 SHA-256 校验失败，已丢弃：expected={release.Sha256} actual={actualSha ?? "读取失败"}");
                _lastDownloadFailureReason = "安装包校验失败";
                TryDeleteFile(part);
                return null;
            }

            if (!PackageVersionAccepts(part, release.Version))
            {
                DebugLog.Log($"下载后版本号校验失败（期望 {release.Version}），已丢弃");
                _lastDownloadFailureReason = "安装包版本校验失败";
                TryDeleteFile(part);
                return null;
            }

            File.Move(part, dest, overwrite: true);
            WriteChecksumSidecar(dest, release.Sha256, checksumAbsent);

            CleanupOldUpdates(paths.UpdatesDir, dest);
            DebugLog.Log($"更新已下载: {destName}");
            return dest;
        }
        catch (Exception ex)
        {
            DebugLog.LogException("下载更新失败", ex);
            try
            {
                if (File.Exists(part))
                {
                    File.Delete(part);
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }
    }

    private static void CleanupOldUpdates(string dir, string keep)
    {
        try
        {
            foreach (string file in Directory.GetFiles(dir, "QuickClip*.exe"))
            {
                if (!file.Equals(keep, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                    TryDeleteFile(SidecarPath(file));
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.LogException("清理旧更新包失败", ex);
        }
    }

    private static ReleaseInfo BuildReleaseInfo(GitHubReleaseDto dto)
    {
        string tag = dto.TagName!.Trim();
        string version = tag.TrimStart('v');
        var asset = PickAsset(dto.Assets, CurrentRuntimeMajor);
        return new ReleaseInfo
        {
            Version = version,
            TagName = tag,
            DownloadUrl = asset?.BrowserDownloadUrl,
            AssetSize = asset?.Size ?? 0,
            Notes = dto.Body,
            AssetNames = dto.Assets?
                .Where(a => !string.IsNullOrEmpty(a.Name))
                .Select(a => a.Name!)
                .ToArray() ?? Array.Empty<string>(),
            Sha256 = ParseAssetSha256(asset?.Digest),
            AssetName = asset?.Name
        };
    }

    /// <summary>
    /// 运行时安装包名：QuickClip-net{8|10}-win-x64.exe。
    /// 刻意不带 Setup 字样——≤1.4.13 的旧客户端按「第一个名字含 Setup 的 exe」选包，
    /// 而 GitHub/Gitee 返回的 assets 顺序不可依赖（GitHub 按名字排序），
    /// 只有让别名独占 Setup 这个词，旧客户端才不会误选到另一个运行时的包。
    /// </summary>
    internal static string SetupAssetName(int runtimeMajor) =>
        $"QuickClip-net{runtimeMajor}-win-x64.exe";

    /// <summary>
    /// ≤1.4.13 的老客户端只认这个名字（模糊匹配「第一个含 Setup 的 exe」+ 页面兜底硬编码），
    /// 过渡期每个 Release 额外放一份与 net8 安装包字节完全相同的副本。
    /// </summary>
    internal const string LegacyNet8AssetName = "QuickClip-Setup-win-x64.exe";

    /// <summary>
    /// 按「当前进程运行的 .NET 主版本」精确挑包：运行时 8 只认 QuickClip-net8-win-x64.exe，
    /// 运行时 10 只认 QuickClip-net10-win-x64.exe，绝不拿另一个运行时的包顶替。
    /// net8 在缺少自己那份时允许回退 legacy alias（它与 net8 包字节相同），net10 没有回退。
    /// </summary>
    internal static GitHubAssetDto? PickAsset(List<GitHubAssetDto>? assets, int runtimeMajor)
    {
        if (assets == null || assets.Count == 0)
        {
            return null;
        }

        GitHubAssetDto? FindExact(string name) =>
            assets.FirstOrDefault(a =>
                a.Name != null && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

        GitHubAssetDto? exact = FindExact(SetupAssetName(runtimeMajor));
        if (exact != null || runtimeMajor != 8)
        {
            return exact;
        }

        return FindExact(LegacyNet8AssetName);
    }

    internal static bool IsTrustedDownloadUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        string host = uri.Host;
        return host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("gitee.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".gitee.com", StringComparison.OrdinalIgnoreCase);
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            UseProxy = true,
            Proxy = HttpClient.DefaultProxy,
            DefaultProxyCredentials = CredentialCache.DefaultCredentials,
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
    }

    private static void ApplyGitHubHeaders(HttpRequestMessage request, bool api)
    {
        request.Headers.TryAddWithoutValidation(
            "User-Agent",
            $"QuickClip/{CurrentVersion} (+https://github.com/{RepoOwner}/{RepoName})");
        if (api)
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            return;
        }

        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
    }

    internal static string BuildDirectDownloadUrl(string tag, int runtimeMajor) =>
        $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{tag}/{SetupAssetName(runtimeMajor)}";

    private static bool TryParseTagFromLatestUrl(string? pathOrUrl, out string tag, out string version)
    {
        tag = string.Empty;
        version = string.Empty;
        if (string.IsNullOrEmpty(pathOrUrl))
        {
            return false;
        }

        const string marker = "/releases/tag/";
        int i = pathOrUrl.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0)
        {
            return false;
        }

        tag = pathOrUrl[(i + marker.Length)..].Trim().Trim('/');
        int q = tag.IndexOfAny(['?', '#']);
        if (q >= 0)
        {
            tag = tag[..q];
        }

        if (string.IsNullOrEmpty(tag))
        {
            return false;
        }

        version = tag.TrimStart('v');
        return true;
    }

    private static async Task<string> ReadBodySnippetAsync(HttpResponseMessage response)
    {
        try
        {
            string text = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string one = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return one.Length <= 160 ? one : one[..160] + "…";
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 已下载的包能否直接复用：只有远端版本不高于它时才行。
    /// 远端已经更高（昨天 v001、今天 v004）时必须丢弃旧包，否则用户会被按在旧版本上。
    /// </summary>
    internal static bool CanReuseDownloadedPackage(string pendingVersion, string remoteVersion) =>
        !IsNewer(remoteVersion, pendingVersion);

    internal static string? ParseAssetSha256(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
        {
            return null;
        }

        string value = digest.Trim();
        const string prefix = "sha256:";
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[prefix.Length..].Trim();
        }

        if (value.Length != 64)
        {
            return null;
        }

        foreach (char c in value)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return null;
            }
        }

        return value.ToLowerInvariant();
    }


    internal const string ChecksumsAssetName = "SHA256SUMS";
    private const string ChecksumSidecarSuffix = ".sha256";
    private const string ChecksumAbsentMarker = "absent";
    private static readonly TimeSpan ChecksumFetchTimeout = TimeSpan.FromSeconds(8);
    private const int MaxChecksumsBytes = 64 * 1024;

    private enum RemoteTextState
    {
        Present,
        Missing,
        Unavailable
    }

    /// <summary>Release 附件列表里是否声明了 SHA256SUMS。</summary>
    internal static bool ReleaseDeclaresChecksums(IReadOnlyList<string>? assetNames) =>
        assetNames != null && assetNames.Any(n =>
            string.Equals(n?.Trim(), ChecksumsAssetName, StringComparison.OrdinalIgnoreCase));

    /// <summary>从 SHA256SUMS 文本中取指定附件名的 SHA-256；找不到或格式不对返回 null。</summary>
    internal static string? ParseSha256Sums(string? text, string? assetName)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(assetName))
        {
            return null;
        }

        string want = assetName.Trim();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim().Trim('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            int split = line.IndexOfAny(new[] { ' ', '\t' });
            if (split <= 0)
            {
                continue;
            }

            string hash = line[..split];
            string name = line[split..].Trim();
            // sha256sum 二进制模式写作「hash *文件名」
            if (name.StartsWith('*'))
            {
                name = name[1..].Trim();
            }

            int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
            if (slash >= 0)
            {
                name = name[(slash + 1)..];
            }

            if (!string.Equals(name, want, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return ParseAssetSha256(hash);
        }

        return null;
    }

    /// <summary>
    /// 按所选附件名取摘要。net8 的兼容别名与 net8 安装包字节完全相同，
    /// 所选名字缺失时允许用另一个名字的摘要。
    /// </summary>
    internal static string? LookupPublishedSha256(string? text, string? assetName, int runtimeMajor)
    {
        string? direct = ParseSha256Sums(text, assetName);
        if (direct != null || runtimeMajor != 8 || string.IsNullOrWhiteSpace(assetName))
        {
            return direct;
        }

        if (string.Equals(assetName, LegacyNet8AssetName, StringComparison.OrdinalIgnoreCase))
        {
            return ParseSha256Sums(text, SetupAssetName(8));
        }

        if (string.Equals(assetName, SetupAssetName(8), StringComparison.OrdinalIgnoreCase))
        {
            return ParseSha256Sums(text, LegacyNet8AssetName);
        }

        return null;
    }

    /// <summary>同一 Release 目录下的 SHA256SUMS 地址（与安装包同一下载主机）。</summary>
    internal static string? BuildChecksumsUrl(string? downloadUrl)
    {
        if (string.IsNullOrEmpty(downloadUrl) ||
            !Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? uri) ||
            !IsTrustedDownloadUrl(downloadUrl))
        {
            return null;
        }

        string path = uri.AbsolutePath;
        int slash = path.LastIndexOf('/');
        if (slash < 0)
        {
            return null;
        }

        var builder = new UriBuilder(uri)
        {
            Path = path[..(slash + 1)] + ChecksumsAssetName,
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri.AbsoluteUri;
    }

    private static string GitHubChecksumsUrl(string tag) =>
        $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{Uri.EscapeDataString(tag)}/{ChecksumsAssetName}";

    private static string GiteeChecksumsUrl(string tag) =>
        $"https://gitee.com/{GiteeOwner}/{GiteeRepo}/releases/download/{Uri.EscapeDataString(tag)}/{ChecksumsAssetName}";

    private static string? AssetNameFromUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        string name = Path.GetFileName(uri.AbsolutePath);
        return string.IsNullOrEmpty(name) ? null : Uri.UnescapeDataString(name);
    }

    private static ReleaseInfo WithSha256(ReleaseInfo release, string sha) => new()
    {
        Version = release.Version,
        TagName = release.TagName,
        DownloadUrl = release.DownloadUrl,
        AssetSize = release.AssetSize,
        Notes = release.Notes,
        AssetNames = release.AssetNames,
        Sha256 = sha,
        AssetName = release.AssetName
    };

    private static (RemoteTextState State, string? Text) ClassifyChecksumsResponse(int code, string? text)
    {
        if (code is 404 or 410)
        {
            return (RemoteTextState.Missing, null);
        }

        if (code is < 200 or >= 300 || text == null)
        {
            return (RemoteTextState.Unavailable, null);
        }

        // 被重定向到登录页/错误页时不是摘要文件：当作这次取不到，而不是「没有摘要」。
        if (text.Length > MaxChecksumsBytes || text.Contains("<html", StringComparison.OrdinalIgnoreCase))
        {
            return (RemoteTextState.Unavailable, null);
        }

        return (RemoteTextState.Present, text);
    }

    private async Task<(RemoteTextState State, string? Text)> FetchChecksumsAsync(string url)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyGitHubHeaders(request, api: false);
            using var cts = new CancellationTokenSource(ChecksumFetchTimeout);
            using var response = await _http.SendAsync(request, cts.Token);
            string? text = response.IsSuccessStatusCode
                ? await response.Content.ReadAsStringAsync(cts.Token)
                : null;
            var result = ClassifyChecksumsResponse((int)response.StatusCode, text);
            DebugLog.Log($"读取 {url}: HTTP {(int)response.StatusCode} → {result.State}");
            return result;
        }
        catch (Exception ex)
        {
            DebugLog.LogException($"读取 SHA256SUMS 失败: {url}", ex);
            return (RemoteTextState.Unavailable, null);
        }
    }

    private (RemoteTextState State, string? Text) FetchChecksumsSync(string url)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyGitHubHeaders(request, api: false);
            using var cts = new CancellationTokenSource(ChecksumFetchTimeout);
            using var response = _http.Send(request, cts.Token);
            string? text = response.IsSuccessStatusCode
                ? response.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult()
                : null;
            return ClassifyChecksumsResponse((int)response.StatusCode, text);
        }
        catch (Exception ex)
        {
            DebugLog.LogException($"读取 SHA256SUMS 失败: {url}", ex);
            return (RemoteTextState.Unavailable, null);
        }
    }

    private static List<string> ChecksumsCandidates(string? downloadUrl, string tag)
    {
        var urls = new List<string>();
        void Add(string? u)
        {
            if (!string.IsNullOrEmpty(u) && IsTrustedDownloadUrl(u) &&
                !urls.Contains(u, StringComparer.OrdinalIgnoreCase))
            {
                urls.Add(u);
            }
        }

        Add(BuildChecksumsUrl(downloadUrl));
        if (!string.IsNullOrWhiteSpace(tag))
        {
            // 镜像漏同步摘要文件时，再到另一侧取同一 tag 的 SHA256SUMS。
            Add(GiteeChecksumsUrl(tag));
            Add(GitHubChecksumsUrl(tag));
        }

        return urls;
    }

    /// <summary>
    /// 附件 digest 缺失时补齐摘要：读取同一 Release 的 SHA256SUMS 并按所选附件名取值。
    /// RejectReason 非空表示发布已声明摘要却取不到或找不到对应文件，调用方必须拒绝。
    /// Absent 表示该 Release 本来就没有 SHA256SUMS，保留体积与 FileVersion 校验。
    /// </summary>
    private async Task<(ReleaseInfo Release, string? RejectReason, bool Absent)> ResolveReleaseChecksumAsync(
        ReleaseInfo release)
    {
        if (!string.IsNullOrWhiteSpace(release.Sha256))
        {
            return (release, null, false);
        }

        bool known = release.AssetNames.Count > 0;
        bool listed = ReleaseDeclaresChecksums(release.AssetNames);
        string assetName = release.AssetName
            ?? AssetNameFromUrl(release.DownloadUrl)
            ?? SetupAssetName(CurrentRuntimeMajor);

        bool sawMissing = false;
        bool sawUnavailable = false;
        foreach (string url in ChecksumsCandidates(release.DownloadUrl, release.TagName))
        {
            var (state, text) = await FetchChecksumsAsync(url);
            if (state == RemoteTextState.Present)
            {
                string? hash = LookupPublishedSha256(text, assetName, CurrentRuntimeMajor);
                if (hash == null)
                {
                    DebugLog.Log($"SHA256SUMS 中没有 {assetName} 的有效摘要，拒绝安装 {release.TagName}");
                    return (release, "发布的 SHA256SUMS 中没有对应安装包的摘要", false);
                }

                DebugLog.Log($"附件无 digest，改用 SHA256SUMS 校验 {release.TagName} / {assetName}");
                return (WithSha256(release, hash), null, false);
            }

            if (state == RemoteTextState.Missing)
            {
                sawMissing = true;
            }
            else
            {
                sawUnavailable = true;
            }
        }

        if (listed)
        {
            DebugLog.Log($"Release 声明了 SHA256SUMS 但取不到（missing={sawMissing} unavailable={sawUnavailable}），拒绝 {release.TagName}");
            return (release, "发布已提供 SHA256SUMS，但无法取得摘要", false);
        }

        if (known)
        {
            // 附件列表已知且没有 SHA256SUMS：旧 Release，保留原校验。
            return (release, null, true);
        }

        if (sawMissing && !sawUnavailable)
        {
            // 附件列表未知时，只有每一侧都明确 404/410，才能认定该 Release 本来就没有 SHA256SUMS。
            // 一侧 404、另一侧请求失败时，失败的那一侧仍可能有摘要文件，不能当成旧版本放行。
            return (release, null, true);
        }

        // 附件列表未知（页面回退），两侧摘要文件都没能确认存在与否：无法证明未声明，拒绝。
        DebugLog.Log($"无法确认 {release.TagName} 是否发布了 SHA256SUMS，拒绝安装");
        return (release, "无法确认发布摘要，请稍后重试", false);
    }

    private static string SidecarPath(string packagePath) => packagePath + ChecksumSidecarSuffix;

    private static void WriteChecksumSidecar(string packagePath, string? sha256, bool absent)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(sha256))
            {
                File.WriteAllText(SidecarPath(packagePath), sha256.Trim().ToLowerInvariant());
            }
            else if (absent)
            {
                File.WriteAllText(SidecarPath(packagePath), ChecksumAbsentMarker);
            }
        }
        catch (Exception ex)
        {
            DebugLog.LogException("写入安装包摘要记录失败", ex);
        }
    }

    private static string? ReadChecksumSidecar(string packagePath)
    {
        try
        {
            string path = SidecarPath(packagePath);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 安装前复核已下载包。返回 null 表示可以安装，否则为拒绝原因。
    /// 优先用下载时记录的摘要；没有记录（旧版本下载的包）时再取该 tag 的 SHA256SUMS。
    /// </summary>
    private string? VerifyPendingBeforeInstall(PendingUpdate pending)
    {
        string? sidecar = ReadChecksumSidecar(pending.LocalPath);
        if (string.Equals(sidecar, ChecksumAbsentMarker, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? expected = ParseAssetSha256(sidecar);
        if (expected != null)
        {
            if (MatchesSha256(pending.LocalPath, expected))
            {
                return null;
            }

            DebugLog.Log($"安装前摘要校验失败: {pending.LocalPath}");
            return "安装包校验失败，已丢弃，请重新检查更新";
        }

        bool sawMissing = false;
        bool sawUnavailable = false;
        foreach (string url in ChecksumsCandidates(null, pending.TagName))
        {
            var (state, text) = FetchChecksumsSync(url);
            if (state == RemoteTextState.Present)
            {
                string assetName = SetupAssetName(pending.RuntimeMajor);
                string? hash = LookupPublishedSha256(text, assetName, pending.RuntimeMajor);
                if (hash == null)
                {
                    return "发布的 SHA256SUMS 中没有对应安装包的摘要，已拒绝安装";
                }

                if (!MatchesSha256(pending.LocalPath, hash))
                {
                    return "安装包校验失败，已丢弃，请重新检查更新";
                }

                WriteChecksumSidecar(pending.LocalPath, hash, absent: false);
                return null;
            }

            if (state == RemoteTextState.Missing)
            {
                sawMissing = true;
            }
            else
            {
                sawUnavailable = true;
            }
        }

        if (sawMissing && !sawUnavailable)
        {
            // 只有每一侧都明确没有 SHA256SUMS，才当作旧 Release 保留原校验。
            // 一侧 404、另一侧请求失败时，失败的那一侧仍可能有摘要文件，拒绝安装。
            return null;
        }

        // 没有下载记录，摘要文件也取不到：无法排除该 Release 声明过摘要，拒绝安装。
        DebugLog.Log($"安装前无法取得 {pending.TagName} 的 SHA256SUMS（missing={sawMissing}），拒绝安装");
        return "无法取得发布摘要，已拒绝安装，请联网后重新检查更新";
    }

    private string? _lastDownloadFailureReason;

    /// <summary>最近一次解析出「该 Release 本来就没有 SHA256SUMS」，用于记录安装前复核依据。</summary>
    private bool _pendingChecksumAbsent;

    internal static bool MatchesSha256(string path, string? expectedSha256) =>
        MatchesSha256(path, expectedSha256, out _);

    internal static bool MatchesSha256(string path, string? expectedSha256, out string? actualSha256)
    {
        actualSha256 = null;
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return true;
        }

        try
        {
            using var stream = File.OpenRead(path);
            byte[] hash = System.Security.Cryptography.SHA256.HashData(stream);
            actualSha256 = Convert.ToHexString(hash).ToLowerInvariant();
            return string.Equals(actualSha256, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>比较两个版本号（x.y.z），candidate 大于 current 时为 true。</summary>
    internal static bool IsNewer(string candidate, string current)
    {
        if (!TryParseVersion(candidate, out var c) || !TryParseVersion(current, out var cur))
        {
            return false;
        }

        for (int i = 0; i < 3; i++)
        {
            if (c[i] != cur[i])
            {
                return c[i] > cur[i];
            }
        }

        return false;
    }

    private static bool TryParseVersion(string text, out int[] parts)
    {
        parts = new[] { 0, 0, 0 };
        string[] tokens = text.Split('.', '-');
        if (tokens.Length < 1)
        {
            return false;
        }

        for (int i = 0; i < 3 && i < tokens.Length; i++)
        {
            if (!int.TryParse(tokens[i].Trim(), out int value))
            {
                return false;
            }

            parts[i] = value;
        }

        return true;
    }

    public void Dispose()
    {
        _scheduleTimer?.Dispose();
        _http.Dispose();
        _gate.Dispose();
    }
}

/// <summary>更新检查结果状态。</summary>
public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Ready,
    Failed
}

/// <summary>一次更新检查的结果。</summary>
public sealed class UpdateCheckResult
{
    public UpdateCheckStatus Status { get; init; }
    public ReleaseInfo? Release { get; init; }
    public PendingUpdate? Pending { get; init; }
    public string? Message { get; init; }

    public static UpdateCheckResult UpToDate() => new()
    {
        Status = UpdateCheckStatus.UpToDate,
        Message = $"当前已是最新版本 v{UpdateService.InstalledVersion}"
    };

    public static UpdateCheckResult UpdateAvailable(ReleaseInfo release) => new()
    {
        Status = UpdateCheckStatus.UpdateAvailable,
        Release = release,
        Message = $"发现新版本 {release.TagName}"
    };

    public static UpdateCheckResult Ready(PendingUpdate pending) => new()
    {
        Status = UpdateCheckStatus.Ready,
        Pending = pending,
        Message = $"新版本 {pending.TagName} 已下载"
    };

    public static UpdateCheckResult Fail(string message) => new()
    {
        Status = UpdateCheckStatus.Failed,
        Message = message
    };
}

/// <summary>一次更新检查的发布信息。</summary>
public sealed class ReleaseInfo
{
    public string Version { get; init; } = string.Empty;
    public string TagName { get; init; } = string.Empty;
    public string? DownloadUrl { get; init; }
    public long AssetSize { get; init; }
    public string? Notes { get; init; }

    /// <summary>该 Release 实际发布的附件名，用于「没有当前运行时的包」时给出明确提示。</summary>
    public IReadOnlyList<string> AssetNames { get; init; } = Array.Empty<string>();

    /// <summary>发布摘要（来自 GitHub asset digest；缺省时改读同一 Release 的 SHA256SUMS）。</summary>
    public string? Sha256 { get; init; }

    /// <summary>本次选中的发布附件名，用于在 SHA256SUMS 中查找对应摘要。</summary>
    public string? AssetName { get; init; }
}

internal sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubAssetDto>? Assets { get; set; }
}

internal sealed class GitHubAssetDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("digest")]
    public string? Digest { get; set; }
}
