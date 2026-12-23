using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Alexish.Archive;

internal static class ArchiveIcons
{
    public static Icon ApplicationIcon() => Load("app.ico");

    public static void RefreshTrayIcon(NotifyIcon target, ref (bool DarkBackground, int Size)? previous)
    {
        var current = (DarkBackground: IsDarkTaskbar(), Size: TraySize());
        if (previous == current) return;
        var old = target.Icon;
        target.Icon = Load(current.DarkBackground ? "tray-dark.ico" : "tray-light.ico", current.Size);
        previous = current;
        old?.Dispose();
    }

    private static bool IsDarkTaskbar()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0) is 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return true;
        }
    }

    private static int TraySize()
    {
        var taskbar = FindWindow("Shell_TrayWnd", null);
        var dpi = taskbar == IntPtr.Zero ? 0 : GetDpiForWindow(taskbar);
        return dpi == 0 ? SystemInformation.SmallIconSize.Width : GetSystemMetricsForDpi(49, dpi); // SM_CXSMICON
    }

    public static string TrayText(string status,string language="ru") => "Alexish AI · " + (status switch
    {
        "red" => NativeText.Get(language,"Запись требует проверки","Recording needs attention"),
        "yellow" => NativeText.Get(language,"Есть вопросы","Attention needed"),
        _ => NativeText.Get(language,"Всё сохранено","All data saved")
    });

    private static Icon Load(string name, int? size = null)
    {
        using var source = typeof(ArchiveIcons).Assembly.GetManifestResourceStream("Alexish.Archive.Icons." + name)
            ?? throw new InvalidOperationException("Ресурс значка архива отсутствует.");
        return size is int pixels ? new Icon(source, pixels, pixels) : new Icon(source);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
