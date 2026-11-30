using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using VoxStride.Contracts;

namespace VoxStride.Desktop;

/// <summary>
/// The notification-area (tray) icon with its menu and balloon, straight on Shell_NotifyIcon and a native popup menu.
/// G-02: this replaces Windows Forms' NotifyIcon/ContextMenuStrip, which loaded the whole Windows Forms stack
/// (System.Windows.Forms, its primitives, System.Drawing, GDI+) into every VoxStride process just for the tray.
/// Same behaviour: left click or Enter opens VoxStride, right click or the menu key shows the menu, clicking the
/// balloon runs <see cref="BalloonClicked"/>, and the icon comes back by itself when Explorer restarts.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 0x55; // WM_APP + n
    private const uint Id = 1;
    private readonly HwndSource _sink;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private readonly IReadOnlyList<(string? Text, Action? Click)> _menu;
    private readonly uint _taskbarCreated;
    private string _tip;
    private bool _added, _disposed;

    /// <summary>Left click / Enter on the icon.</summary>
    public event Action? Clicked;
    /// <summary>The user clicked the balloon.</summary>
    public event Action? BalloonClicked;

    /// <param name="menu">Menu items in order; an item with null text is a separator.</param>
    public TrayIcon(string iconPath, string tooltip, IReadOnlyList<(string? Text, Action? Click)> menu)
    {
        _menu = menu;
        _tip = tooltip;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        // a hidden top-level window (not message-only: those don't get Explorer's TaskbarCreated broadcast)
        _sink = new HwndSource(new HwndSourceParameters("VoxStrideTray") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000) /* WS_POPUP, never shown */, ExtendedWindowStyle = 0x80 /* WS_EX_TOOLWINDOW */ });
        _sink.AddHook(Hook);
        var size = GetSystemMetrics(49 /* SM_CXSMICON */);
        _icon = System.IO.File.Exists(iconPath) ? LoadImage(IntPtr.Zero, iconPath, 1 /* IMAGE_ICON */, size, size, 0x10 /* LR_LOADFROMFILE */) : IntPtr.Zero;
        _ownsIcon = _icon != IntPtr.Zero;
        if (_icon == IntPtr.Zero) _icon = LoadIcon(IntPtr.Zero, new IntPtr(32512) /* IDI_APPLICATION */);
        Add();
    }

    /// <summary>The tooltip text (at most 127 characters).</summary>
    public string Text
    {
        get => _tip;
        set { _tip = value; if (_added) { var d = Data(NIF_TIP | NIF_SHOWTIP); Shell_NotifyIcon(NIM_MODIFY, ref d); } }
    }

    public void ShowBalloon(string title, string text)
    {
        if (!_added) return;
        var d = Data(NIF_INFO);
        d.szInfoTitle = Clip(title, 63);
        d.szInfo = Clip(text, 255);
        d.dwInfoFlags = 1; // NIIF_INFO
        Shell_NotifyIcon(NIM_MODIFY, ref d);
    }

    private void Add()
    {
        var d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref d);
        if (!_added) { Log.Warn("ui", "tray icon could not be added yet (no taskbar); it is added when Explorer starts"); return; }
        d.uTimeoutOrVersion = 4; // NOTIFYICON_VERSION_4: keyboard and mouse arrive as NIN_SELECT / WM_CONTEXTMENU
        Shell_NotifyIcon(NIM_SETVERSION, ref d);
    }

    private NOTIFYICONDATAW Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _sink.Handle,
        uID = Id,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Clip(_tip, 127),
        szInfo = "",
        szInfoTitle = "",
    };

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            handled = true;
            switch ((int)(lParam.ToInt64() & 0xFFFF))
            {
                case 0x400: // NIN_SELECT (click)
                case 0x401: // NIN_KEYSELECT (Enter / Space)
                    Clicked?.Invoke();
                    break;
                case 0x7B: // WM_CONTEXTMENU (right click / menu key); wParam holds the anchor point
                    ShowMenu((short)(wParam.ToInt64() & 0xFFFF), (short)((wParam.ToInt64() >> 16) & 0xFFFF));
                    break;
                case 0x405: // NIN_BALLOONUSERCLICK
                    BalloonClicked?.Invoke();
                    break;
            }
        }
        else if (_taskbarCreated != 0 && msg == (int)_taskbarCreated)
        {
            Log.Info("ui", "taskbar (re)created: adding the tray icon again");
            Add();
        }
        return IntPtr.Zero;
    }

    private void ShowMenu(int x, int y)
    {
        var menu = CreatePopupMenu();
        try
        {
            for (var i = 0; i < _menu.Count; i++)
            {
                if (_menu[i].Text is { } text) AppendMenu(menu, 0 /* MF_STRING */, (nuint)(i + 1), text);
                else AppendMenu(menu, 0x800 /* MF_SEPARATOR */, 0, null);
            }
            SetForegroundWindow(_sink.Handle); // so the menu closes when the user clicks elsewhere
            var chosen = TrackPopupMenuEx(menu, 0x100 /* TPM_RETURNCMD */ | 0x80 /* TPM_NONOTIFY */ | 0x2 /* TPM_RIGHTBUTTON */ | 0x20 /* TPM_BOTTOMALIGN */, x, y, _sink.Handle, IntPtr.Zero);
            PostMessage(_sink.Handle, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0 && chosen <= _menu.Count) _menu[chosen - 1].Click?.Invoke();
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added) { var d = Data(0); Shell_NotifyIcon(NIM_DELETE, ref d); _added = false; }
        if (_ownsIcon) DestroyIcon(_icon);
        _sink.RemoveHook(Hook);
        _sink.Dispose();
    }

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")] private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadImageW", SetLastError = true)] private static extern IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint load);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr name);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")] private static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
