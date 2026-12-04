using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace CrystalPlayer;

/// <summary>Native child HWND used by mpv's --wid embedding mode.</summary>
public sealed class MpvVideoHost : HwndHost
{
    private IntPtr hwnd;
    private const int WS_CHILD = unchecked((int)0x40000000);
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_CLIPCHILDREN = 0x02000000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(IntPtr hwnd);

    public IntPtr VideoHwnd => hwnd;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        hwnd = CreateWindowEx(0, "static", "", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
            0, 0, (int)Math.Max(1, ActualWidth), (int)Math.Max(1, ActualHeight), hwndParent.Handle,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("无法创建 mpv 视频承载窗口。");
        return new HandleRef(this, hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) { DestroyWindow(hwnd.Handle); this.hwnd = IntPtr.Zero; }
}
