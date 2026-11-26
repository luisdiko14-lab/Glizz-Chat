using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;

namespace GlizzChat.Desktop;

public sealed class MainForm : Form
{
    private readonly bool _rememberDevice;
    private readonly string _profileDirectory;
    private readonly WebView2 _browser = new();
    private Process? _localServer;
    private bool _closing;

    public MainForm(bool rememberDevice)
    {
        _rememberDevice = rememberDevice;
        _profileDirectory = rememberDevice
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlizzChat", "WebView2")
            : Path.Combine(Path.GetTempPath(), "GlizzChat-Private-" + Guid.NewGuid().ToString("N"));

        Text = "Glizz Chat";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1040, 680);
        Size = new Size(1480, 940);
        BackColor = Color.FromArgb(12, 13, 24);
        Icon = LoadApplicationIcon();

        _browser.Dock = DockStyle.Fill;
        _browser.DefaultBackgroundColor = Color.FromArgb(12, 13, 24);
        Controls.Add(_browser);
        Shown += async (_, _) => await InitializeBrowserAsync();
        FormClosing += (_, _) => _closing = true;
        FormClosed += (_, _) =>
        {
            CleanupLocalServer();
            CleanupTemporaryProfile();
        };
    }

    private static Icon LoadApplicationIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "glizz-chat.ico");
        if (File.Exists(iconPath))
        {
            try { return new Icon(iconPath); }
            catch (ArgumentException) { }
        }
        return SystemIcons.Application;
    }

    private async Task InitializeBrowserAsync()
    {
        try
        {
            Directory.CreateDirectory(_profileDirectory);
            StartLocalServerIfBundled();
            await EnsureLocalServerReadyAsync();
            var environment = await CoreWebView2Environment.CreateAsync(null, _profileDirectory);
            await _browser.EnsureCoreWebView2Async(environment);

            var core = _browser.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.SetVirtualHostNameToFolderMapping(
                "glizz.local",
                Path.Combine(AppContext.BaseDirectory, "wwwroot"),
                CoreWebView2HostResourceAccessKind.DenyCors);

            core.PermissionRequested += HandlePermissionRequested;
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenExternal(e.Uri);
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://glizz.local/", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    OpenExternal(e.Uri);
                }
            };

            var keepSession = _rememberDevice ? "true" : "false";
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                "window.glizzRememberSession = " + keepSession + ";");
            core.Navigate("https://glizz.local/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Glizz Chat could not start its Edge WebView2 window.\n\n" + ex.Message +
                "\n\nRun Setup.exe to install the WebView2 Runtime, then restart Glizz Chat.",
                "Glizz Chat startup error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
    }

    private void HandlePermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (e.PermissionKind is not (CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera))
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.Handled = true;
            return;
        }

        var device = e.PermissionKind == CoreWebView2PermissionKind.Microphone ? "microphone" : "camera";
        var answer = MessageBox.Show(
            "Allow Glizz Chat to use your " + device + "?\n\nThis permission is only used when you start a voice or video call.",
            "Glizz Chat · Device permission",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        e.State = answer == DialogResult.Yes
            ? CoreWebView2PermissionState.Allow
            : CoreWebView2PermissionState.Deny;
        e.Handled = true;
    }

    private async Task EnsureLocalServerReadyAsync()
    {
        var serverPath = Path.Combine(AppContext.BaseDirectory, "server", "GlizzChat.Server.exe");
        if (!File.Exists(serverPath)) return;

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                using var response = await client.GetAsync("http://127.0.0.1:5080/health");
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            await Task.Delay(250);
        }
        throw new InvalidOperationException("The bundled Glizz Chat server did not become ready on http://127.0.0.1:5080.");
    }

    private void StartLocalServerIfBundled()
    {
        var serverPath = Path.Combine(AppContext.BaseDirectory, "server", "GlizzChat.Server.exe");
        if (!File.Exists(serverPath)) return;

        try
        {
            if (Process.GetProcessesByName("GlizzChat.Server").Length > 0) return;
            var dataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GlizzChat", "ServerData");
            Directory.CreateDirectory(dataPath);
            _localServer = Process.Start(new ProcessStartInfo
            {
                FileName = serverPath,
                Arguments = "--urls http://127.0.0.1:5080",
                WorkingDirectory = Path.GetDirectoryName(serverPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                Environment = { ["GLIZZ_DATA_PATH"] = dataPath, ["ASPNETCORE_ENVIRONMENT"] = "Production" }
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Local Glizz server could not be started: " + ex.Message);
        }
    }

    private static void OpenExternal(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("https" or "http")) return;
        try { Process.Start(new ProcessStartInfo(parsed.ToString()) { UseShellExecute = true }); }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
    }

    private void CleanupLocalServer()
    {
        if (_localServer is null) return;
        try
        {
            if (!_localServer.HasExited)
            {
                _localServer.Kill(entireProcessTree: true);
                _localServer.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception ex) { Debug.WriteLine(ex.Message); }
        catch (System.TimeoutException) { }
        finally
        {
            _localServer.Dispose();
            _localServer = null;
        }
    }

    private void CleanupTemporaryProfile()
    {
        if (_rememberDevice || _closing is false) return;
        try
        {
            _browser.Dispose();
            if (Directory.Exists(_profileDirectory))
                Directory.Delete(_profileDirectory, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}