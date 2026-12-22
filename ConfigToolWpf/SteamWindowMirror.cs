using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Point = System.Windows.Point;

namespace SteamMhConfigTool;

public enum SteamView { Any, Library, Friends, Chat, Settings }

public sealed record SteamWindowInfo(IntPtr Handle, string Title, bool Minimized)
{
    // Use only the public window title. Never choose an arbitrary conversation
    // just because its window isn't the main client.
    internal SteamView View
    {
        get
        {
            string title = Title.Trim().ToLowerInvariant();
            if (title == "steam") return SteamView.Library;
            if (title is "好友" or "friends" or "好友与聊天" or "好友與聊天" or "friends & chat" ||
                title.Contains("好友列表") || title.Contains("好友名單") || title.Contains("friends list"))
                return SteamView.Friends;
            if (title is "设置" or "設定" or "settings" or "steam settings" or "steam 设置" or "steam 設定"
                    or "steam - settings" or "steam - 设置" or "steam - 設定")
                return SteamView.Settings;
            if (title.Contains("聊天") || title is "chat" or "steam chat" ||
                title.StartsWith("chat - ") || title.EndsWith(" - chat"))
                return SteamView.Chat;
            return SteamView.Any;
        }
    }

    public static SteamWindowInfo? Choose(IReadOnlyList<SteamWindowInfo> windows, IntPtr previous, SteamView target)
    {
        var last = windows.FirstOrDefault(w => w.Handle == previous);
        if (target == SteamView.Any)
            return last ?? windows.FirstOrDefault(w => w.View == SteamView.Library) ?? windows.FirstOrDefault();

        if (last?.View == target && !last.Minimized) return last;
        var matches = windows.Where(w => w.View == target).ToList();
        if (target == SteamView.Chat && matches.Count > 1)
            return last?.View == target ? last : null;
        return matches.FirstOrDefault(w => !w.Minimized) ?? matches.FirstOrDefault();
    }
}

// DWM composites the selected window into our own top-level window. It does not
// forward input, activate the source, or copy its pixels into application memory.
public sealed class SteamWindowMirror : IDisposable
{
    private readonly Window _owner;
    private readonly FrameworkElement _area;
    private readonly string _steamDir;
    private IntPtr _thumbnail;
    private IntPtr _source;
    private bool _disposed;

    public SteamWindowMirror(Window owner, FrameworkElement area, string steamDir)
    {
        _owner = owner;
        _area = area;
        _steamDir = steamDir;
        _owner.Closed += OwnerClosed;
        _owner.DpiChanged += OwnerDpiChanged;
    }

    internal static DateTime? ClientStartTime(string steamDir)
    {
        if (!Path.IsPathFullyQualified(steamDir)) return null;
        string client = Path.GetFullPath(Path.Combine(steamDir, "steam.exe"));
        DateTime? started = null;
        foreach (var process in Process.GetProcessesByName("steam"))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, client, StringComparison.OrdinalIgnoreCase))
                        started = process.StartTime.ToUniversalTime();
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            }
        }
        return started;
    }

    public static List<SteamWindowInfo> ListWindows(string steamDir)
    {
        if (!Path.IsPathFullyQualified(steamDir) || !Directory.Exists(steamDir)) return [];
        var candidates = new HashSet<int>();
        foreach (string name in new[] { "steam", "steamwebhelper" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process) candidates.Add(process.Id);
            }
        }
        if (candidates.Count == 0) return [];

        var windows = new List<SteamWindowInfo>();
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out int id);
            if (candidates.Contains(id) && Inspect(handle, steamDir) is { } info)
                windows.Add(info);
            return true;
        }, IntPtr.Zero);
        return windows.OrderBy(w => w.Title != "Steam")
            .ThenBy(w => w.Minimized).ThenBy(w => w.Title).ThenBy(w => w.Handle.ToInt64()).ToList();
    }

    internal static List<SteamWindowInfo> ListWindowsInZOrder(string steamDir)
    {
        if (!Path.IsPathFullyQualified(steamDir) || !Directory.Exists(steamDir)) return [];
        var candidates = new HashSet<int>();
        foreach (string name in new[] { "steam", "steamwebhelper" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process) candidates.Add(process.Id);
            }
        }
        if (candidates.Count == 0) return [];

        var windows = new List<SteamWindowInfo>();
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out int id);
            if (candidates.Contains(id) && Inspect(handle, steamDir) is { } info)
                windows.Add(info);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private static SteamWindowInfo? Inspect(IntPtr handle, string steamDir)
    {
        const int exStyle = -20, toolWindow = 0x80, noActivate = 0x08000000;
        const int cloaked = 14; // DWMWA_CLOAKED
        if (!IsWindowVisible(handle) || (GetWindowLong(handle, exStyle) & (toolWindow | noActivate)) != 0)
            return null;
        bool minimized = IsIconic(handle);
        if (!minimized && (!GetClientRect(handle, out var client) || client.Right < 180 || client.Bottom < 120 ||
            (DwmGetWindowAttribute(handle, cloaked, out int hidden, sizeof(int)) >= 0 && hidden != 0)))
            return null;

        // Re-check the owning executable even for previously listed handles.
        if (!Path.IsPathFullyQualified(steamDir) || GetWindowThreadProcessId(handle, out int pid) == 0)
            return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.MainModule?.FileName is not { } executable) return null;
            string path = Path.GetRelativePath(steamDir, executable);
            if (!path.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) &&
                !(path.StartsWith(@"bin\cef\", StringComparison.OrdinalIgnoreCase) &&
                  Path.GetFileName(path).Equals("steamwebhelper.exe", StringComparison.OrdinalIgnoreCase)))
                return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null; // Closed or inaccessible process.
        }

        var buffer = new StringBuilder(512);
        if (GetWindowText(handle, buffer, buffer.Capacity) == 0) return null;
        string title = buffer.ToString().Trim();
        if (title is "" or "SharedJSContext" or "Steam Client WebHelper" ||
            title.StartsWith("DevTools", StringComparison.OrdinalIgnoreCase)) return null;
        return new SteamWindowInfo(handle, title, minimized);
    }

    public void Show(IntPtr handle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            var window = Inspect(handle, _steamDir)
                ?? throw new InvalidOperationException("所选 Steam 窗口已关闭或不可见，请重新选择。");
            if (window.Minimized)
                throw new InvalidOperationException("所选 Steam 窗口已最小化，请还原该窗口。");

            IntPtr destination = new WindowInteropHelper(_owner).Handle;
            if (destination == IntPtr.Zero || !_area.IsVisible || _owner.WindowState == WindowState.Minimized ||
                Window.GetWindow(_area) != _owner || _area.ActualWidth < 1 || _area.ActualHeight < 1)
            {
                Unregister();
                return;
            }
            if (_source != handle)
            {
                Unregister();
                Check(DwmRegisterThumbnail(destination, handle, out var thumbnail), "无法建立 Steam 窗口镜像");
                _thumbnail = thumbnail;
                _source = handle;
            }

            Check(DwmQueryThumbnailSourceSize(_thumbnail, out var size), "无法获取 Steam 窗口尺寸");
            var properties = new ThumbnailProperties
            {
                Flags = 0x1 | 0x8, // DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE
                Destination = GetBounds(destination, size),
                Visible = 1
            };
            Check(DwmUpdateThumbnailProperties(_thumbnail, ref properties), "无法刷新 Steam 窗口镜像");
        }
        catch
        {
            Unregister();
            throw;
        }
    }

    private NativeRect GetBounds(IntPtr destination, PixelSize source)
    {
        // Convert WPF layout units to physical pixels relative to the owner's
        // client origin, including the current monitor DPI and non-client frame.
        Point start = _area.PointToScreen(new Point());
        Point end = _area.PointToScreen(new Point(_area.ActualWidth, _area.ActualHeight));
        var origin = new System.Drawing.Point();
        if (!ClientToScreen(destination, ref origin) || !GetClientRect(destination, out var client))
            throw new InvalidOperationException("无法定位编辑器预览区域。");
        int left = Math.Max(0, (int)Math.Ceiling(start.X) - origin.X);
        int top = Math.Max(0, (int)Math.Ceiling(start.Y) - origin.Y);
        int width = Math.Min(client.Right, (int)Math.Floor(end.X) - origin.X) - left;
        int height = Math.Min(client.Bottom, (int)Math.Floor(end.Y) - origin.Y) - top;
        if (width <= 0 || height <= 0 || source.Width <= 0 || source.Height <= 0)
            throw new InvalidOperationException("窗口或预览区域暂时没有可显示的画面。");
        double scale = Math.Min((double)width / source.Width, (double)height / source.Height);
        int w = Math.Max(1, (int)Math.Round(source.Width * scale));
        int h = Math.Max(1, (int)Math.Round(source.Height * scale));
        left += (width - w) / 2;
        top += (height - h) / 2;
        return new NativeRect { Left = left, Top = top, Right = left + w, Bottom = top + h };
    }

    private static void Check(int result, string message)
    {
        if (result < 0) throw new InvalidOperationException($"{message}，请检查窗口状态（DWM 0x{result:X8}）。");
    }

    private void Unregister()
    {
        if (_thumbnail != IntPtr.Zero) DwmUnregisterThumbnail(_thumbnail);
        _thumbnail = _source = IntPtr.Zero;
    }

    public void UpdateBounds()
    {
        if (_disposed || _thumbnail == IntPtr.Zero || _source == IntPtr.Zero) return;
        try
        {
            IntPtr destination = new WindowInteropHelper(_owner).Handle;
            if (destination == IntPtr.Zero || !_area.IsVisible || _owner.WindowState == WindowState.Minimized ||
                Window.GetWindow(_area) != _owner || _area.ActualWidth < 1 || _area.ActualHeight < 1 ||
                !IsWindowVisible(_source) || IsIconic(_source))
            {
                Unregister();
                return;
            }
            Check(DwmQueryThumbnailSourceSize(_thumbnail, out var size), "无法获取 Steam 窗口尺寸");
            var properties = new ThumbnailProperties
            {
                Flags = 0x1 | 0x8, // DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE
                Destination = GetBounds(destination, size),
                Visible = 1
            };
            Check(DwmUpdateThumbnailProperties(_thumbnail, ref properties), "无法刷新 Steam 窗口镜像");
        }
        catch
        {
            Unregister();
        }
    }

    private void OwnerDpiChanged(object sender, System.Windows.DpiChangedEventArgs e) => UpdateBounds();

    private void OwnerClosed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Closed -= OwnerClosed;
        _owner.DpiChanged -= OwnerDpiChanged;
        Unregister();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelSize { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public NativeRect Destination, Source;
        public byte Opacity;
        public int Visible, SourceClientOnly;
    }

    private delegate bool EnumWindow(IntPtr handle, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr handle, int index);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr handle, out int processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr handle, StringBuilder title, int count);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr handle, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr handle, ref System.Drawing.Point point);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out PixelSize size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailProperties properties);
}
