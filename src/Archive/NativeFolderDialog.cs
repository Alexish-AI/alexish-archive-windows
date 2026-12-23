using System.Runtime.InteropServices;

namespace Alexish.Archive;

// Native folder chooser shared by the tray/settings endpoint and the setup
// wizard. It owns a single foreground dialog at a time, starts it with the
// foreground window as owner and returns activation to that window on close.
// No topmost flag is used.
internal static class NativeFolderDialog
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);
    private sealed class WindowOwner(IntPtr handle):IWin32Window
    {
        public IntPtr Handle{get;}=handle;
    }
    private static readonly object gate=new();
    private static bool active;
    private static string? activePurpose;
    private static bool TryEnter(string purpose)
    {
        lock(gate)
        {
            if(active)return false;
            active=true;activePurpose=purpose;return true;
        }
    }
    private static void Exit()
    {
        lock(gate){active=false;activePurpose=null;}
    }
    private static FolderBrowserDialog Create(string title,string? initial)
    {
        var dialog=new FolderBrowserDialog
        {
            Description=title,UseDescriptionForTitle=true,ShowNewFolderButton=true
        };
        if(!string.IsNullOrWhiteSpace(initial)&&Directory.Exists(initial))dialog.InitialDirectory=initial;
        return dialog;
    }
    private static string? OnSta(string title,string? initial,IWin32Window? owner)
    {
        var foreground=GetForegroundWindow();
        var previous=foreground!=IntPtr.Zero&&IsWindow(foreground)?new WindowOwner(foreground):null;
        try
        {
            using var dialog=Create(title,initial);
            // Make the existing foreground browser/application the owner. Do
            // not pass TOPMOST; the modal loop naturally restores focus.
            if(foreground!=IntPtr.Zero&&IsWindow(foreground))SetForegroundWindow(foreground);
            var result=dialog.ShowDialog(owner??previous);
            return result==DialogResult.OK?dialog.SelectedPath:null;
        }
        finally
        {
            if(foreground!=IntPtr.Zero&&IsWindow(foreground))SetForegroundWindow(foreground);
        }
    }
    internal static string? Pick(string purpose,string title,string? initial,IWin32Window? owner=null)
    {
        if(!TryEnter(purpose))throw new InvalidOperationException("Окно выбора папки уже открыто. Заверши текущий выбор.");
        try{return OnSta(title,initial,owner);}
        finally{Exit();}
    }
    internal static Task<string?> PickAsync(string purpose,string title,string? initial)
    {
        if(!TryEnter(purpose))throw new InvalidOperationException("Окно выбора папки уже открыто. Заверши текущий выбор.");
        var result=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{result.TrySetResult(OnSta(title,initial,null));}
            catch(Exception error){result.TrySetException(error);}
            finally{Exit();}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }
    internal static bool IsOpen{get{lock(gate)return active;}}
}

// Same foreground/focus contract for the program's WinForms wizards and
// progress dialogs. Duplicate instances of one purpose are rejected instead
// of leaving two modal windows competing for input.
internal static class NativeWindowHost
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);
    private sealed class WindowOwner(IntPtr handle):IWin32Window
    {
        public IntPtr Handle{get;}=handle;
    }
    private static readonly object gate=new();
    private static readonly HashSet<string> active=new(StringComparer.Ordinal);
    internal static DialogResult Show(Form form,string purpose,IWin32Window? owner=null)
    {
        lock(gate)
        {
            if(!active.Add(purpose))throw new InvalidOperationException("Это окно уже открыто. Заверши текущее окно и повтори попытку.");
        }
        var previous=GetForegroundWindow();
        var previousOwner=previous!=IntPtr.Zero&&IsWindow(previous)?new WindowOwner(previous):null;
        try
        {
            if(previous!=IntPtr.Zero&&IsWindow(previous))SetForegroundWindow(previous);
            return form.ShowDialog(owner??previousOwner);
        }
        finally
        {
            if(previous!=IntPtr.Zero&&IsWindow(previous))SetForegroundWindow(previous);
            lock(gate)active.Remove(purpose);
        }
    }
}
