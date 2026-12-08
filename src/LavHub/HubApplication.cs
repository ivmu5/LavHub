using System.Diagnostics;
using System.Net.Http;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windows.Input;
using Laveyana.Maui.UI.Windows.Windowing;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.UI.Windowing;
using NativeWindow = Microsoft.UI.Xaml.Window;

namespace LavHub;

public sealed class HubApplication : Application
{
    private readonly UiThemeManager themes;
    private readonly UiScopeFactory scopes;
    private bool created;

    public HubApplication(UiThemeManager themes, UiScopeFactory scopes)
    {
        this.themes = themes;
        this.scopes = scopes;
        themes.Attach(this);
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        // Keep a handle to the named object for the lifetime of the installer.
        // No thread-affine mutex ownership is needed for this existence guard.
        var guard = new Mutex(false, @"Local\Laveyana.LavHub.Prototype", out bool first);
        if (!first || created)
        {
            guard.Dispose();
            return new Window(new ContentPage { Content = Ui.Card(Ui.Text("LavHub уже запущен.")) })
            { Title = "LavHub", Width = 420, Height = 220 };
        }
        created = true;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        UiScope? application = null;
        try
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LavHub/0.1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Laveyana", "LavHub", "Applications");
            var page = new HubPage(new Installer(http, root));
            var window = new Window(page)
            {
                Title = "LavHub", Width = 800, Height = 620, MinimumWidth = 480, MinimumHeight = 440
            };
            var scope = application = scopes.CreateApplication();
            page.Attach(window, scope);
            UiWindowsChrome? chrome = null;
            UiWindowsInputAdapter? input = null;
            AppWindow? appWindow = null;
            void ThemeChanged(object? sender, EventArgs e) => chrome?.ApplyTheme(themes.Current);
            void Closing(AppWindow sender, AppWindowClosingEventArgs e) => e.Cancel = !page.RequestClose();
            window.Created += (_, _) =>
            {
                if (window.Handler?.PlatformView is not NativeWindow native) return;
                appWindow = native.AppWindow;
                appWindow.Closing += Closing;
                page.CloseReady = () => CloseWindow(window);
                try
                {
                    var theme = themes.Current;
                    chrome = UiWindowsChrome.Attach(window, new UiChromeOptions
                    {
                        Title = "LavHub", CaptionOpacity = 255, InputRouter = page.Input,
                        Background = theme[UiColorRole.Background], Surface = theme[UiColorRole.Card],
                        Text = theme[UiColorRole.Text], Accent = theme[UiColorRole.Accent],
                        Border = theme[UiColorRole.Border], ToolbarOpacity = theme.IsAmoled ? (byte)0 : (byte)230
                    });
                    if (chrome is not null)
                    {
                        page.Padding = new Thickness(0, chrome.ContentInset, 0, 0);
                        themes.ThemeChanged += ThemeChanged;
                    }
                    input = UiWindowsInputAdapter.Attach(window, page.Input);
                }
                catch (Exception ex) { page.Notify("Ошибка окна", ex.Message); }
            };
            window.Destroying += async (_, _) =>
            {
                if (appWindow is not null) appWindow.Closing -= Closing;
                themes.ThemeChanged -= ThemeChanged;
                try
                {
                    try { input?.Dispose(); }
                    finally
                    {
                        try { chrome?.Dispose(); }
                        finally { await page.StopAsync(); }
                    }
                }
                catch (Exception failure) { Debug.WriteLine(failure); }
                finally
                {
                    try { await scope.DisposeAsync(); }
                    catch (Exception failure) { Debug.WriteLine(failure); }
                    finally { http.Dispose(); guard.Dispose(); created = false; }
                }
            };
            return window;
        }
        catch
        {
            application?.RequestStop();
            http.Dispose();
            guard.Dispose();
            created = false;
            throw;
        }
    }
}
