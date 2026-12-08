using System.Diagnostics;
using System.Net.Http;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Dispatching;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Scheduling;
using Laveyana.Maui.UI.Windowing;
using Laveyana.Maui.UI.Windows.Input;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windows.Windowing;
using Microsoft.Extensions.DependencyInjection;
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
        var imageHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        UiScope? applicationScope = null;
        UiWorkspaceWindow? workspace = null;
        UiJobGroup? jobs = null;
        try
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LavHub/0.1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Laveyana", "LavHub", "Applications");
            var page = new HubPage(new Installer(http, root), new AppIcons(imageHttp), new AppReadme(http));
            var window = new Window(page)
            {
                Title = "LavHub", Width = 1200, Height = 720, MinimumWidth = 480, MinimumHeight = 440
            };
            var dispatcher = new MauiUiDispatcher(window.Dispatcher);
            applicationScope = scopes.CreateApplication();
            var definition = new UiWorkspaceBuilder()
                .View(UiWorkspaceSlots.Content, _ => page.Body, ownsView: false)
                .View(UiWorkspaceSlots.Navigation, _ => page.Navigation, ownsView: false)
                .View(UiWorkspaceSlots.Actions, _ => page.Details, ownsView: false)
                .Profile("compact", new UiWorkspaceMatch { MaximumWidth = 880 }, profile => profile
                    .Grid([GridLength.Auto, GridLength.Star], [GridLength.Star], spacing: 4)
                    .Place(new(UiWorkspaceSlots.Navigation))
                    .Place(new(UiWorkspaceSlots.Content, Row: 1))
                    .Place(new(UiWorkspaceSlots.Actions, Presentation: UiWorkspacePresentation.Collapsed)))
                .FiveZoneFallback("five-zone", new UiFiveZoneWorkspaceOptions
                {
                    ContentWidth = 560, MinimumRailWidth = 148, MaximumRailWidth = 260,
                    AuxiliaryWidth = 64, Gap = 8, AllowPortraitRails = true
                })
                .Build();
            workspace = new UiWorkspaceFactory(definition).AttachOwned(window, applicationScope.CreateChild(UiScopeKind.Window), dispatcher);
            var input = new UiInputRouter(dispatcher);
            var catalogJobs = jobs = workspace.Context.Services.GetRequiredService<UiJobScheduler>().CreateGroup(HubPage.CatalogWork);
            page.AttachServices(workspace.UseOverlays(input), workspace.UseNotifications(), catalogJobs,
                () => workspace.IsSectionVisible(UiWorkspaceSlots.Actions));
            UiWindowsInputAdapter? nativeInput = null;
            UiWindowsChrome? chrome = null;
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
                        Title = "LavHub", CaptionOpacity = 255, InputRouter = input,
                        Background = theme[UiColorRole.Background], Surface = theme[UiColorRole.Card],
                        Text = theme[UiColorRole.Text], Accent = theme[UiColorRole.Accent],
                        Border = theme[UiColorRole.Border], ToolbarOpacity = theme.IsAmoled ? (byte)0 : (byte)230
                    });
                    if (chrome is not null)
                    {
                        workspace.Root.Margin = new Thickness(0, chrome.ContentInset, 0, 0);
                        themes.ThemeChanged += ThemeChanged;
                    }
                }
                catch (Exception ex) { Debug.WriteLine(ex); }
                try { nativeInput = UiWindowsInputAdapter.Attach(window, input); }
                catch (Exception ex) { Debug.WriteLine(ex); }
            };
            window.Destroying += (_, _) =>
            {
                if (appWindow is not null) appWindow.Closing -= Closing;
                themes.ThemeChanged -= ThemeChanged;
                try { nativeInput?.Dispose(); }
                catch (Exception ex) { Debug.WriteLine(ex); }
                try { chrome?.Dispose(); }
                catch (Exception ex) { Debug.WriteLine(ex); }
                page.Stop(async () =>
                {
                    try { await catalogJobs.DisposeAsync(); }
                    catch (Exception ex) { Debug.WriteLine(ex); }
                    try { await workspace.DisposeAsync(); }
                    catch (Exception ex) { Debug.WriteLine(ex); }
                    finally
                    {
                        try { await applicationScope.DisposeAsync(); }
                        catch (Exception ex) { Debug.WriteLine(ex); }
                        finally { imageHttp.Dispose(); http.Dispose(); guard.Dispose(); created = false; }
                    }
                });
            };
            return window;
        }
        catch { jobs?.RequestStop(); workspace?.RequestStop(); applicationScope?.RequestStop(); imageHttp.Dispose(); http.Dispose(); guard.Dispose(); created = false; throw; }
    }
}
