using System.Runtime.InteropServices;
using QuickClip.Services;

namespace QuickClip.Native;

/// <summary>QuickClip 所需的 Win32 原生互操作定义。</summary>
internal static class NativeMethods
{
    public const int WH_KEYBOARD_LL = 13;
    public const int WM_ACTIVATE = 0x0006;
    public const int WA_INACTIVE = 0;
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;
    public const int WM_CLIPBOARDUPDATE = 0x031D;
    public const uint WM_HOTKEY = 0x0312;

    public const int VK_LBUTTON = 0x01;
    public const int VK_V = 0x56;
    public const int VK_SHIFT = 0x10;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_ESCAPE = 0x1B;

    /// <summary>RegisterHotKey 修饰键标志。</summary>
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    /// <summary>低级钩子事件中的 LLKHF_INJECTED 标志（SendInput 注入的按键）。</summary>
    public const uint LLKHF_INJECTED = 0x00000010;

    /// <summary>自身 SendInput 打在 dwExtraInfo 上的标记，用来和 RustDesk 等远程注入区分。</summary>
    public static readonly IntPtr InjectExtraInfo = new(0x51434C50);

    public const uint KEYEVENTF_KEYUP = 0x0002;

    public const uint INPUT_KEYBOARD = 1;

    /// <summary>SetWindowPos 的 z-order 目标：置顶 / 取消置顶。</summary>
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    /// <summary>SetWindowPos 标志：不移动、不改变大小、不激活、显示窗口。</summary>
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOOWNERZORDER = 0x0200;
    public const uint SWP_NOSENDCHANGING = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    public static void SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong)
    {
        if (IntPtr.Size == 8)
        {
            SetWindowLongPtr64(hWnd, nIndex, new IntPtr(dwNewLong));
        }
        else
        {
            SetWindowLong32(hWnd, nIndex, dwNewLong);
        }
    }

    /// <summary>小图标推荐宽度（托盘图标槽，含 DPI）。</summary>
    public const int SM_CXSMICON = 49;

    // ---------- 剪贴板格式 ----------

    /// <summary>ANSI 文本格式。</summary>
    public const uint CF_TEXT = 1;

    /// <summary>设备无关位图（BITMAPINFOHEADER + 像素数据）。</summary>
    public const uint CF_DIB = 8;

    /// <summary>Unicode 文本格式。</summary>
    public const uint CF_UNICODETEXT = 13;

    /// <summary>文件拖放列表（DROPFILES 结构 + 路径）。</summary>
    public const uint CF_HDROP = 15;

    /// <summary>BITMAPV5HEADER 版设备无关位图。</summary>
    public const uint CF_DIBV5 = 17;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint RegisterClipboardFormat(string lpszFormat);

    /// <summary>
    /// 剪贴板序列号：每次剪贴板内容变更都会递增。
    /// 用它判断「这次捕获到的内容是不是我们自己刚写进去的」，比时间窗抑制可靠得多
    /// （时间窗会把用户在 2.5 秒内的真实复制一起丢掉）。
    /// </summary>
    [DllImport("user32.dll")]
    public static extern uint GetClipboardSequenceNumber();

    /// <summary>当前打开剪贴板的窗口句柄（无人打开时为 0）。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetOpenClipboardWindow();

    /// <summary>当前剪贴板属主窗口句柄（EmptyClipboard 后为 0）。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetClipboardOwner();

    /// <summary>窗口所属线程是否已停止处理消息（卡死判定，纯查询、不发消息、不阻塞）。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsHungAppWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern UIntPtr GlobalSize(IntPtr hMem);

    /// <summary>系统 ANSI 代码页（用于 CF_TEXT 编码）。</summary>
    [DllImport("kernel32.dll")]
    public static extern uint GetACP();

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    /// <summary>BITMAPV5HEADER（124 字节）：写剪贴板 CF_DIBV5 用，兼容聊天软件优先读取 DIBV5 的场景。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPV5HEADER
    {
        public uint bV5Size;
        public int bV5Width;
        public int bV5Height;
        public ushort bV5Planes;
        public ushort bV5BitCount;
        public uint bV5Compression;
        public uint bV5SizeImage;
        public int bV5XPelsPerMeter;
        public int bV5YPelsPerMeter;
        public uint bV5ClrUsed;
        public uint bV5ClrImportant;
        public uint bV5RedMask;
        public uint bV5GreenMask;
        public uint bV5BlueMask;
        public uint bV5AlphaMask;
        public uint bV5CSType;
        public int bV5Endpoints0;
        public int bV5Endpoints1;
        public int bV5Endpoints2;
        public int bV5Endpoints3;
        public int bV5Endpoints4;
        public int bV5Endpoints5;
        public int bV5Endpoints6;
        public int bV5Endpoints7;
        public int bV5Endpoints8;
        public uint bV5GammaRed;
        public uint bV5GammaGreen;
        public uint bV5GammaBlue;
        public uint bV5Intent;
        public uint bV5ProfileData;
        public uint bV5ProfileSize;
        public uint bV5Reserved;
    }

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    /// <summary>查询窗口所属显示器的有效 DPI（Win10 1607+），冷启动窗口尚未接入 PresentationSource 时用它取真实缩放。</summary>
    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>查询系统 DPI（Win10 1607+），无窗口句柄时的兜底。</summary>
    [DllImport("user32.dll")]
    public static extern uint GetDpiForSystem();

    public const double DefaultDpi = 96.0;

    /// <summary>低级键盘钩子回调委托。</summary>
    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    /// <summary>前台窗口变化。置顶面板点任务栏切到另一个程序时不会失焦，只能靠这条事件改粘贴目标。</summary>
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;

    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    public delegate void WinEventProc(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventProc lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;

        [FieldOffset(0)]
        public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindowApi(IntPtr hWnd, int nCmdShow);

    /// <summary>
    /// 热键唤起时进程往往没有“最近一次真实输入”，SetForegroundWindow 会被前台锁拒绝。
    /// 先把前台线程输入队列附到本线程，再置前；失败则返回 false，由调用方临时 TOPMOST。
    /// </summary>
    public static bool ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        IntPtr foreground = GetForegroundWindow();
        if (foreground == hwnd)
        {
            return true;
        }

        // 只有最小化才还原。对已经处于显示状态（含最大化）的窗口再调用 ShowWindow，
        // 外部应用（如浏览器）会重置窗口尺寸。对可见窗口仅做前台激活提升 Z 序，不更改其显示状态。
        if (IsIconic(hwnd))
        {
            ShowWindowApi(hwnd, SW_RESTORE);
        }

        BringWindowToTop(hwnd);
        AllowSetForegroundWindow(ASFW_ANY);

        uint targetThread = GetWindowThreadProcessId(hwnd, out _);
        uint fgThread = foreground == IntPtr.Zero
            ? 0
            : GetWindowThreadProcessId(foreground, out _);
        uint thisThread = GetCurrentThreadId();

        bool attachedFg = false;
        bool attachedTarget = false;
        if (fgThread != 0 && fgThread != thisThread)
        {
            attachedFg = AttachThreadInput(fgThread, thisThread, true);
        }

        if (targetThread != 0 && targetThread != thisThread && targetThread != fgThread)
        {
            attachedTarget = AttachThreadInput(targetThread, thisThread, true);
        }

        bool ok = SetForegroundWindow(hwnd);
        BringWindowToTop(hwnd);
        if (attachedTarget)
        {
            AttachThreadInput(targetThread, thisThread, false);
        }

        if (attachedFg)
        {
            AttachThreadInput(fgThread, thisThread, false);
        }

        return ok || GetForegroundWindow() == hwnd;
    }

    public const uint GW_HWNDNEXT = 2;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int pt_x;
        public int pt_y;
    }

    public const int WM_QUERYENDSESSION = 0x0011;
    public const uint WM_QUIT = 0x0012;
    public const int WM_ENDSESSION = 0x0016;

    [DllImport("user32.dll")]
    public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    public static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    public static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    /// <summary>指定虚拟键当前是否处于按下状态。</summary>
    public static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// 模拟一次 Ctrl+V 击键；若 Ctrl/Shift/Alt/Win 正被物理按住（如热键触发时），
    /// 先合成释放这些修饰键，避免目标程序把粘贴识别成 Shift+Ctrl+V 等其他组合，
    /// 并在粘贴完成后重新按下它们——否则系统会认为修饰键已弹起，
    /// 与物理键盘状态不一致（用户继续按住 Ctrl 打字时行为异常，钩子里的修饰键快照也是错的）。
    /// 重新按下的事件带自身标记，钩子会跳过，不会形成回环。
    /// </summary>
    public static void SendCtrlV()
    {
        var released = new List<int>(4);
        if (IsKeyDown(VK_CONTROL)) released.Add(VK_CONTROL);
        if (IsKeyDown(VK_SHIFT)) released.Add(VK_SHIFT);
        if (IsKeyDown(VK_MENU)) released.Add(VK_MENU);
        if (IsKeyDown(VK_LWIN)) released.Add(VK_LWIN);
        if (IsKeyDown(VK_RWIN)) released.Add(VK_RWIN);

        var inputs = new INPUT[released.Count * 2 + 4];
        int i = 0;
        foreach (int vk in released)
        {
            inputs[i++] = KeyInput(vk, KEYEVENTF_KEYUP);
        }

        inputs[i++] = KeyInput(VK_CONTROL, 0);
        inputs[i++] = KeyInput(VK_V, 0);
        inputs[i++] = KeyInput(VK_V, KEYEVENTF_KEYUP);
        inputs[i++] = KeyInput(VK_CONTROL, KEYEVENTF_KEYUP);

        // 恢复物理上仍按住的修饰键
        foreach (int vk in released)
        {
            inputs[i++] = KeyInput(vk, 0);
        }

        uint sent = SendInput((uint)i, inputs, Marshal.SizeOf<INPUT>());
        if (sent != i)
        {
            Services.DebugLog.Log($"SendCtrlV 注入失败: sent={sent}/{i} LastError={Marshal.GetLastWin32Error()}");
        }
    }

    /// <summary>
    /// 注入完整的 Win 键按下/弹起：用于“单独按 Win”时重放，恢复系统打开开始菜单的行为
    /// （钩子为抑制误弹开始菜单吞掉了物理 Win 按下，需在此补发一次）。
    /// </summary>
    public static void TapWinKey()
    {
        SendInputs(new[]
        {
            KeyInput(VK_LWIN, 0),
            KeyInput(VK_LWIN, KEYEVENTF_KEYUP)
        });
    }

    /// <summary>注入一次 Win 键弹起：平衡重放时注入的 Win 按下，避免系统键状态残留。</summary>
    public static void InjectWinKeyUp()
    {
        SendInputs(new[] { KeyInput(VK_LWIN, KEYEVENTF_KEYUP) });
    }

    /// <summary>
    /// 注入 “Win + 指定键” 的和弦按下：用于重放被吞掉的真实系统快捷键（Win+E 等），
    /// 让系统识别到完整和弦，不会把 Win 判定为单独按下而弹出开始菜单。
    /// </summary>
    public static void InjectWinChord(uint otherVk)
    {
        SendInputs(new[]
        {
            KeyInput(VK_LWIN, 0),
            KeyInput((int)otherVk, 0)
        });
    }

    /// <summary>注入一次 ESC 按下/弹起：用于关闭系统剪贴板历史窗口（SendInput 不受 UIPI 权限隔离影响）。</summary>
    public static void SendEscape()
    {
        SendInputs(new[]
        {
            KeyInput(VK_ESCAPE, 0),
            KeyInput(VK_ESCAPE, KEYEVENTF_KEYUP)
        });
    }

    /// <summary>批量注入输入事件并记录失败信息。</summary>
    private static void SendInputs(INPUT[] inputs)
    {
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
        {
            Services.DebugLog.Log($"SendInput 注入失败: sent={sent}/{inputs.Length} LastError={Marshal.GetLastWin32Error()}");
        }
    }

    public static bool IsSelfInjected(in KBDLLHOOKSTRUCT hook) =>
        (hook.flags & LLKHF_INJECTED) != 0 && hook.dwExtraInfo == InjectExtraInfo;

    private static INPUT KeyInput(int vk, uint flags)
    {
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = (ushort)vk,
                    dwFlags = flags,
                    dwExtraInfo = InjectExtraInfo
                }
            }
        };
    }

    public const int HWND_BROADCAST = 0xffff;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    public static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    public const uint GA_PARENT = 1;
    public const uint GA_ROOT = 2;
    public const uint GA_ROOTOWNER = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    /// <summary>
    /// 将任意子窗口、渲染控件或弹出浮层句柄递归规范化为其所属的应用主根窗口。
    /// 解决 Chrome/Edge/VSCode 等 Chromium 架构下 GetForegroundWindow() 得到的是 WS_CHILD 渲染窗的问题。
    /// </summary>
    public static IntPtr NormalizeToRoot(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            return IntPtr.Zero;
        }

        // 优先 GA_ROOT：沿 Parent 链（WS_CHILD）回溯至顶层窗口（如 Chrome/Edge/VSCode 渲染窗、Win32 对话框等）。
        // 关键修复：绝不能盲目优先 GA_ROOTOWNER。对于模态对话框（如系统环境变量的“新建变量”弹窗），
        // GA_ROOTOWNER 会直接跨过当前处于激活且可编辑状态的模态子弹窗，溯源到已被禁用的 Owner 宿主窗口（如被 WS_DISABLED 的父窗口或隐藏的 RunDLL 宿主），
        // 导致弹窗被 IsEligiblePasteTarget 误判为不可粘贴，或导致焦点被错误激活到被禁用的父窗口上。
        IntPtr root = GetAncestor(hwnd, GA_ROOT);
        if (root != IntPtr.Zero && IsWindow(root))
        {
            int style = GetWindowLong(root, PasteTargetFilter.GWL_STYLE);
            if ((style & PasteTargetFilter.WS_DISABLED) == 0)
            {
                return root;
            }
        }

        // 次选 GA_ROOTOWNER：仅当普通顶层窗被禁用或不存在时，尝试回溯 Owner 所有权链
        IntPtr rootOwner = GetAncestor(hwnd, GA_ROOTOWNER);
        if (rootOwner != IntPtr.Zero && IsWindow(rootOwner))
        {
            return rootOwner;
        }

        return root != IntPtr.Zero && IsWindow(root) ? root : hwnd;
    }

    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint TOKEN_QUERY = 0x0008;
    public const int ERROR_ACCESS_DENIED = 5;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll")]
    public static extern IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);

    [DllImport("advapi32.dll")]
    public static extern IntPtr GetSidSubAuthorityCount(IntPtr pSid);

    private static int _ownIntegrityLevel = -1;

    public static int GetCurrentProcessIntegrityLevel()
    {
        if (_ownIntegrityLevel != -1)
        {
            return _ownIntegrityLevel;
        }

        _ownIntegrityLevel = QueryProcessIntegrityLevel((uint)Environment.ProcessId);
        if (_ownIntegrityLevel <= 0)
        {
            _ownIntegrityLevel = 0x2000; // 默认 Medium (8192)
        }

        return _ownIntegrityLevel;
    }

    private static int QueryProcessIntegrityLevel(uint pid)
    {
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (int)pid);
        if (hProc == IntPtr.Zero)
        {
            return -1;
        }

        try
        {
            if (!OpenProcessToken(hProc, TOKEN_QUERY, out IntPtr hToken))
            {
                return -1;
            }

            try
            {
                GetTokenInformation(hToken, 25 /* TokenIntegrityLevel */, IntPtr.Zero, 0, out int len);
                if (len <= 0)
                {
                    return 0;
                }

                IntPtr buf = Marshal.AllocHGlobal(len);
                try
                {
                    if (GetTokenInformation(hToken, 25, buf, len, out len))
                    {
                        IntPtr pSid = Marshal.ReadIntPtr(buf);
                        IntPtr pCount = GetSidSubAuthorityCount(pSid);
                        int count = Marshal.ReadByte(pCount);
                        IntPtr pSubAuth = GetSidSubAuthority(pSid, (uint)(count - 1));
                        return Marshal.ReadInt32(pSubAuth);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            finally
            {
                CloseHandle(hToken);
            }
        }
        finally
        {
            CloseHandle(hProc);
        }

        return 0;
    }

    /// <summary>
    /// 检测目标进程是否具有高于当前进程的完整性级别（如目标为管理员窗口而本进程为普通权限），导致 Windows UIPI 拦截击键或前台激活。
    /// </summary>
    public static bool IsHigherIntegrityProcess(uint pid)
    {
        if (pid == 0 || pid == (uint)Environment.ProcessId)
        {
            return false;
        }

        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (int)pid);
        if (hProc == IntPtr.Zero)
        {
            return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
        }

        try
        {
            if (!OpenProcessToken(hProc, TOKEN_QUERY, out IntPtr hToken))
            {
                return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
            }

            try
            {
                GetTokenInformation(hToken, 25 /* TokenIntegrityLevel */, IntPtr.Zero, 0, out int len);
                if (len <= 0)
                {
                    return false;
                }

                IntPtr buf = Marshal.AllocHGlobal(len);
                try
                {
                    if (GetTokenInformation(hToken, 25, buf, len, out len))
                    {
                        IntPtr pSid = Marshal.ReadIntPtr(buf);
                        IntPtr pCount = GetSidSubAuthorityCount(pSid);
                        int count = Marshal.ReadByte(pCount);
                        IntPtr pSubAuth = GetSidSubAuthority(pSid, (uint)(count - 1));
                        int targetIl = Marshal.ReadInt32(pSubAuth);
                        return targetIl > GetCurrentProcessIntegrityLevel();
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            finally
            {
                CloseHandle(hToken);
            }

            return false;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    public static int GetWindowLong(IntPtr hWnd, int nIndex)
    {
        return IntPtr.Size == 8
            ? unchecked((int)(long)GetWindowLongPtr64(hWnd, nIndex))
            : GetWindowLong32(hWnd, nIndex);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AllowSetForegroundWindow(int dwProcessId);

    public const int ASFW_ANY = -1;

    public static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new System.Text.StringBuilder(256);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    public static bool IsEligiblePasteTarget(IntPtr hwnd, uint ownProcessId)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == ownProcessId)
        {
            return false;
        }

        if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            return false;
        }

        // 必须具备有效物理尺寸（排除后台 0x0 辅助窗口、系统哨兵窗与隐藏监听窗）
        if (GetWindowRect(hwnd, out RECT rect))
        {
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width < 20 || height < 20)
            {
                return false;
            }
        }

        return PasteTargetFilter.IsEligibleTarget(
            pid,
            ownProcessId,
            GetWindowClassName(hwnd),
            GetWindowLong(hwnd, PasteTargetFilter.GWL_STYLE),
            GetWindowLong(hwnd, PasteTargetFilter.GWL_EXSTYLE),
            true,
            false);
    }

    /// <summary>
    /// 从当前窗口沿 Z-order 向下找第一个可粘贴的外部顶层窗口。
    /// 置顶面板激活时 lParam 常为 0，不能把任务栏/IME 当成目标。
    /// </summary>
    public static IntPtr FindNextPasteTarget(IntPtr fromHwnd, uint ownProcessId, int maxHops = 64)
    {
        IntPtr next = GetWindow(fromHwnd, GW_HWNDNEXT);
        int hops = 0;
        while (next != IntPtr.Zero && hops++ < maxHops)
        {
            IntPtr root = NormalizeToRoot(next);
            if (IsEligiblePasteTarget(root, ownProcessId))
            {
                return root;
            }

            next = GetWindow(next, GW_HWNDNEXT);
        }

        return IntPtr.Zero;
    }
}

