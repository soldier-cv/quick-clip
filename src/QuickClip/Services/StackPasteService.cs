using System.Windows;
using Application = System.Windows.Application;
using Clipboard = System.Windows.Clipboard;
using QuickClip.Models;
using QuickClip.Native;
using QuickClip.Views;

namespace QuickClip.Services;

/// <summary>
/// 收集栈服务（批量顺次粘贴）：
/// 开启后，用户多次复制的内容自动压入先进先出（FIFO）队列；
/// 随后在目标程序中按 Ctrl+V 依次出栈粘贴，直到栈清空自动退出。
/// </summary>
public sealed class StackPasteService : IDisposable
{
    private readonly PasteService _pasteService;
    private readonly ToastService? _toastService;
    private readonly SettingsService? _settings;
    private readonly ClipboardPipeline? _pipeline;
    private readonly List<ClipboardItem> _items = new();
    private readonly object _lock = new();
    private StackHudWindow? _hud;
    private volatile bool _isActive;
    private volatile bool _lastPasteInFlight;
    private volatile bool _shouldSuppressPostStackPaste;

    /// <summary>守卫启用时的剪贴板序列号：内容被外部替换（序列号变化）即自动解除守卫。</summary>
    private uint _suppressArmedSequence;

    /// <summary>守卫进入「清空重试」阶段的时间戳（TickCount64）：兜底超时从此刻起算。</summary>
    private long _suppressArmedTicks;

    /// <summary>
    /// 清空重试阶段守卫的最长保留时间；超过即放行，避免 Ctrl+V 永久失效。
    /// 从粘贴任务完成、序列号记下之后起算，只需覆盖 3 次清空重试（约 1.5s）；
    /// 在那之前由 LastPasteInFlight 吞键，不受此超时影响。
    /// </summary>
    private const long SuppressStaleMilliseconds = 5000;

    private int _session;
    private int _suppressPush;
    private Window? _panelWindow;

    public bool IsActive => _isActive;

    /// <summary>最后一条已出栈、目标窗口尚未读完剪贴板。</summary>
    public bool LastPasteInFlight => _lastPasteInFlight;

    /// <summary>
    /// 收集栈最后一条出栈后，防重复粘贴守卫是否生效。
    /// 三重解除：剪贴板清空完成 / 内容被外部替换（序列号变化）/ 超时兜底（清空失败时）。
    /// 守卫绝不能把后续所有程序的 Ctrl+V 永久吞掉。
    /// </summary>
    public bool ShouldSuppressPostStackPaste
    {
        get
        {
            if (!_shouldSuppressPostStackPaste)
            {
                return false;
            }

            // 剪贴板内容已不是最后一条（用户新复制 / 其他程序写入）：守卫失去意义，立即解除。
            // 注入路径的序列号在粘贴完成后才记下（0 表示未就绪），就绪前只靠 LastPasteInFlight 吞键
            if (_suppressArmedSequence != 0 && NativeClipboard.CurrentSequence != _suppressArmedSequence)
            {
                _shouldSuppressPostStackPaste = false;
                DebugLog.Log("收集栈守卫解除：剪贴板内容已被替换");
                return false;
            }

            // 清空一直失败（剪贴板被长期占用）：超时兜底放行，宁可极小概率误贴也不让 Ctrl+V 失效。
            // 时间戳为 0 表示注入还在进行（序列号未记下），那段时间由 LastPasteInFlight 吞键
            if (_suppressArmedTicks != 0 &&
                Environment.TickCount64 - _suppressArmedTicks > SuppressStaleMilliseconds)
            {
                _shouldSuppressPostStackPaste = false;
                DebugLog.Log("收集栈守卫解除：清空超时兜底");
                return false;
            }

            return true;
        }
    }

    /// <summary>重置出栈后的 Ctrl+V 拦截守卫（用户新复制内容或开启新会话时调用）。</summary>
    public void ResetPostStackSuppression()
    {
        _shouldSuppressPostStackPaste = false;
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _items.Count;
            }
        }
    }

    public event Action<bool, int>? StateChanged;

    public StackPasteService(
        PasteService pasteService,
        ToastService? toastService = null,
        SettingsService? settings = null,
        ClipboardPipeline? pipeline = null)
    {
        _pasteService = pasteService;
        _toastService = toastService;
        _settings = settings;
        _pipeline = pipeline;

        if (_settings != null)
        {
            _settings.Changed += OnSettingsChanged;
        }
    }

    /// <summary>绑定主列表面板，供 HUD 跟宽与磁吸。</summary>
    public void AttachPanel(Window panel)
    {
        _panelWindow = panel;
        panel.IsVisibleChanged += (_, _) => SyncHudToPanel();
    }

    /// <summary>主面板移动/缩放/显隐时同步 HUD（用户拖开 HUD 后只跟宽度）。</summary>
    public void SyncHudToPanel()
    {
        if (!IsActive)
        {
            return;
        }

        RunOnUi(() => _hud?.FollowPanel(_panelWindow));
    }

    private void OnSettingsChanged()
    {
        RunOnUi(() =>
        {
            if (_hud != null)
            {
                if (_settings != null)
                {
                    _hud.ApplySize(_settings.ToastSize);
                }

                _hud.FollowPanel(_panelWindow);
            }
        });
    }

    /// <summary>获取栈内当前排队的前 N 个条目文本快照（供悬停预览）。</summary>
    public List<string> GetSnapshot(int maxCount = 10)
    {
        lock (_lock)
        {
            return _items
                .Take(maxCount)
                .Select(item =>
                {
                    if (item.ContentType == ClipboardContentType.Image)
                    {
                        return "[图片]";
                    }
                    if (item.ContentType == ClipboardContentType.File)
                    {
                        return $"[文件] {item.TextContent}";
                    }
                    return item.TextContent?.Replace("\r", " ").Replace("\n", " ").Trim() ?? "（空文本）";
                })
                .ToList();
        }
    }

    /// <summary>启动收集栈模式。</summary>
    public void Start()
    {
        if (IsActive)
        {
            RunOnUi(() =>
            {
                _hud?.ResetDock();
                _hud?.Show();
                _hud?.FollowPanel(_panelWindow);
            });
            return;
        }

        Interlocked.Increment(ref _session);
        _lastPasteInFlight = false;
        _shouldSuppressPostStackPaste = false;
        _isActive = true;
        RunOnUi(() =>
        {
            if (_hud == null)
            {
                _hud = new StackHudWindow();
                if (_settings != null)
                {
                    _hud.ApplySize(_settings.ToastSize);
                }

                _hud.QueueSnapshotProvider = () => GetSnapshot(10);
                _hud.SplitLinesRequested += SplitClipboardLines;
                _hud.ClearRequested += Clear;
                _hud.ExitRequested += () => Stop();
                _hud.Closed += (s, e) =>
                {
                    _hud = null;
                    if (IsActive)
                    {
                        // 用户直接关闭 HUD（如 Alt+F4）时同步退出收集栈，避免状态与界面脱节
                        Stop();
                    }
                };
            }
            else if (_settings != null)
            {
                _hud.ApplySize(_settings.ToastSize);
            }
            _hud.ResetDock();
            _hud.Show();
            _hud.FollowPanel(_panelWindow);
            UpdateHud();
        });

        NotifyStateChanged();
        // 开启收集栈时悬浮窗本身浮现即为最直接的反馈，不额外发 Toast 避免右下角重叠遮挡
    }

    /// <summary>退出收集栈模式并清空栈。</summary>
    public void Stop(bool isAutoExit = false)
    {
        if (!IsActive)
        {
            return;
        }

        _isActive = false;
        _lastPasteInFlight = false;
        _shouldSuppressPostStackPaste = false;
        Interlocked.Increment(ref _session);
        lock (_lock)
        {
            _items.Clear();
        }

        HideHudWithoutActivating();
        ClearSystemClipboardQuietly();
        NotifyStateChanged();

        // 仅在全部粘贴完毕自动退出时轻量提示；用户主动关闭浮窗时无需多余弹窗干扰
        if (isAutoExit)
        {
            _toastService?.Show("收集栈已全部粘贴完毕", durationSeconds: 1.2);
        }
    }

    private void ClearSystemClipboardQuietly()
    {
        _ = StaTask.Run(() =>
        {
            if (NativeClipboard.TryClear())
            {
                _pasteService.MarkOwnSequence();
            }

            return true;
        });
    }

    private void HideHudWithoutActivating()
    {
        RunOnUi(() =>
        {
            if (_hud == null)
            {
                return;
            }

            _hud.ShowActivated = false;
            _hud.Hide();
        });
    }

    /// <summary>切换收集栈启用/停用状态。</summary>
    public void Toggle()
    {
        if (IsActive)
        {
            Stop();
        }
        else
        {
            Start();
        }
    }

    /// <summary>清空栈内条目（保持栈模式开启）。</summary>
    public void Clear()
    {
        _shouldSuppressPostStackPaste = false;
        lock (_lock)
        {
            _items.Clear();
        }
        UpdateHud();
        NotifyStateChanged();
        _hud?.ShowTransientFeedback("已清空收集栈", 1.0);
    }

    /// <summary>将条目压入收集栈。</summary>
    public void Push(ClipboardItem item)
    {
        if (!IsActive || item == null || Volatile.Read(ref _suppressPush) > 0)
        {
            return;
        }

        _shouldSuppressPostStackPaste = false;
        lock (_lock)
        {
            _items.Add(item);
        }

        UpdateHud();
        NotifyStateChanged();
    }

    /// <summary>将收集栈内最新多行条目或剪贴板多行文本按换行拆分成多项。</summary>
    public void SplitClipboardLines() => _ = SplitClipboardLinesAsync();

    private async Task SplitClipboardLinesAsync()
    {
        string? text = null;
        ClipboardItem? source = null;
        int targetIndex = -1;

        lock (_lock)
        {
            // 先取出，避免入库触发的 ItemAdded 把拆分行追加到原条目后面。
            targetIndex = FindSplittableIndex(_items);
            if (targetIndex >= 0)
            {
                source = _items[targetIndex];
                text = source.TextContent;
                _items.RemoveAt(targetIndex);
            }
        }

        // 2. 若栈内没有多行条目，则在 STA 线程读取系统剪贴板，避免卡住 HUD 点击线程
        if (string.IsNullOrWhiteSpace(text))
        {
            text = await StaTask.Run(NativeClipboard.TryGetText);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            RestoreSplitSource(source, targetIndex);
            _hud?.ShowTransientFeedback("无可拆分的文本内容", 1.2);
            return;
        }

        string[] lines = SplitLines(text);

        if (lines.Length <= 1)
        {
            RestoreSplitSource(source, targetIndex);
            _hud?.ShowTransientFeedback("文本仅有一行，无需拆分", 1.2);
            return;
        }

        // 入库会同步触发 ItemAdded → Push。拆分要按原位置展开，不能再追加到队尾。
        ClipboardItem[] recorded = new ClipboardItem[lines.Length];
        Interlocked.Increment(ref _suppressPush);
        try
        {
            if (_pipeline != null)
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    recorded[i] = await _pipeline.RecordTextAsync(lines[i]) ?? NewSplitLine(lines[i]);
                }
            }
            else
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    recorded[i] = NewSplitLine(lines[i]);
                }
            }
        }
        catch (Exception ex)
        {
            RestoreSplitSource(source, targetIndex);
            DebugLog.LogException("收集栈按行拆分入库失败", ex);
            _hud?.ShowTransientFeedback("拆分失败", 1.2);
            return;
        }
        finally
        {
            Interlocked.Decrement(ref _suppressPush);
        }

        lock (_lock)
        {
            int insertPos = targetIndex >= 0 ? Math.Min(targetIndex, _items.Count) : _items.Count;
            for (int i = 0; i < recorded.Length; i++)
            {
                _items.Insert(insertPos + i, recorded[i]);
            }
        }

        if (!IsActive)
        {
            Start();
        }
        else
        {
            UpdateHud();
            NotifyStateChanged();
        }

        _hud?.ShowTransientFeedback($"已按行拆分（{lines.Length} 项）", 1.2);
    }

    /// <summary>从队尾找第一条可按行拆分的非文件文本。找不到返回 -1。</summary>
    public static int FindSplittableIndex(IReadOnlyList<ClipboardItem> items)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].ContentType == ClipboardContentType.File)
            {
                continue;
            }

            string? content = items[i].TextContent;
            if (!string.IsNullOrWhiteSpace(content) && (content.Contains('\n') || content.Contains('\r')))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>按换行拆分并去掉空行与首尾空白。文件路径不走这里。</summary>
    public static string[] SplitLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        return text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => !string.IsNullOrEmpty(line))
            .ToArray();
    }

    /// <summary>拆分读不到内容时，把刚才取出的原条目放回原位。</summary>
    private void RestoreSplitSource(ClipboardItem? source, int targetIndex)
    {
        if (source == null)
        {
            return;
        }

        lock (_lock)
        {
            int insertPos = Math.Clamp(targetIndex, 0, _items.Count);
            _items.Insert(insertPos, source);
        }
    }

    private static ClipboardItem NewSplitLine(string line) => new()
    {
        ContentType = ClipboardContentType.Text,
        TextContent = line,
        CharCount = line.Length,
        CreatedAt = DateTime.Now
    };

    /// <summary>
    /// 出栈一个条目。
    /// 纯文本条目会同步回填剪贴板并返回 <see cref="CtrlVInterceptResult.PassThrough"/>，
    /// 由用户自己的物理 Ctrl+V 完成粘贴；图片 / 文件，或剪贴板被占用时退回后台注入并返回
    /// <see cref="CtrlVInterceptResult.Swallow"/>。返回 NotHandled 表示栈已空。
    /// </summary>
    public CtrlVInterceptResult PopAndPaste()
    {
        ClipboardItem? item = null;
        int remaining = 0;

        lock (_lock)
        {
            if (_items.Count > 0)
            {
                item = _items[0];
                _items.RemoveAt(0);
                remaining = _items.Count;
            }
        }

        if (item == null)
        {
            Stop();
            return CtrlVInterceptResult.NotHandled;
        }

        // 放行优先：目标窗口收到用户真实的 Ctrl+V，与普通粘贴行为一致。
        // 图片与文件要重建 DIB / HDROP，耗时不可控，仍走注入路径。
        bool passThrough = CanPassThroughPhysicalPaste(item)
            && _pasteService.TryFillTextNow(item.TextContent, item.HtmlContent, item.RtfContent);

        Task? pasteTask = null;
        if (!passThrough)
        {
            pasteTask = item.ContentType switch
            {
                ClipboardContentType.Image =>
                    _pasteService.PasteImageAsync(item.PreviewPath, stayOnForeground: true),
                ClipboardContentType.File when !string.IsNullOrEmpty(item.TextContent) =>
                    _pasteService.PasteFilesAsync(ClipboardItem.SplitFilePaths(item.TextContent), stayOnForeground: true),
                _ => _pasteService.PasteTextAsync(
                    item.TextContent, plainOnly: false, item.HtmlContent, item.RtfContent, stayOnForeground: true)
            };
        }

        if (remaining == 0)
        {
            // 立刻停用，避免延迟退出把这期间新复制的内容一并清掉；
            // 剪贴板必须等目标窗口读完再 Empty，否则最后一条 Ctrl+V 会贴成空
            int session = Volatile.Read(ref _session);
            _isActive = false;
            _lastPasteInFlight = true;
            // 注入路径此刻还没写入剪贴板，序列号要等粘贴任务完成后再取（见 FinishLastItemAsync）；
            // 在那之前 _lastPasteInFlight 已负责吞键，序列号守卫不参与
            _suppressArmedSequence = passThrough ? NativeClipboard.CurrentSequence : 0;
            _suppressArmedTicks = passThrough ? Environment.TickCount64 : 0;
            _shouldSuppressPostStackPaste = true;
            HideHudWithoutActivating();
            NotifyStateChanged();
            _ = FinishLastItemAsync(pasteTask, session);
        }
        else
        {
            UpdateHud();
            NotifyStateChanged();
        }

        return passThrough ? CtrlVInterceptResult.PassThrough : CtrlVInterceptResult.Swallow;
    }

    /// <summary>
    /// 该条目能否放行物理 Ctrl+V（只回填剪贴板，不模拟按键）。
    /// 仅纯文本：图片 / 文件需要重建剪贴板格式，耗时不可控，不能阻塞键盘钩子线程。
    /// </summary>
    public static bool CanPassThroughPhysicalPaste(ClipboardItem? item) =>
        item != null &&
        item.ContentType is ClipboardContentType.Text or ClipboardContentType.Link &&
        !string.IsNullOrEmpty(item.TextContent);

    private async Task FinishLastItemAsync(Task? pasteTask, int session)
    {
        try
        {
            if (pasteTask != null)
            {
                await pasteTask.ConfigureAwait(false);
            }

            // 注入路径要等目标读完剪贴板；放行物理按键也要留出读取时间，两者统一 250ms
            await Task.Delay(250).ConfigureAwait(false);
        }
        catch
        {
            // 粘贴失败仍清剪贴板，避免残留最后一条被再次 Ctrl+V
        }

        if (session != Volatile.Read(ref _session))
        {
            return;
        }

        _lastPasteInFlight = false;
        // 注入路径写入完成后才有序号可记；此后外部任何写入都会让序列号变化 → 守卫自动解除。
        // 兜底超时也从此刻起算，覆盖下面 3 次清空重试的耗时。
        // 序列号为 0（读不到）时不启用序列号比较，只靠超时兜底
        uint sequence = NativeClipboard.CurrentSequence;
        _suppressArmedSequence = sequence;
        _suppressArmedTicks = Environment.TickCount64;
        // 带轻量重试清空系统剪贴板（避免目标窗口短暂占用导致清空失败）
        bool cleared = false;
        for (int i = 0; i < 3; i++)
        {
            cleared = await StaTask.Run(() =>
            {
                if (NativeClipboard.TryClear())
                {
                    _pasteService.MarkOwnSequence();
                    return true;
                }
                return false;
            });

            if (cleared)
            {
                break;
            }
            await Task.Delay(100).ConfigureAwait(false);
        }

        // 剪贴板确实清空后立即解除守卫：否则接下来所有程序的 Ctrl+V 都会被静默吞掉，
        // 直到用户重新复制一次内容。清理失败时保留守卫，继续防止误贴最后一条；
        // 但守卫自带序列号变化与超时兜底（见 ShouldSuppressPostStackPaste），不会永久吞键。
        if (cleared)
        {
            _shouldSuppressPostStackPaste = false;
        }
        else
        {
            DebugLog.Log("收集栈退出：剪贴板清空失败，守卫暂留（内容被替换或超时后自动解除）");
        }
    }

    private void UpdateHud()
    {
        int count;
        string? nextPreview = null;

        lock (_lock)
        {
            count = _items.Count;
            if (_items.Count > 0)
            {
                nextPreview = _items[0].TextContent;
            }
        }

        var hud = _hud;
        hud?.UpdateState(count, nextPreview);
    }

    /// <summary>在 UI 线程执行动作；不在 UI 线程时改为异步投递，避免阻塞键盘钩子回调。</summary>
    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            action();
        }
        else if (!dispatcher.HasShutdownStarted)
        {
            dispatcher.BeginInvoke(action);
        }
    }

    private void NotifyStateChanged()
    {
        StateChanged?.Invoke(IsActive, Count);
    }

    public void Dispose()
    {
        Stop();

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            return;
        }

        try
        {
            if (dispatcher.CheckAccess())
            {
                _hud?.Close();
                _hud = null;
            }
            else if (!dispatcher.HasShutdownStarted)
            {
                dispatcher.Invoke(() =>
                {
                    _hud?.Close();
                    _hud = null;
                });
            }
        }
        catch
        {
            // 应用退出阶段忽略窗口关闭异常
        }
    }
}
