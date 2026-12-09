using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using QuickClip.Models;
using QuickClip.Native;

namespace QuickClip.Services;

/// <summary>从剪贴板抓取的一次数据快照。</summary>
public sealed class CapturedClipboardData
{
    public ClipboardContentType ContentType { get; set; }
    public string? Text { get; set; }
    public string[]? Files { get; set; }

    /// <summary>CF_HTML 原文（来自富文本来源，如浏览器 / Word）。</summary>
    public string? Html { get; set; }

    /// <summary>CF_RTF 原文。</summary>
    public string? Rtf { get; set; }
    public string? PreviewPath { get; set; }
    public long CharCount { get; set; }
    public string? DedupKey { get; set; }

    /// <summary>读取时的剪贴板序列号（用于识别「这是我们自己刚写进去的内容」）。</summary>
    public uint SequenceNumber { get; set; }
}

/// <summary>
/// 从系统剪贴板提取文本/文件/图片（原生 Win32 只读，OpenClipboard 失败即跳过，
/// 不会像 OLE 那样无限等待延迟渲染的属主进程）。
/// 仅只读系统剪贴板：超限只表示「不写入 QuickClip 历史」，绝不 Clear/Set 剪贴板，
/// 因此用户仍可把原内容粘贴到任意程序。
/// </summary>
public static class ClipboardDataExtractor
{
    public static CapturedClipboardData? Capture(AppPaths paths)
    {
        try
        {
            // 安全探测（纯查询，不打开剪贴板）：被占用或属主窗口卡死时整体跳过。
            // 卡死属主的延迟渲染会让 GetClipboardData 永久阻塞，被看门狗放弃的线程
            // 会一直持有剪贴板，导致全系统复制后无法粘贴（见 ClipboardPipeline 看门狗注释）。
            if (!NativeClipboard.CanReadSafely())
            {
                DebugLog.Log($"跳过本次捕获：剪贴板暂不可安全读取，占用={NativeClipboard.DescribeOccupant() ?? "无（属主窗口卡死）"}");
                return null;
            }

            // 先取序列号再读内容：读取可能耗时，读完再比一次，
            // 若期间剪贴板又变了，本次快照已过期（那次变更会再触发一次通知），直接丢弃。
            uint sequenceBefore = NativeClipboard.CurrentSequence;

            CapturedClipboardData? data = null;

            // 优先级：文件 > 文本 > 图片
            // 注意：Windows 资源管理器复制文件时会同时放入 CF_HDROP 与 CF_UNICODETEXT（文件路径文本），
            // 必须优先检测 CF_HDROP 文件列表，否则文件会被错误识别为普通文本。
            string[]? files = NativeClipboard.TryGetFiles();
            if (files is { Length: > 0 })
            {
                data = CaptureFiles(files);
            }
            else
            {
                // 一次打开剪贴板读全：纯文本 + HTML Format + Rich Text Format
                var textData = NativeClipboard.TryGetTextFormats();
                if (!string.IsNullOrEmpty(textData.Text))
                {
                    data = CaptureText(textData.Text, textData.Html, textData.Rtf);
                }
                else
                {
                    using var bitmap = ClipboardImageNormalizer.TryCaptureBitmap();
                    if (bitmap != null)
                    {
                        data = CaptureImage(bitmap, paths);
                    }
                }
            }

            if (data == null)
            {
                return null;
            }

            uint sequenceAfter = NativeClipboard.CurrentSequence;
            if (sequenceAfter != sequenceBefore)
            {
                DebugLog.LogDetail($"剪贴板在读取期间再次变更（{sequenceBefore} → {sequenceAfter}），丢弃本次快照");
                TryDelete(data.PreviewPath);
                return null;
            }

            data.SequenceNumber = sequenceAfter;
            return data;
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            // 剪贴板被其他进程占用 / GDI 解码失败等瞬时错误，静默忽略
        }

        return null;
    }

    private static CapturedClipboardData? CaptureText(string text, string? html, string? rtf)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // 超大文本：不记历史；系统剪贴板未动，别处仍可粘贴
        if (text.Length > SettingsService.MaxCaptureTextChars)
        {
            DebugLog.Log(
                $"跳过历史记录：文本过长 {text.Length} 字符 " +
                $"(上限 {SettingsService.MaxCaptureTextChars})，系统剪贴板未改动");
            return null;
        }

        bool isLink = Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        return new CapturedClipboardData
        {
            ContentType = isLink ? ClipboardContentType.Link : ClipboardContentType.Text,
            Text = text,
            Html = html,
            Rtf = rtf,
            CharCount = text.Length,
            DedupKey = "text:" + text
        };
    }

    /// <summary>
    /// 文件复制：系统剪贴板只有路径列表，不拷贝文件本体。
    /// 我们同样只记路径；大文件/任意体积文件都不进 SQLite BLOB，粘贴仍走系统路径。
    /// </summary>
    private static CapturedClipboardData? CaptureFiles(string[] files)
    {
        string joined = string.Join(Environment.NewLine, files);
        // 路径列表本身过大时跳过入库（极端：海量文件多选）；不影响系统粘贴
        if (joined.Length > SettingsService.MaxCaptureTextChars)
        {
            DebugLog.Log(
                $"跳过历史记录：文件路径列表过长 {joined.Length} 字符 " +
                $"(上限 {SettingsService.MaxCaptureTextChars})，系统剪贴板未改动");
            return null;
        }

        long totalBytes = 0;
        var key = "files:" + string.Join('|', files.Select(f =>
        {
            try
            {
                var info = new FileInfo(f);
                if (info.Exists)
                {
                    totalBytes += info.Length;
                }

                return info.Name + ":" + info.Length + ":" + info.LastWriteTimeUtc.Ticks;
            }
            catch
            {
                return f;
            }
        }));

        return new CapturedClipboardData
        {
            ContentType = ClipboardContentType.File,
            Files = files,
            Text = joined,
            // 展示用：总字节数（非文件个数）
            CharCount = totalBytes > 0 ? totalBytes : files.Length,
            DedupKey = key
        };
    }

    private static CapturedClipboardData? CaptureImage(Bitmap image, AppPaths paths)
    {
        // 先看像素规模，避免超大图编码拖死进程
        long pixels = (long)image.Width * image.Height;
        if (pixels > SettingsService.MaxCaptureImagePixels)
        {
            DebugLog.Log(
                $"跳过历史记录：图片像素过大 {image.Width}x{image.Height} " +
                $"({pixels} px, 上限 {SettingsService.MaxCaptureImagePixels})，系统剪贴板未改动");
            return null;
        }

        string fileName = $"img_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.png";
        string fullPath = Path.Combine(paths.PreviewDir, fileName);

        try
        {
            image.Save(fullPath, System.Drawing.Imaging.ImageFormat.Png);

            long size = new FileInfo(fullPath).Length;
            if (size > SettingsService.MaxCaptureImageBytes)
            {
                TryDelete(fullPath);
                DebugLog.Log(
                    $"跳过历史记录：图片落盘过大 {size} 字节 " +
                    $"(上限 {SettingsService.MaxCaptureImageBytes})，系统剪贴板未改动");
                return null;
            }

            return new CapturedClipboardData
            {
                ContentType = ClipboardContentType.Image,
                PreviewPath = fullPath,
                CharCount = size,
                DedupKey = "img:" + ComputeHash(fullPath)
            };
        }
        catch
        {
            TryDelete(fullPath);
            throw;
        }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>计算文件 SHA256 哈希，用于图片去重。</summary>
    public static string ComputeHash(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream));
    }
}
