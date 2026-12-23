using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Win32;

namespace Alexish.Archive;

internal sealed record InstalledBrowser(string Id, string Name, string Executable)
{
    public override string ToString() => Name;
}

internal static class ViewerBrowser
{
    private const string RegistrationKey = @"SOFTWARE\Clients\StartMenuInternet";

    public static InstalledBrowser[] Installed()
    {
        var clients = new Dictionary<string, InstalledBrowser>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var registry = RegistryKey.OpenBaseKey(hive, view);
            using var registrations = registry.OpenSubKey(RegistrationKey);
            if (registrations is null) continue;

            foreach (var id in registrations.GetSubKeyNames())
            {
                if (clients.ContainsKey(id)) continue;
                using var client = registrations.OpenSubKey(id);
                using var command = client?.OpenSubKey(@"shell\open\command");
                var executable = ExecutableFrom(command?.GetValue(null) as string);
                if (executable is null || Path.GetFileName(executable).Equals("iexplore.exe", StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = client?.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith('@'))
                    name = FileVersionInfo.GetVersionInfo(executable).ProductName;
                clients[id] = new(id, string.IsNullOrWhiteSpace(name) ? id : name, executable);
            }
        }

        return clients.Values.DistinctBy(browser => browser.Executable, StringComparer.OrdinalIgnoreCase)
            .OrderBy(browser => browser.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static string? ExecutableFrom(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(command.Trim());
        int end;
        if (expanded.StartsWith('"'))
            end = expanded.IndexOf('"', 1);
        else
        {
            end = expanded.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (end >= 0) end += 4;
        }
        if (end < 0) return null;
        var executable = expanded.StartsWith('"') ? expanded[1..end] : expanded[..end];
        if (!Path.IsPathFullyQualified(executable) || !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        return File.Exists(executable) ? Path.GetFullPath(executable) : null;
    }

    internal static string PreferenceFile(string root) => Path.Combine(root, "viewer-browser.json");

    public static string? SelectedId(string root)
    {
        try
        {
            using var lease=SettingsPersistence.CrossProcess(root);
            return JsonSerializer.Deserialize<string>(File.ReadAllText(PreferenceFile(root)));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) { return null; }
    }

    public static void Save(string root, InstalledBrowser browser)
    {
        using var lease=SettingsPersistence.CrossProcess(root);
        var path = PreferenceFile(root);
        GuardedFiles.WriteAllTextAtomic(path,JsonSerializer.Serialize(browser.Id),"сохранение выбранного браузера");
    }

    public static async Task<string?> WaitForUrl(string root, int? serviceId, CancellationToken stop = default)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(30) && !stop.IsCancellationRequested)
        {
            try
            {
                using var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "instance.json")));
                var pid = state.RootElement.GetProperty("pid").GetInt32();
                if (serviceId is null || pid == serviceId)
                {
                    var writtenOrigin = state.RootElement.GetProperty("url").GetString();
                    var url = Supervisor.ReadUrl(root);
                    if (Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme == "http" &&
                        address.Host == IPAddress.Loopback.ToString() && address.GetLeftPart(UriPartial.Authority) == writtenOrigin &&
                        address.Fragment.StartsWith("#token=", StringComparison.Ordinal))
                    {
                        using var response = await http.GetAsync(new Uri(address, "/healthz"), stop).ConfigureAwait(false);
                        if (response.IsSuccessStatusCode) return address.AbsoluteUri;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or
                HttpRequestException or OperationCanceledException or KeyNotFoundException) { }
            if (!stop.IsCancellationRequested) await Task.Delay(350, stop).ConfigureAwait(false);
        }
        return null;
    }

    // Both the launcher and the tray use this same Windows dialog and saved choice.
    // Call on an STA thread after the archive service is ready.
    public static void Open(string root, string? url)
    {
        var language=NativeText.Language(root);
        string Text(string ru,string en)=>NativeText.Get(language,ru,en);
        if (url is null)
        {
            MessageBox.Show(Text("Архив не готов к открытию. Проверь значок в трее и попробуй снова.","The archive is starting. Check the tray icon and try again."), "Alexish Archive",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        using var mutex = new Mutex(false, "Local\\AlexishArchive-" + Ids.Hash(root.ToLowerInvariant())[..20] + "-viewer");
        try
        {
            if (!mutex.WaitOne(0)) return;
        }
        catch (AbandonedMutexException) { }

        try
        {
            if (IsolatedReview.Enabled)
            {
                // Keep the review session out of personal browser profiles and extensions.
                var edge = Installed().FirstOrDefault(b => Path.GetFileName(b.Executable)
                    .Equals("msedge.exe", StringComparison.OrdinalIgnoreCase));
                if (edge is null || !TryStart(edge, url))
                    MessageBox.Show(Text("Для приёмки нужен Microsoft Edge.","Review requires Microsoft Edge."), "Alexish Archive");
                return;
            }
            var browsers = Installed();
            if (browsers.Length == 0)
            {
                MessageBox.Show(Text("Windows не сообщает ни об одном установленном браузере.","Windows did not report any installed browsers."), "Alexish Archive",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var saved = SelectedId(root);
            var browser = browsers.FirstOrDefault(b => b.Id.Equals(saved, StringComparison.OrdinalIgnoreCase));
            var needsChoice = browser is null;
            if (needsChoice)
                browser = Choose(browsers, saved is not null, language);
            if (browser is null) return;

            if (!TryStart(browser, url))
            {
                var retry = MessageBox.Show(Text("Не удалось открыть выбранный браузер. Выбрать другой?","The selected browser could not open. Choose another browser?"),
                    "Alexish Archive", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (retry == DialogResult.Yes)
                {
                    var replacement = Choose(browsers, true, language);
                    if (replacement is not null && TryStart(replacement, url))
                        Save(root, replacement);
                }
                return;
            }
            if (needsChoice) Save(root, browser);
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static bool TryStart(InstalledBrowser browser, string url)
    {
        var process = new ProcessStartInfo(browser.Executable) { UseShellExecute = false };
        if (IsolatedReview.Enabled)
        {
            process.ArgumentList.Add("--user-data-dir=" + Path.Combine(IsolatedReview.Root, "review-browser"));
            foreach (var flag in new[] { "--inprivate", "--no-first-run", "--no-default-browser-check",
                "--disable-sync", "--disable-extensions", "--disable-background-networking",
                "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1", "--proxy-server=http://127.0.0.1:0" })
                process.ArgumentList.Add(flag);
        }
        process.ArgumentList.Add(url);
        try { using var started = Process.Start(process); return true; }
        catch (Win32Exception) { return false; }
    }

    private static InstalledBrowser? Choose(InstalledBrowser[] browsers, bool previousUnavailable,string language)
    {
        string Text(string ru,string en)=>NativeText.Get(language,ru,en);
        var rtl=NativeText.IsRtl(language);
        using var icon = ArchiveIcons.ApplicationIcon();
        using var dialog = new Form
        {
            Text = Text("Браузер для архива","Archive browser"),
            Icon = icon,
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            RightToLeft = rtl ? RightToLeft.Yes : RightToLeft.No,
            RightToLeftLayout = rtl,
            ClientSize = new Size(420, 160)
        };
        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(390, 0),
            Location = new Point(15, 15),
            Text = previousUnavailable ? Text("Выбранный браузер больше недоступен. Выбери другой.","The selected browser is unavailable. Choose another browser.") :
                Text("Выбери браузер, в котором будет открываться архив.","Choose a browser to open the archive.")
        };
        var select = new ComboBox
        {
            AccessibleName = Text("Установленные браузеры","Installed browsers"),
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(15, 55),
            Width = 390
        };
        select.Items.AddRange(browsers);
        var confirm = new Button { Text = Text("Открыть архив","Open archive"), DialogResult = DialogResult.OK, Enabled = false, AutoSize = true };
        var cancel = new Button { Text = Text("Отмена","Cancel"), DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = rtl ? FlowDirection.LeftToRight : FlowDirection.RightToLeft, Height = 50, Padding = new Padding(12, 4, 12, 0) };
        buttons.Controls.AddRange([cancel, confirm]);
        select.SelectedIndexChanged += (_, _) => confirm.Enabled = select.SelectedItem is InstalledBrowser;
        dialog.Controls.AddRange([hint, select, buttons]);
        dialog.AcceptButton = confirm;
        dialog.CancelButton = cancel;
        dialog.ActiveControl = select;
            return NativeWindowHost.Show(dialog,"viewer-browser") == DialogResult.OK ? select.SelectedItem as InstalledBrowser : null;
    }
}
