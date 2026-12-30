using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class F5VoiceTyping : NativeWindow, IDisposable
{
    private const int HotkeyId = 5;
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "F5VoiceTyping";
    private const string StopEvent = @"Local\F5VoiceTyping.Stop";
    private const string InputAppId = "MicrosoftWindows.Client.CBS_cw5n1h2txyewy!InputApp";
    private const string AppIdProperty = "{9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3} 5";
    private static readonly Stopwatch sinceStart = new Stopwatch();
    private static readonly Stopwatch sinceClose = new Stopwatch();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, KeyInput[] keys, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr hwnd, string prop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GlobalGetAtomName(ushort atom, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(System.Drawing.Point p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int key, out int value, int size);
    private struct Rect { public int Left, Top, Right, Bottom; }

    // The Windows 11 InputApp frame persists when hidden. Check DWM, app ID
    // and the voice-typing frame's size in DIPs, not the UI language or position.
    private static IntPtr Panel(bool includeLauncher = false)
    {
        IntPtr w = IntPtr.Zero;
        IntPtr launcher = IntPtr.Zero;
        while ((w = FindWindowEx(IntPtr.Zero, w, "ApplicationFrameWindow", null)) != IntPtr.Zero)
        {
            int hidden;
            Rect r;
            if (!IsWindowVisible(w) || DwmGetWindowAttribute(w, 14, out hidden, 4) != 0 ||
                hidden != 0 || !GetWindowRect(w, out r)) continue;
            double scale = GetDpiForWindow(w) / 96.0;
            if (scale <= 0) continue;
            double width = (r.Right - r.Left) / scale, height = (r.Bottom - r.Top) / scale;
            bool full = Math.Abs(width - 160) <= 3 && Math.Abs(height - 102) <= 3;
            bool mini = Math.Abs(width - 104) <= 3 && Math.Abs(height - 40) <= 3;
            if (!full && !(includeLauncher && mini)) continue;
            long atom = GetProp(w, AppIdProperty).ToInt64();
            if (atom <= 0 || atom > ushort.MaxValue) continue;
            var id = new StringBuilder(256);
            if (GlobalGetAtomName((ushort)atom, id, id.Capacity) == 0 || id.ToString() != InputAppId) continue;
            if (full) return w;
            launcher = w;
        }
        return launcher;
    }

    // Focus an editable field without clicking, moving the caret in a focused
    // field, reading its value or interacting with buttons under the pointer.
    private static bool PrepareTarget()
    {
        var pt = Cursor.Position;
        var previous = GetForegroundWindow();
        var target = GetAncestor(WindowFromPoint(pt), 2);
        bool switching = false;
        try
        {
            var element = AutomationElement.FromPoint(new System.Windows.Point(pt.X, pt.Y));
            for (int i = 0; element != null && i < 5; i++)
            {
                var info = element.Current;
                var type = info.ControlType;
                if (type == ControlType.Edit || type == ControlType.Document)
                {
                    if (info.IsPassword) return false;
                    if (!info.IsEnabled || !info.IsKeyboardFocusable || info.IsOffscreen) break;
                    object pattern;
                    if (element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern)) {
                        if (((ValuePattern)pattern).Current.IsReadOnly) break;
                    } else if (type == ControlType.Document) break;
                    if (GetForegroundWindow() != previous || target == IntPtr.Zero) return false;
                    if (info.HasKeyboardFocus) return true;
                    switching = true;
                    if (target != previous && !SetForegroundWindow(target)) return false;
                    element.SetFocus();
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        if (target == GetForegroundWindow() && element.Current.HasKeyboardFocus) return true;
                        Thread.Sleep(20);
                    }
                    return false;
                }
                if (type != ControlType.Text && type != ControlType.Custom &&
                    type != ControlType.Pane && type != ControlType.Group) break;
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
        }
        catch (ElementNotAvailableException) { }
        catch (InvalidOperationException) { }
        catch (COMException) { }
        catch (UnauthorizedAccessException) { }
        return !switching && previous == GetForegroundWindow();
    }

    // x64 INPUT with KEYBDINPUT at its union offset.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct KeyInput
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public ushort key;
        [FieldOffset(12)] public uint flags;
    }

    private static KeyInput Key(Keys key, bool up)
    {
        return new KeyInput {
            type = 1, key = (ushort)key,
            flags = (up ? 2u : 0u) | (key == Keys.LWin ? 1u : 0u)
        };
    }

    private static void Send(params KeyInput[] keys)
    {
        int size = Marshal.SizeOf(typeof(KeyInput));
        uint sent = SendInput((uint)keys.Length, keys, size);
        if (sent > 0 && sent < keys.Length)
            SendInput(1, new[] { Key((Keys)keys[0].key, true) }, size);
    }

    // The Windows text service also passes Escape to the active control.
    // Give it an empty window for the dismissal and restore the original focus.
    private static void Dismiss()
    {
        var previous = GetForegroundWindow();
        using (var sink = new Form {
            ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, Width = 1, Height = 1, Opacity = 0
        })
        {
            sink.Show();
            if (GetForegroundWindow() != sink.Handle) SetForegroundWindow(sink.Handle);
            var elapsed = Stopwatch.StartNew();
            int attempts = 0;
            while (elapsed.ElapsedMilliseconds < 700 && GetForegroundWindow() == sink.Handle)
            {
                Application.DoEvents();
                if (Panel(true) == IntPtr.Zero) break;
                if (attempts < 2 && elapsed.ElapsedMilliseconds >= 40 + 300 * attempts &&
                    GetForegroundWindow() == sink.Handle)
                {
                    Send(Key(Keys.Escape, false), Key(Keys.Escape, true));
                    attempts++;
                }
                Thread.Sleep(10);
            }
            if (GetForegroundWindow() == sink.Handle && IsWindow(previous)) SetForegroundWindow(previous);
            sink.Close();
        }
    }

    private bool busy;
    private void Toggle()
    {
        // Let Windows finish a previous animation if F5 was pressed twice quickly.
        while (sinceClose.IsRunning && sinceClose.ElapsedMilliseconds < 350 && Panel() != IntPtr.Zero)
            Thread.Sleep(20);
        while (sinceStart.IsRunning && sinceStart.ElapsedMilliseconds < 850 && Panel() == IntPtr.Zero)
            Thread.Sleep(20);
        if (Panel(sinceStart.IsRunning) != IntPtr.Zero)
        {
            Dismiss();
            sinceStart.Reset();
            sinceClose.Restart();
            return;
        }
        if (!PrepareTarget()) return;
        Send(Key(Keys.LWin, false), Key(Keys.H, false), Key(Keys.H, true), Key(Keys.LWin, true));
        sinceClose.Reset();
        sinceStart.Restart();
    }

    private F5VoiceTyping()
    {
        CreateHandle(new CreateParams { Parent = new IntPtr(-3), Caption = "F5VoiceTyping" });
        if (!RegisterHotKey(Handle, HotkeyId, MOD_NOREPEAT, (uint)Keys.F5))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WM_HOTKEY && message.WParam.ToInt32() == HotkeyId)
        {
            if (busy) return;
            busy = true;
            try { Toggle(); }
            finally { busy = false; }
        }
        else
            base.WndProc(ref message);
    }

    public void Dispose()
    {
        UnregisterHotKey(Handle, HotkeyId);
        DestroyHandle();
    }

    private static void SetStartup(bool enable)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunPath))
        {
            string command = "\"" + Application.ExecutablePath + "\"";
            if (enable) key.SetValue(Name, command);
            else if (command.Equals(key.GetValue(Name))) key.DeleteValue(Name, false);
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--disable")
        {
            SetStartup(false);
            EventWaitHandle stop;
            if (EventWaitHandle.TryOpenExisting(StopEvent, out stop)) using (stop) stop.Set();
            return 0;
        }
        if (args.Length == 1 && args[0] == "--enable") SetStartup(true);
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        bool created;
        using (var instance = new Mutex(true, @"Local\F5VoiceTyping", out created))
        {
            if (!created) return 0;
            try
            {
                using (var stop = new EventWaitHandle(false, EventResetMode.AutoReset, StopEvent))
                using (var window = new F5VoiceTyping())
                {
                    var listener = ThreadPool.RegisterWaitForSingleObject(stop,
                        delegate { Application.Exit(); }, null, Timeout.Infinite, true);
                    Application.Run();
                    listener.Unregister(null);
                }
            }
            catch (Win32Exception e) { return e.NativeErrorCode; }
        }
        return 0;
    }
}
