using System.Diagnostics;
using System.IO;
using QuickClip.Services;
using Xunit;

namespace QuickClip.Tests;

/// <summary>
/// 更新版本判断回归测试：
/// 旧进程/旧安装包都不能被当成「新版本」，否则托盘会误报
/// 「发现新版本 X 已下载」，甚至把已升级的安装降级。
/// </summary>
public class UpdateServiceTests
{
    [Theory]
    [InlineData("1.4.10", "1.4.11", false)]
    [InlineData("1.4.11", "1.4.11", false)]
    [InlineData("1.4.11.0", "1.4.11", false)]
    [InlineData("v1.4.11", "1.4.11", false)]
    [InlineData("1.4.11", "1.4.10", true)]
    [InlineData("1.4.12", "1.4.11", true)]
    [InlineData("1.10.0", "1.9.9", true)]
    public void IsNewer_compares_numeric_parts(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("1.4.11.0", "1.4.11")]
    [InlineData("v1.4.11", "1.4.11")]
    [InlineData(" 1.4.11 ", "1.4.11")]
    [InlineData("1.4", "1.4.0")]
    public void NormalizeVersion_strips_padding_and_prefix(string text, string expected)
    {
        Assert.Equal(expected, UpdateService.NormalizeVersion(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-version")]
    public void NormalizeVersion_rejects_invalid_text(string text)
    {
        Assert.Null(UpdateService.NormalizeVersion(text));
    }

    [Fact]
    public void PickInstalledVersion_keeps_running_when_disk_is_older()
    {
        Assert.Equal(
            "1.4.11",
            UpdateService.PickInstalledVersion("1.4.11", exePath: null));
    }

    [Fact]
    public void PickInstalledVersion_prefers_newer_file_version()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "QuickClip.exe");
        Assert.True(File.Exists(exe), "测试输出目录应包含 QuickClip.exe");

        string expected = UpdateService.NormalizeVersion(
            FileVersionInfo.GetVersionInfo(exe).FileVersion)!;
        string picked = UpdateService.PickInstalledVersion("1.0.0", exe);

        Assert.Equal(expected, picked);
    }

    [Fact]
    public void MatchesFileVersion_only_accepts_the_expected_version()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "QuickClip.exe");
        Assert.True(File.Exists(exe), "测试输出目录应包含 QuickClip.exe");

        string actual = UpdateService.NormalizeVersion(
            FileVersionInfo.GetVersionInfo(exe).FileVersion)!;

        Assert.True(UpdateService.MatchesFileVersion(exe, actual));
        Assert.False(UpdateService.MatchesFileVersion(exe, "9.9.9"));
    }

    [Fact]
    public void FindRestorableUpdate_ignores_package_not_newer_than_installed()
    {
        using var dir = new TempUpdateDir();
        string package = dir.CreatePackage("1.4.10");

        PendingUpdate? pending = UpdateService.FindRestorableUpdate(new[] { package }, "1.4.11", runtimeMajor: 8);

        Assert.Null(pending);
    }

    [Fact]
    public void FindRestorableUpdate_ignores_package_equal_to_installed()
    {
        using var dir = new TempUpdateDir();
        string package = dir.CreatePackage("1.4.11");

        PendingUpdate? pending = UpdateService.FindRestorableUpdate(new[] { package }, "1.4.11", runtimeMajor: 8);

        Assert.Null(pending);
    }

    [Fact]
    public void FindRestorableUpdate_picks_verified_package_and_ignores_leftover()
    {
        using var dir = new TempUpdateDir();
        string valid = dir.CreateRealPackage(TestPackageVersion);
        // 内容还是当前版本，文件名被改成更高的版本号：不能当成新版本。
        string leftover = dir.CreateRealPackage("9.9.9");

        PendingUpdate? pending = UpdateService.FindRestorableUpdate(
            new[] { leftover, valid }, "1.0.0", runtimeMajor: 8);

        Assert.NotNull(pending);
        Assert.Equal(TestPackageVersion, pending!.Version);
        Assert.Equal(valid, pending.LocalPath);
    }

    [Fact]
    public void FindRestorableUpdate_rejects_package_renamed_to_a_newer_version()
    {
        using var dir = new TempUpdateDir();
        string leftover = dir.CreateRealPackage("9.9.9");

        PendingUpdate? pending = UpdateService.FindRestorableUpdate(new[] { leftover }, "1.0.0", runtimeMajor: 8);

        Assert.Null(pending);
    }

    [Fact]
    public void FindRestorableUpdate_ignores_tiny_broken_package()
    {
        using var dir = new TempUpdateDir();
        string tiny = Path.Combine(dir.DirectoryPath, "QuickClip-Setup-1.4.12.exe");
        File.WriteAllBytes(tiny, new byte[16]);

        PendingUpdate? pending = UpdateService.FindRestorableUpdate(new[] { tiny }, "1.4.11", runtimeMajor: 8);

        Assert.Null(pending);
    }

    [Theory]
    [InlineData(8, "QuickClip-net8-1.5.1.exe")]
    [InlineData(10, "QuickClip-net10-1.5.1.exe")]
    public void Local_package_name_carries_the_runtime(int runtimeMajor, string expected)
    {
        // updates 目录由两个运行时共用：落盘名必须带运行时，否则会互相复用/覆盖。
        Assert.Equal(expected, UpdateService.LocalPackageFileName(runtimeMajor, "1.5.1"));
    }

    [Fact]
    public void FindRestorableUpdate_picks_only_the_package_of_the_running_runtime()
    {
        using var dir = new TempUpdateDir();
        // 两个运行时的包同时躺在共用的 updates 目录里
        string net8 = dir.CreateRuntimePackage(8, TestPackageVersion);
        string net10 = dir.CreateRuntimePackage(10, TestPackageVersion);

        PendingUpdate? forNet8 = UpdateService.FindRestorableUpdate(
            new[] { net8, net10 }, "1.0.0", runtimeMajor: 8);
        PendingUpdate? forNet10 = UpdateService.FindRestorableUpdate(
            new[] { net8, net10 }, "1.0.0", runtimeMajor: 10);

        Assert.NotNull(forNet8);
        Assert.Equal(net8, forNet8!.LocalPath);
        Assert.Equal(8, forNet8.RuntimeMajor);

        Assert.NotNull(forNet10);
        Assert.Equal(net10, forNet10!.LocalPath);
        Assert.Equal(10, forNet10.RuntimeMajor);
    }

    [Fact]
    public void FindRestorableUpdate_never_adopts_the_other_runtime_package()
    {
        using var dir = new TempUpdateDir();
        string net8 = dir.CreateRuntimePackage(8, TestPackageVersion);
        string net10 = dir.CreateRuntimePackage(10, TestPackageVersion);

        Assert.Null(UpdateService.FindRestorableUpdate(new[] { net10 }, "1.0.0", runtimeMajor: 8));
        Assert.Null(UpdateService.FindRestorableUpdate(new[] { net8 }, "1.0.0", runtimeMajor: 10));

        // v1.5.0 及更早的旧落盘名（QuickClip-Setup-*.exe，内容固定是 net8）只对 net8 有效
        string legacy = dir.CreateRealPackage(TestPackageVersion);
        Assert.Null(UpdateService.FindRestorableUpdate(new[] { legacy }, "1.0.0", runtimeMajor: 10));
        Assert.NotNull(UpdateService.FindRestorableUpdate(new[] { legacy }, "1.0.0", runtimeMajor: 8));
    }

    [Theory]
    [InlineData(10, 8)] // net8 客户端不能复用 net10 包
    [InlineData(8, 10)] // net10 客户端不能复用 net8 包
    public void Pending_from_another_runtime_is_never_actionable(int packageRuntime, int runningRuntime)
    {
        using var dir = new TempUpdateDir();
        string package = dir.CreateRuntimePackage(packageRuntime, TestPackageVersion);

        var pending = new PendingUpdate
        {
            Version = TestPackageVersion,
            TagName = "v" + TestPackageVersion,
            LocalPath = package,
            Channel = ReleaseChannel.Setup,
            RuntimeMajor = packageRuntime
        };

        Assert.False(UpdateService.CanApplyPending(pending, runningRuntime, "1.0.0"));
        Assert.True(UpdateService.CanApplyPending(pending, packageRuntime, "1.0.0"));
    }

    [Fact]
    public void Pending_of_the_same_runtime_is_actionable_only_when_newer()
    {
        using var dir = new TempUpdateDir();
        string package = dir.CreateRuntimePackage(8, TestPackageVersion);

        var pending = new PendingUpdate
        {
            Version = TestPackageVersion,
            TagName = "v" + TestPackageVersion,
            LocalPath = package,
            Channel = ReleaseChannel.Setup,
            RuntimeMajor = 8
        };

        Assert.True(UpdateService.CanApplyPending(pending, 8, "1.0.0"));
        Assert.False(UpdateService.CanApplyPending(pending, 8, TestPackageVersion));
    }

    [Theory]
    [InlineData("QuickClip-net8-1.5.1.exe", 8)]
    [InlineData("QuickClip-net10-1.5.1.exe", 10)]
    [InlineData("QuickClip-Setup-win-x64.exe", null)]
    [InlineData("QuickClip.exe", null)]
    [InlineData("", null)]
    public void ParseRuntimeMajorFromName_reads_the_net_marker(string name, int? expected)
    {
        Assert.Equal(expected, UpdateService.ParseRuntimeMajorFromName(name));
    }

    [Fact]
    public void TryParseLocalPackage_accepts_only_the_running_runtimes_name()
    {
        Assert.True(UpdateService.TryParseLocalPackage("QuickClip-net8-1.5.1.exe", 8, out string v8));
        Assert.Equal("1.5.1", v8);

        Assert.False(UpdateService.TryParseLocalPackage("QuickClip-net10-1.5.1.exe", 8, out _));
        Assert.False(UpdateService.TryParseLocalPackage("QuickClip-net8-1.5.1.exe", 10, out _));
        Assert.False(UpdateService.TryParseLocalPackage("QuickClip-net8-1.5.1.zip", 8, out _));

        // 旧落盘名只对 net8 有效（那些版本只有 net8 包）
        Assert.True(UpdateService.TryParseLocalPackage("QuickClip-Setup-1.5.0.exe", 8, out string legacy));
        Assert.Equal("1.5.0", legacy);
        Assert.False(UpdateService.TryParseLocalPackage("QuickClip-Setup-1.5.0.exe", 10, out _));
    }

    [Theory]
    [InlineData("1.0.1", "1.0.4", false)] // 昨天下了 v001，今天远端已是 v004：旧包必须作废
    [InlineData("1.0.4", "1.0.4", true)]
    [InlineData("1.0.5", "1.0.4", true)]
    [InlineData("not-a-version", "1.0.4", true)] // 无法比较时保守复用，不擅自删用户的包
    public void CanReuseDownloadedPackage_only_reuses_when_remote_is_not_newer(
        string pendingVersion, string remoteVersion, bool expected)
    {
        Assert.Equal(expected, UpdateService.CanReuseDownloadedPackage(pendingVersion, remoteVersion));
    }

    [Fact]
    public void PackageVersionAccepts_rejects_renamed_package_but_allows_unknown_version()
    {
        using var dir = new TempUpdateDir();
        string real = dir.CreateRealPackage(TestPackageVersion);
        Assert.True(UpdateService.PackageVersionAccepts(real, TestPackageVersion));
        Assert.False(UpdateService.PackageVersionAccepts(real, "9.9.9"));

        string dummy = dir.CreatePackage("1.4.12"); // 没有版本资源
        Assert.True(UpdateService.PackageVersionAccepts(dummy, "1.4.12"));
    }

    [Fact]
    public void IsReusablePackage_requires_version_and_size_agreement()
    {
        using var dir = new TempUpdateDir();
        string real = dir.CreateRealPackage(TestPackageVersion);
        long size = new FileInfo(real).Length;

        Assert.True(UpdateService.IsReusablePackage(real, TestPackageVersion, size, runtimeMajor: 8));
        Assert.True(UpdateService.IsReusablePackage(real, TestPackageVersion, 0, runtimeMajor: 8));
        Assert.False(UpdateService.IsReusablePackage(real, TestPackageVersion, size + 1, runtimeMajor: 8));
        Assert.False(UpdateService.IsReusablePackage(real, "9.9.9", size, runtimeMajor: 8));

        string dummy = dir.CreatePackage("1.4.12"); // 没有版本资源时只能靠体积确认
        Assert.False(UpdateService.IsReusablePackage(dummy, "1.4.12", 0, runtimeMajor: 8));
        Assert.True(UpdateService.IsReusablePackage(dummy, "1.4.12", 4096, runtimeMajor: 8));
    }

    [Fact]
    public void IsUsablePackageFile_rejects_missing_and_empty_files()
    {
        using var dir = new TempUpdateDir();
        string tiny = Path.Combine(dir.DirectoryPath, "QuickClip-Setup-1.4.12.exe");
        File.WriteAllBytes(tiny, new byte[16]);

        Assert.False(UpdateService.IsUsablePackageFile(tiny));
        Assert.False(UpdateService.IsUsablePackageFile(null));
        Assert.False(UpdateService.IsUsablePackageFile(Path.Combine(dir.DirectoryPath, "nope.exe")));
        Assert.True(UpdateService.IsUsablePackageFile(dir.CreatePackage("1.4.12")));
    }

    /// <summary>
    /// Gitee 会清理旧 Release 的附件：附件地址 404 后必须能换到 GitHub 同一 tag、同一运行时的直链，
    /// 不能拿着过期地址一直重试，也不能换到另一个运行时的包。
    /// </summary>
    [Fact]
    public void Fallback_download_url_switches_gitee_to_github_for_same_tag_and_runtime()
    {
        var release = new ReleaseInfo
        {
            Version = "1.5.0",
            TagName = "v1.5.1",
            DownloadUrl = "https://gitee.com/huaxudong/quick-clip/releases/download/v1.5.1/QuickClip-net8-win-x64.exe"
        };

        string? fallback = UpdateService.ResolveFallbackDownloadUrl(release, runtimeMajor: 8);

        Assert.Equal(
            "https://github.com/soldier-cv/quick-clip/releases/download/v1.5.1/QuickClip-net8-win-x64.exe",
            fallback);

        string? net10Fallback = UpdateService.ResolveFallbackDownloadUrl(release, runtimeMajor: 10);

        Assert.Equal(
            "https://github.com/soldier-cv/quick-clip/releases/download/v1.5.1/QuickClip-net10-win-x64.exe",
            net10Fallback);
    }

    [Fact]
    public void Fallback_download_url_is_null_for_github_assets()
    {
        var release = new ReleaseInfo
        {
            Version = "1.5.0",
            TagName = "v1.5.1",
            DownloadUrl = "https://github.com/soldier-cv/quick-clip/releases/download/v1.5.1/QuickClip-net8-win-x64.exe"
        };

        Assert.Null(UpdateService.ResolveFallbackDownloadUrl(release, runtimeMajor: 8));
    }

    /// <summary>
    /// 过渡版本的三个资产：legacy alias（= net8 字节副本）+ net8 + net10。
    /// 只有 alias 的名字含 Setup —— 旧客户端按名字找含 Setup 的 exe，与列表顺序无关。
    /// </summary>
    private static List<GitHubAssetDto> TransitionalReleaseAssets() =>
        new()
        {
            new()
            {
                Name = UpdateService.LegacyNet8AssetName,
                BrowserDownloadUrl = "https://example/legacy-alias",
                Size = 80
            },
            new()
            {
                Name = UpdateService.SetupAssetName(8),
                BrowserDownloadUrl = "https://example/net8",
                Size = 81
            },
            new()
            {
                Name = UpdateService.SetupAssetName(10),
                BrowserDownloadUrl = "https://example/net10",
                Size = 91
            }
        };

    /// <summary>
    /// v1.4.13 的旧选择逻辑原样复刻：assets.Where(IsExe).FirstOrDefault(IsSetup)。
    /// 旧客户端改不了，只能靠命名让它在过渡版本里命中 legacy alias（= net8）。
    /// </summary>
    private static GitHubAssetDto? LegacyPickAsset(IEnumerable<GitHubAssetDto> assets)
    {
        static bool IsExe(GitHubAssetDto a) =>
            a.Name != null && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        static bool IsSetup(GitHubAssetDto a) =>
            a.Name != null && a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase);

        return assets.Where(IsExe).FirstOrDefault(IsSetup);
    }

    /// <summary>GitHub 的 assets 不按上传顺序返回（实测按文件名字母序），这里模拟这个事实。</summary>
    private static List<GitHubAssetDto> SortByAssetName(List<GitHubAssetDto> assets) =>
        assets.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

    [Fact]
    public void Legacy_client_fuzzy_pick_hits_the_alias_after_assets_are_sorted_by_name()
    {
        var sorted = SortByAssetName(TransitionalReleaseAssets());

        // 按名字排序后 net10 排在最前——正是这次要修掉的坑：旧客户端不能靠顺序保护。
        Assert.Equal(UpdateService.SetupAssetName(10), sorted[0].Name);

        GitHubAssetDto? picked = LegacyPickAsset(sorted);

        Assert.NotNull(picked);
        Assert.Equal(UpdateService.LegacyNet8AssetName, picked!.Name);
        Assert.Equal("https://example/legacy-alias", picked.BrowserDownloadUrl);
    }

    [Fact]
    public void Legacy_client_fuzzy_pick_hits_the_alias_in_every_asset_order()
    {
        int seen = 0;
        foreach (List<GitHubAssetDto> permutation in Permutations(TransitionalReleaseAssets()))
        {
            seen++;
            Assert.Equal(UpdateService.LegacyNet8AssetName, LegacyPickAsset(permutation)!.Name);
        }

        Assert.Equal(6, seen);
    }

    private static IEnumerable<List<GitHubAssetDto>> Permutations(List<GitHubAssetDto> items)
    {
        if (items.Count <= 1)
        {
            yield return items;
            yield break;
        }

        for (int i = 0; i < items.Count; i++)
        {
            var rest = items.Where((_, index) => index != i).ToList();
            foreach (List<GitHubAssetDto> tail in Permutations(rest))
            {
                var head = new List<GitHubAssetDto> { items[i] };
                head.AddRange(tail);
                yield return head;
            }
        }
    }

    [Theory]
    [InlineData(8, "QuickClip-net8-win-x64.exe", 81)]
    [InlineData(10, "QuickClip-net10-win-x64.exe", 91)]
    public void PickAsset_selects_exactly_the_package_for_the_running_runtime(
        int runtimeMajor, string expected, long expectedSize)
    {
        GitHubAssetDto? picked = UpdateService.PickAsset(TransitionalReleaseAssets(), runtimeMajor);

        Assert.NotNull(picked);
        Assert.Equal(expected, picked!.Name);
        Assert.Equal(expectedSize, picked.Size);
    }

    [Theory]
    [InlineData(8, "QuickClip-net8-win-x64.exe")]
    [InlineData(10, "QuickClip-net10-win-x64.exe")]
    public void PickAsset_is_independent_of_asset_order(int runtimeMajor, string expected)
    {
        // 排序前后都要选到同一份，证明选包不依赖 Release 资产的返回顺序。
        Assert.Equal(expected, UpdateService.PickAsset(TransitionalReleaseAssets(), runtimeMajor)!.Name);
        Assert.Equal(
            expected,
            UpdateService.PickAsset(SortByAssetName(TransitionalReleaseAssets()), runtimeMajor)!.Name);
    }

    [Fact]
    public void PickAsset_net8_falls_back_to_alias_when_the_tagged_package_is_missing()
    {
        var assets = new List<GitHubAssetDto>
        {
            new() { Name = UpdateService.LegacyNet8AssetName, BrowserDownloadUrl = "https://example/legacy-alias" },
            new() { Name = UpdateService.SetupAssetName(10), BrowserDownloadUrl = "https://example/net10" }
        };

        GitHubAssetDto? picked = UpdateService.PickAsset(assets, runtimeMajor: 8);

        Assert.NotNull(picked);
        Assert.Equal(UpdateService.LegacyNet8AssetName, picked!.Name);
    }

    [Fact]
    public void PickAsset_net10_never_falls_back_to_net8_or_alias()
    {
        var assets = new List<GitHubAssetDto>
        {
            new() { Name = UpdateService.LegacyNet8AssetName, BrowserDownloadUrl = "https://example/legacy-alias" },
            new() { Name = UpdateService.SetupAssetName(8), BrowserDownloadUrl = "https://example/net8" }
        };

        Assert.Null(UpdateService.PickAsset(assets, runtimeMajor: 10));

        // 同一份清单里 net8 客户端仍然能拿到自己的包（只是不会串到 net10）
        Assert.Equal(UpdateService.SetupAssetName(8), UpdateService.PickAsset(assets, runtimeMajor: 8)!.Name);
    }

    [Fact]
    public void PickAsset_requires_an_exact_asset_name()
    {
        var assets = new List<GitHubAssetDto>
        {
            // 名字相近但不是约定名：不能模糊命中
            new() { Name = "QuickClip-net8-win-x64-backup.exe", BrowserDownloadUrl = "https://example/backup" },
            new() { Name = "QuickClip-net8-win-x86.exe", BrowserDownloadUrl = "https://example/x86" },
            new() { Name = "QuickClip-net8-win-x64.zip", BrowserDownloadUrl = "https://example/zip" }
        };

        Assert.Null(UpdateService.PickAsset(assets, runtimeMajor: 8));
    }

    [Fact]
    public void PickAsset_returns_null_when_only_another_runtime_was_published()
    {
        var net10Only = new List<GitHubAssetDto>
        {
            new() { Name = UpdateService.SetupAssetName(10), BrowserDownloadUrl = "https://example/net10" }
        };

        Assert.Null(UpdateService.PickAsset(net10Only, runtimeMajor: 8));

        var net8Only = new List<GitHubAssetDto>
        {
            new() { Name = UpdateService.SetupAssetName(8), BrowserDownloadUrl = "https://example/net8" }
        };

        Assert.Null(UpdateService.PickAsset(net8Only, runtimeMajor: 10));
    }

    [Fact]
    public void PickAsset_accepts_legacy_name_only_for_net8()
    {
        var assets = new List<GitHubAssetDto>
        {
            new() { Name = UpdateService.LegacyNet8AssetName, BrowserDownloadUrl = "https://example/legacy" }
        };

        Assert.NotNull(UpdateService.PickAsset(assets, runtimeMajor: 8));
        Assert.Null(UpdateService.PickAsset(assets, runtimeMajor: 10));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    public void Setup_asset_name_and_direct_url_follow_the_runtime(int runtimeMajor)
    {
        Assert.Equal(
            $"QuickClip-net{runtimeMajor}-win-x64.exe",
            UpdateService.SetupAssetName(runtimeMajor));

        Assert.Equal(
            $"https://github.com/soldier-cv/quick-clip/releases/download/v1.5.1/QuickClip-net{runtimeMajor}-win-x64.exe",
            UpdateService.BuildDirectDownloadUrl("v1.5.1", runtimeMajor));
    }

    [Fact]
    public void Missing_runtime_asset_message_names_the_runtime_and_published_files()
    {
        string message = UpdateService.BuildMissingRuntimeAssetMessage(
            "v1.5.1", 10, new[] { "QuickClip-net8-win-x64.exe" });

        Assert.Contains("v1.5.1", message);
        Assert.Contains(".NET 10", message);
        Assert.Contains("QuickClip-net8-win-x64.exe", message);
        Assert.Contains("不会跨运行时安装", message);
    }

    [Fact]
    public void Current_runtime_selects_its_own_asset()
    {
        // 同一个测试在两个 TFM 下各跑一遍：net8 leg 必须选 net8 包，net10 leg 必须选 net10 包。
        int major = UpdateService.CurrentRuntimeMajor;
        GitHubAssetDto? picked = UpdateService.PickAsset(TransitionalReleaseAssets(), major);

        Assert.NotNull(picked);
        Assert.Equal(UpdateService.SetupAssetName(major), picked!.Name);
    }

    /// <summary>
    /// 命名不变式：三个产物里**只有** legacy alias 含 Setup。
    /// 这是旧客户端（按名字找含 Setup 的 exe）不会误选另一个运行时的唯一保证，
    /// 与 Release 资产返回顺序完全无关。
    /// </summary>
    [Fact]
    public void Only_the_legacy_alias_contains_Setup_in_its_name()
    {
        string[] names =
        {
            UpdateService.LegacyNet8AssetName,
            UpdateService.SetupAssetName(8),
            UpdateService.SetupAssetName(10)
        };

        string[] withSetup = names
            .Where(n => n.Contains("Setup", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.Single(withSetup);
        Assert.Equal(UpdateService.LegacyNet8AssetName, withSetup[0]);
        Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    /// <summary>
    /// release.yml 必须把三个资产都发到 GitHub Release。
    /// Gitee 附件同步已移到本机 Woodpecker（.woodpecker/gitee-sync.yaml，通用脚本按
    /// GitHub Release 实际资产镜像，不再在 release.yml 里维护附件清单）。
    /// </summary>
    [Fact]
    public void Release_workflow_publishes_all_assets_and_checksums()
    {
        string workflow = File.ReadAllText(
            Path.Combine(FindRepoRoot()!, ".github", "workflows", "release.yml"));

        int filesStart = workflow.IndexOf("files: |", StringComparison.Ordinal);
        Assert.True(filesStart >= 0, "release.yml 里找不到 GitHub Release 的 files 块");
        int filesEnd = workflow.IndexOf("body_path:", filesStart, StringComparison.Ordinal);
        Assert.True(filesEnd > filesStart);
        AssertContainsAll(
            workflow[filesStart..filesEnd],
            UpdateService.LegacyNet8AssetName,
            UpdateService.SetupAssetName(8),
            UpdateService.SetupAssetName(10),
            "SHA256SUMS");

        // Gitee 镜像通道必须还在：tag 事件触发本机同步流水线
        string sync = File.ReadAllText(
            Path.Combine(FindRepoRoot()!, ".woodpecker", "gitee-sync.yaml"));
        Assert.Contains("event: tag", sync);
        Assert.Contains("gitee_release_sync.sh", sync);
    }

    private static void AssertContainsAll(string text, params string[] names)
    {
        foreach (string name in names)
        {
            Assert.True(
                text.Contains(name, StringComparison.Ordinal),
                $"release.yml 里缺少发布产物 {name}");
        }
    }

    /// <summary>从测试输出目录向上找仓库根（含 QuickClip.sln）。</summary>
    private static string? FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "QuickClip.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>测试包里真实的版本号（取自测试输出目录的 QuickClip.exe）。</summary>
    private static string TestPackageVersion =>
        UpdateService.NormalizeVersion(
            FileVersionInfo.GetVersionInfo(TestExePath).FileVersion)!;

    private static string TestExePath => Path.Combine(AppContext.BaseDirectory, "QuickClip.exe");

    /// <summary>一次性临时更新目录，测试结束自动删除。</summary>
    private sealed class TempUpdateDir : IDisposable
    {
        public string DirectoryPath { get; }

        public TempUpdateDir()
        {
            DirectoryPath = Path.Combine(
                Path.GetTempPath(),
                "quickclip-update-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
        }

        public string CreatePackage(string version)
        {
            string file = Path.Combine(DirectoryPath, $"QuickClip-Setup-{version}.exe");
            File.WriteAllBytes(file, new byte[4096]);
            return file;
        }

        /// <summary>用真实 exe 冒充安装包：带版本信息，用来验证「按包内版本校验」。</summary>
        public string CreateRealPackage(string fileNameVersion)
        {
            string file = Path.Combine(DirectoryPath, $"QuickClip-Setup-{fileNameVersion}.exe");
            File.Copy(TestExePath, file, overwrite: true);
            return file;
        }

        /// <summary>按当前落盘命名规则造一个带运行时的安装包。</summary>
        public string CreateRuntimePackage(int runtimeMajor, string version)
        {
            string file = Path.Combine(
                DirectoryPath, UpdateService.LocalPackageFileName(runtimeMajor, version));
            File.Copy(TestExePath, file, overwrite: true);
            return file;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
            catch
            {
                // 测试清理失败不影响结论
            }
        }
    }

    [Fact]
    public void PreferAuthoritativeUpdate_uses_higher_github_release()
    {
        var gitee = UpdateCheckResult.UpdateAvailable(new ReleaseInfo
        {
            Version = "1.1.0",
            TagName = "v1.1.0",
            DownloadUrl = "https://gitee.com/x/a.exe"
        });
        var github = UpdateCheckResult.UpdateAvailable(new ReleaseInfo
        {
            Version = "1.2.0",
            TagName = "v1.2.0",
            DownloadUrl = "https://github.com/x/b.exe"
        });

        var picked = UpdateService.PreferAuthoritativeUpdate(gitee, github);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, picked.Status);
        Assert.Equal("1.2.0", picked.Release!.Version);
    }

    [Fact]
    public void PreferAuthoritativeUpdate_keeps_gitee_when_probe_fails_and_marks_source()
    {
        var gitee = UpdateCheckResult.UpdateAvailable(new ReleaseInfo
        {
            Version = "1.1.0",
            TagName = "v1.1.0",
            DownloadUrl = "https://gitee.com/x/a.exe"
        });
        var probe = UpdateCheckResult.Fail("连接 GitHub API 超时");

        var picked = UpdateService.PreferAuthoritativeUpdate(gitee, probe);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, picked.Status);
        Assert.Equal("1.1.0", picked.Release!.Version);
        Assert.Contains("仅确认到 Gitee", picked.Message);
    }

    [Fact]
    public void PreferAuthoritativeUpdate_keeps_gitee_when_github_not_newer()
    {
        var gitee = UpdateCheckResult.UpdateAvailable(new ReleaseInfo
        {
            Version = "1.2.0",
            TagName = "v1.2.0",
            DownloadUrl = "https://gitee.com/x/a.exe"
        });
        var github = UpdateCheckResult.UpdateAvailable(new ReleaseInfo
        {
            Version = "1.1.0",
            TagName = "v1.1.0",
            DownloadUrl = "https://github.com/x/b.exe"
        });

        var picked = UpdateService.PreferAuthoritativeUpdate(gitee, github);
        Assert.Equal("1.2.0", picked.Release!.Version);
        Assert.DoesNotContain("仅确认到 Gitee", picked.Message ?? "");
    }

    [Theory]
    [InlineData("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("SHA256:0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("sha256:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz", null)]
    [InlineData("sha256:0123456789abcdef", null)]
    [InlineData("md5:deadbeef", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseAssetSha256_reads_github_digest(string? digest, string? expected)
    {
        Assert.Equal(expected, UpdateService.ParseAssetSha256(digest));
    }

    [Fact]
    public void PreferAuthoritativeUpdate_merges_github_digest_and_size_on_same_version()
    {
        string sha = new string('a', 64);
        var gitee = UpdateCheckResult.UpdateAvailable(new ReleaseInfo
        {
            Version = "1.5.3",
            TagName = "v1.5.3",
            DownloadUrl = "https://gitee.com/huaxudong/quick-clip/releases/download/v1.5.3/QuickClip-net8-win-x64.exe",
            AssetSize = 0,
            Sha256 = null
        });
        var github = UpdateCheckResult.UpdateAvailable(new ReleaseInfo
        {
            Version = "1.5.3",
            TagName = "v1.5.3",
            DownloadUrl = "https://github.com/soldier-cv/quick-clip/releases/download/v1.5.3/QuickClip-net8-win-x64.exe",
            AssetSize = 123456,
            Sha256 = sha
        });

        var picked = UpdateService.PreferAuthoritativeUpdate(gitee, github);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, picked.Status);
        Assert.Contains("gitee.com", picked.Release!.DownloadUrl);
        Assert.Equal(sha, picked.Release.Sha256);
        Assert.Equal(123456, picked.Release.AssetSize);
    }

    [Fact]
    public void MatchesSha256_and_IsReusablePackage_reject_same_length_tampered_cache()
    {
        string temp = Path.Combine(Path.GetTempPath(), $"qc-sha-{Guid.NewGuid():N}.exe");
        try
        {
            byte[] payload = new byte[2048];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 251);
            File.WriteAllBytes(temp, payload);
            string goodSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();

            Assert.True(UpdateService.MatchesSha256(temp, goodSha));
            Assert.True(UpdateService.MatchesSha256(temp, goodSha.ToUpperInvariant()));
            Assert.True(UpdateService.MatchesSha256(temp, null));
            Assert.False(UpdateService.MatchesSha256(temp, new string('0', 64)));
            Assert.False(UpdateService.MatchesSha256(temp + ".missing", goodSha));

            // 同长度内容不符缓存必须被 IsReusablePackage 拒绝
            Assert.True(UpdateService.IsReusablePackage(temp, "1.5.3", payload.Length, 8, goodSha));
            Assert.False(UpdateService.IsReusablePackage(temp, "1.5.3", payload.Length, 8, new string('f', 64)));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private const string SumsSample =
        "bd530883d74cfd7e6f8bca08fe99558b9ae2b43f1706063b037c761974c3ddba  QuickClip-Setup-win-x64.exe\n" +
        "bd530883d74cfd7e6f8bca08fe99558b9ae2b43f1706063b037c761974c3ddba  QuickClip-net8-win-x64.exe\n" +
        "86ceae863b919ecf648b16f6607b809665f6d4fb3d880361f8b2c92669a4465d *QuickClip-net10-win-x64.exe\n";

    [Fact]
    public void ParseSha256Sums_reads_selected_asset_only()
    {
        Assert.Equal(
            "86ceae863b919ecf648b16f6607b809665f6d4fb3d880361f8b2c92669a4465d",
            UpdateService.ParseSha256Sums(SumsSample, "QuickClip-net10-win-x64.exe"));
        Assert.Equal(
            "bd530883d74cfd7e6f8bca08fe99558b9ae2b43f1706063b037c761974c3ddba",
            UpdateService.ParseSha256Sums(SumsSample.Replace("\n", "\r\n"), "quickclip-net8-win-x64.exe"));
        Assert.Null(UpdateService.ParseSha256Sums(SumsSample, "QuickClip-net9-win-x64.exe"));
        Assert.Null(UpdateService.ParseSha256Sums(SumsSample, null));
        Assert.Null(UpdateService.ParseSha256Sums("<html>not found</html>", "QuickClip-net8-win-x64.exe"));
        Assert.Null(UpdateService.ParseSha256Sums("zzzz  QuickClip-net8-win-x64.exe", "QuickClip-net8-win-x64.exe"));
    }

    [Fact]
    public void LookupPublishedSha256_accepts_net8_alias_equivalent()
    {
        string aliasOnly = "bd530883d74cfd7e6f8bca08fe99558b9ae2b43f1706063b037c761974c3ddba  QuickClip-Setup-win-x64.exe\n";
        Assert.Equal(
            "bd530883d74cfd7e6f8bca08fe99558b9ae2b43f1706063b037c761974c3ddba",
            UpdateService.LookupPublishedSha256(aliasOnly, "QuickClip-net8-win-x64.exe", 8));
        Assert.Null(UpdateService.LookupPublishedSha256(aliasOnly, "QuickClip-net10-win-x64.exe", 10));
    }

    [Fact]
    public void BuildChecksumsUrl_points_to_same_release_directory()
    {
        Assert.Equal(
            "https://gitee.com/huaxudong/quick-clip/releases/download/v1.5.4/SHA256SUMS",
            UpdateService.BuildChecksumsUrl("https://gitee.com/huaxudong/quick-clip/releases/download/v1.5.4/QuickClip-net8-win-x64.exe"));
        Assert.Equal(
            "https://github.com/soldier-cv/quick-clip/releases/download/v1.5.4/SHA256SUMS",
            UpdateService.BuildChecksumsUrl("https://github.com/soldier-cv/quick-clip/releases/download/v1.5.4/QuickClip-net10-win-x64.exe"));
        Assert.Null(UpdateService.BuildChecksumsUrl("https://example.com/a/b.exe"));
        Assert.Null(UpdateService.BuildChecksumsUrl(null));
    }

    [Fact]
    public void ReleaseDeclaresChecksums_detects_published_sums()
    {
        Assert.True(UpdateService.ReleaseDeclaresChecksums(new[] { "QuickClip-net8-win-x64.exe", "SHA256SUMS" }));
        Assert.False(UpdateService.ReleaseDeclaresChecksums(new[] { "QuickClip-net8-win-x64.exe" }));
        Assert.False(UpdateService.ReleaseDeclaresChecksums(Array.Empty<string>()));
}
}
