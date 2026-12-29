using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FModel.Mcp;

/// <summary>
/// screenshots of, and input for, the windows of this process only.
/// Needed for what WPF does not draw: the 3D viewer and the file dialogs of Windows.
/// </summary>
public static class NativeWindows
{
    public sealed record NativeWindow(IntPtr Handle, string Title, Rectangle Bounds);

    /// <summary>front to back</summary>
    public static NativeWindow[] List()
    {
        var windows = new List<NativeWindow>();
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var process);
            if (process != Environment.ProcessId || !IsWindowVisible(handle)) return true;

            var title = new StringBuilder(512);
            GetWindowText(handle, title, title.Capacity);
            if (title.Length > 0 && GetWindowRect(handle, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top)
                windows.Add(new NativeWindow(handle, title.ToString(), Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)));
            return true;
        }, IntPtr.Zero);
        return windows.ToArray();
    }

    public static NativeWindow Find(string title)
    {
        var windows = List();
        var match = string.IsNullOrEmpty(title)
            ? windows.FirstOrDefault()
            : windows.FirstOrDefault(x => x.Title.Equals(title, StringComparison.OrdinalIgnoreCase)) ??
              windows.FirstOrDefault(x => x.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new McpException($"No open window is named '{title}'. Open windows: {string.Join(", ", windows.Select(x => x.Title))}");
    }

    public static byte[] Capture(NativeWindow window, int maxSize, out double scale)
    {
        if (IsIconic(window.Handle))
        {
            ShowWindow(window.Handle, SW_RESTORE);
            Thread.Sleep(400);
            window = List().FirstOrDefault(x => x.Handle == window.Handle) ?? window;
        }

        using var bitmap = new Bitmap(window.Bounds.Width, window.Bounds.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var hdc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(window.Handle, hdc, PW_RENDERFULLCONTENT))
                    throw new McpException("Windows could not take the screenshot.");
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }
        }

        scale = Math.Min(1, (double) maxSize / Math.Max(bitmap.Width, bitmap.Height));
        using var stream = new MemoryStream();
        if (scale < 1)
        {
            using var resized = new Bitmap(bitmap, Math.Max(1, (int) (bitmap.Width * scale)), Math.Max(1, (int) (bitmap.Height * scale)));
            resized.Save(stream, ImageFormat.Png);
        }
        else
        {
            bitmap.Save(stream, ImageFormat.Png);
        }
        return stream.ToArray();
    }

    public static void Activate(NativeWindow window)
    {
        if (IsIconic(window.Handle)) ShowWindow(window.Handle, SW_RESTORE);

        for (var attempt = 0; attempt < 5 && !IsForeground(); attempt++)
        {
            if (attempt > 0) Tap(VK_MENU); // Windows only lets the process that received the last input change the active window
            SetForegroundWindow(window.Handle);
            Thread.Sleep(100);
        }

        if (!IsForeground())
            throw new McpException("Windows did not let CModel come to the front, so no input was sent. Ask the user to click on the window once.");
    }

    public static void Mouse(NativeWindow window, int x, int y, string button, int clicks, int scroll, Point? dragTo)
    {
        MoveTo(window, x, y);

        if (scroll != 0)
        {
            Send(new MOUSEINPUT { dwFlags = MOUSEEVENTF_WHEEL, mouseData = scroll * 120 });
            return;
        }

        var (down, up) = button switch
        {
            "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
        };

        if (dragTo is { } target)
        {
            Send(new MOUSEINPUT { dwFlags = down });
            try
            {
                const int steps = 20;
                for (var i = 1; i <= steps; i++)
                {
                    Thread.Sleep(15);
                    SetCursorPos(window.Bounds.X + x + (target.X - x) * i / steps, window.Bounds.Y + y + (target.Y - y) * i / steps);
                }
                Thread.Sleep(50);
            }
            finally
            {
                Send(new MOUSEINPUT { dwFlags = up });
            }
            return;
        }

        for (var i = 0; i < clicks; i++)
        {
            Send(new MOUSEINPUT { dwFlags = down });
            Thread.Sleep(30);
            Send(new MOUSEINPUT { dwFlags = up });
            Thread.Sleep(50);
        }
    }

    public static void Type(string text)
    {
        foreach (var character in text)
        {
            RequireForeground();
            Send(new KEYBDINPUT { wScan = character, dwFlags = KEYEVENTF_UNICODE });
            Send(new KEYBDINPUT { wScan = character, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP });
        }
    }

    public static void Press(ushort[] keys, int holdMilliseconds)
    {
        RequireForeground();
        var pressed = new Stack<ushort>();
        try
        {
            foreach (var key in keys)
            {
                Send(new KEYBDINPUT { wVk = key });
                pressed.Push(key);
                Thread.Sleep(20);
            }
            Thread.Sleep(holdMilliseconds);
        }
        finally
        {
            while (pressed.TryPop(out var key)) Send(new KEYBDINPUT { wVk = key, dwFlags = KEYEVENTF_KEYUP });
        }
    }

    private static void MoveTo(NativeWindow window, int x, int y)
    {
        var point = new Point(window.Bounds.X + x, window.Bounds.Y + y);
        if (!window.Bounds.Contains(point))
            throw new McpException($"{x}, {y} is outside of the window ({window.Bounds.Width}x{window.Bounds.Height}).");

        // never click on another program that happens to be on top
        GetWindowThreadProcessId(WindowFromPoint(point), out var process);
        if (process != Environment.ProcessId)
            throw new McpException("Another program covers this point, so nothing was clicked. Ask the user to move it.");

        SetCursorPos(point.X, point.Y);
        Thread.Sleep(60);
    }

    private static bool IsForeground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        return process == Environment.ProcessId;
    }

    private static void RequireForeground()
    {
        if (!IsForeground()) throw new McpException("The user switched to another program, the rest of the input was not sent.");
    }

    private static void Tap(ushort key)
    {
        Send(new KEYBDINPUT { wVk = key });
        Send(new KEYBDINPUT { wVk = key, dwFlags = KEYEVENTF_KEYUP });
    }

    private static void Send(MOUSEINPUT mouse) => Send(new INPUT { type = 0, data = new InputUnion { mi = mouse } });
    private static void Send(KEYBDINPUT keyboard) => Send(new INPUT { type = 1, data = new InputUnion { ki = keyboard } });
    private static void Send(INPUT input)
    {
        if (SendInput(1, [input], Marshal.SizeOf<INPUT>()) != 1)
            throw new McpException("Windows blocked the input, another program running as administrator may be active.");
    }

    private const uint PW_RENDERFULLCONTENT = 2;
    private const int SW_RESTORE = 9;
    private const ushort VK_MENU = 0x12;
    private const uint KEYEVENTF_KEYUP = 0x2;
    private const uint KEYEVENTF_UNICODE = 0x4;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x2;
    private const uint MOUSEEVENTF_LEFTUP = 0x4;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x8;
    private const uint MOUSEEVENTF_RIGHTUP = 0x10;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x20;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x40;
    private const uint MOUSEEVENTF_WHEEL = 0x800;

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy, mouseData;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion data;
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out RECT rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out int process);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr handle, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
