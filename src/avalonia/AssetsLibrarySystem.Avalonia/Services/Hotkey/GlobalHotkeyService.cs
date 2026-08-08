using System;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;

namespace AssetsLibrarySystem.Avalonia.Services.Hotkey;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x5A11;
    private const uint ModifierControl = 0x0002;
    private const uint ModifierAlt = 0x0001;
    private const uint ModifierNoRepeat = 0x4000;
    // 主触发键 Ctrl+.；右 Alt 通过 GetAsyncKeyState(VK_RMENU) 校验
    // （RegisterHotKey 的 MOD_ALT 不区分左右，无法直接表达“右 Alt”）
    private const uint VirtualKeyOemPeriod = 0xBE; // VK_OEM_PERIOD '.'
    private const int VirtualKeyRightAlt = 0xA5; // VK_RMENU 右 Alt
    private const int WmHotkey = 0x0312;
    private const int WmQuit = 0x0012;

    private Thread? WorkerThread { get; set; }
    private uint WorkerThreadId { get; set; }
    private bool IsDisposed { get; set; }

    public event EventHandler? HotkeyPressed;

    public void Start()
    {
        if (WorkerThread is not null)
        {
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            Log.Information("当前平台不支持全局热键，已跳过注册");
            return;
        }

        WorkerThread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Name = "AssetsLibrarySystem Hotkey",
        };

#pragma warning disable CA1416
        WorkerThread.SetApartmentState(ApartmentState.STA);
#pragma warning restore CA1416
        WorkerThread.Start();

        // 不阻塞等待线程就绪，由后台线程自行完成初始化。
        // 如果线程启动慢，热键会在就绪后自动生效。
    }

    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;

        if (WorkerThreadId != 0)
        {
            PostThreadMessage(WorkerThreadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }

        if (WorkerThread?.IsAlive == true)
        {
            if (!WorkerThread.Join(TimeSpan.FromSeconds(1)))
            {
                Log.Warning("全局热键线程未能在 1s 内退出，将随进程终止。");
            }
        }
    }

    private void RunMessageLoop()
    {
        WorkerThreadId = GetCurrentThreadId();

        // 注册组合为 Ctrl+Alt+.：纯 Ctrl+. 常被中文输入法占用（切换中英文标点），
        // 加上 Alt 后不再冲突；左右 Alt 均会触发 WM_HOTKEY，随后按右 Alt 校验过滤
        if (!RegisterHotKey(IntPtr.Zero, HotkeyId, ModifierControl | ModifierAlt | ModifierNoRepeat, VirtualKeyOemPeriod))
        {
            Log.Warning("注册全局快捷键失败(Error={ErrorCode})，快速检索窗口只保留托盘菜单入口",
                Marshal.GetLastWin32Error());
            return;
        }

        Log.Information("全局快捷键注册成功: Ctrl+右Alt+.");

        try
        {
            while (true)
            {
                var result = GetMessage(out var message, IntPtr.Zero, 0, 0);
                if (result == 0)
                {
                    break;
                }

                if (result == -1)
                {
                    Log.Warning("全局快捷键消息循环异常退出");
                    break;
                }

                if (message.message == WmHotkey && message.wParam == (IntPtr)HotkeyId)
                {
                    // 校验右 Alt 是否按下：热键完整组合为 Ctrl + 右Alt + .
                    // 仅按 Ctrl+.（无右 Alt）时不响应，避免与其他程序的无意冲突
                    if ((GetAsyncKeyState(VirtualKeyRightAlt) & 0x8000) != 0)
                    {
                        HotkeyPressed?.Invoke(this, EventArgs.Empty);
                    }
                }

                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        finally
        {
            UnregisterHotKey(IntPtr.Zero, HotkeyId);
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint idThread, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(out NativeMessage lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool TranslateMessage([In] ref NativeMessage lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr DispatchMessage([In] ref NativeMessage lpMsg);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr hWnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public NativePoint pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }
}
