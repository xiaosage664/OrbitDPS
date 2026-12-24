using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;
using PixelPoint = System.Drawing.Point;

namespace App;

public partial class MainWindow
{
    // WPF sizes are logical units. Desktop coordinates are physical pixels, including
    // negative origins on monitors to the left of the primary display.
    sealed record CompactPreferences(double Width, double Height, int X, int Y, bool PinMine, bool Resume);
    PixelPoint? fullPosition, compactPosition;
    bool resumeCompact;
    string CompactFile => Path.Combine(local, Path.GetFileNameWithoutExtension(SettingsFile) + "-compact.json");

    [StructLayout(LayoutKind.Sequential)]
    struct WindowRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    PixelPoint? WindowPosition() =>
        handle != IntPtr.Zero && GetWindowRect(handle, out var r) ? new PixelPoint(r.Left, r.Top) : null;

    void RestorePosition(PixelPoint? saved)
    {
        if (handle == IntPtr.Zero || saved is not { } point) return;
        var area = Screen.FromPoint(point).WorkingArea;
        // Move first so the window uses the target monitor's DPI before fitting it.
        const uint moveOnly = 0x0001 | 0x0004 | 0x0010; // NOSIZE | NOZORDER | NOACTIVATE
        int x = Math.Clamp(point.X, area.Left, area.Right - 1);
        int y = Math.Clamp(point.Y, area.Top, area.Bottom - 1);
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, moveOnly);
        var scale = VisualTreeHelper.GetDpi(this);
        Width = Math.Clamp(Width, MinWidth, Math.Max(MinWidth, area.Width / scale.DpiScaleX));
        Height = Math.Clamp(Height, MinHeight, Math.Max(MinHeight, area.Height / scale.DpiScaleY));
        x = Math.Max(area.Left, Math.Min(x, area.Right - (int)Math.Ceiling(Width * scale.DpiScaleX)));
        y = Math.Max(area.Top, Math.Min(y, area.Bottom - (int)Math.Ceiling(Height * scale.DpiScaleY)));
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, moveOnly);
    }

    void LoadCompactPreferences()
    {
        try
        {
            if (!File.Exists(CompactFile)) return;
            var saved = JsonSerializer.Deserialize<CompactPreferences>(File.ReadAllText(CompactFile));
            if (saved is not { Width: >= 210 and <= 65535, Height: >= 70 and <= 65535 }) return;
            compactSize = new Size(saved.Width, saved.Height);
            compactPosition = new PixelPoint(saved.X, saved.Y);
            SetPinned(saved.PinMine);
            resumeCompact = saved.Resume;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing or damaged layout data must not prevent joining a room.
        }
    }

    void SaveCompactPreferences(bool resume)
    {
        resumeCompact = resume;
        if (WindowState == WindowState.Normal)
        {
            compactSize = new Size(Width, Height);
            compactPosition = WindowPosition();
        }
        if (compactSize is not { } size || compactPosition is not { } point) return;
        var data = new CompactPreferences(size.Width, size.Height, point.X, point.Y, pinMine, resume);
        string temp = CompactFile + "." + Environment.ProcessId + ".tmp";
        try
        {
            Directory.CreateDirectory(local);
            File.WriteAllText(temp, JsonSerializer.Serialize(data));
            File.Move(temp, CompactFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "无法保存精简窗口设置，请检查本机目录写入权限。";
        }
    }
}
