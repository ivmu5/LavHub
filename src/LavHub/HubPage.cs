using System.Diagnostics;
using System.Runtime.InteropServices;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Design;
using Laveyana.Maui.UI.Dispatching;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Layout;
using Laveyana.Maui.UI.Notifications;
using Laveyana.Maui.UI.Overlays;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windowing;
using Laveyana.Maui.UI.Windows.Controls;
using Laveyana.Maui.UI.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Storage;

namespace LavHub;

internal sealed class HubPage : ContentPage
{
    internal static readonly UiKey<UiResourceGroup> CatalogWork = new("LavHub.Catalog");
    private static readonly UiJobOptions ReadWork = new(new(CatalogWork, Reads: 1), UiJobExecution.Io);
    private static readonly UiJobOptions InstallWork = new(new(CatalogWork, Reads: 1, Writes: 1), UiJobExecution.Io);

    private readonly Installer installer;
    private readonly AppEntry[] entries;
    private readonly UiVirtualList<AppEntry, CatalogRow> catalog;
    private readonly Grid layout;
    private readonly Microsoft.Maui.Controls.Switch prerelease = Ui.Switch();
    private readonly Button refresh = Ui.Button("Проверить релизы", primary: true);
    private readonly bool x64 = RuntimeInformation.OSArchitecture == Architecture.X64;
    private UiWorkspaceWindow? workspace;
    private UiOverlayHost? overlays;
    private UiNotificationHost? notifications;
    private UiJobGroup? jobs;
    private CancellationTokenSource? active;
    private Task? activeWork;
    private bool closeRequested, loaded, destroyed;

    internal Action? CloseReady { get; set; }
    internal UiInputRouter Input { get; }

    internal HubPage(Installer installer)
    {
        this.installer = installer;
        Title = "LavHub";
        Input = new(new MauiUiDispatcher(Dispatcher));
        SetDynamicResource(BackgroundColorProperty, UiThemeManager.ColorKey(UiColorRole.Background));
        entries = Installer.Catalog.Select(spec => new AppEntry(this, spec)).ToArray();
        catalog = new UiVirtualList<AppEntry, CatalogRow>(112, () => new CatalogRow(this),
            static (row, entry, _) => row.Bind(entry), static row => row.Release(), spacing: 8)
        {
            ScrollAnchorKey = static entry => entry.Spec.Repository
        };
        SortCatalog();

        var location = Ui.Button("Открыть папку приложений");
        location.Clicked += (_, _) => OpenFolder();
        var header = Ui.Stack(8, Ui.Text("Приложения", UiTextRole.PageTitle),
            Ui.SettingRow("Включать предварительные версии", prerelease));
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        refresh.Margin = new Thickness(0, 0, 8, 0);
        footer.Children.Add(refresh);
        footer.Children.Add(location);
        layout = new Grid
        {
            Padding = new Thickness(20),
            RowSpacing = 12,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
        };
        layout.Add(header);
        layout.Add(catalog, 0, 1);
        layout.Add(footer, 0, 2);

        refresh.Clicked += async (_, _) => await RefreshAsync();
        prerelease.Toggled += async (_, _) => { if (loaded) await RefreshAsync(); };
        Loaded += async (_, _) =>
        {
            if (loaded || destroyed) return;
            loaded = true;
            foreach (var entry in entries) ReadState(entry);
            UpdateControls();
            if (x64) await RefreshAsync();
            else Notify("LavHub", "Эта версия поддерживает только Windows x64.");
        };
        UpdateControls();
    }

    internal void Attach(Window window, UiScope application)
    {
        var definition = new UiWorkspaceBuilder()
            .View(UiWorkspaceSlots.Content, _ => layout, ownsView: false)
            .Fallback("Catalog", profile => profile.Place(new(UiWorkspaceSlots.Content)))
            .Build();
        workspace = new UiWorkspaceFactory(definition).AttachOwned(window, application.CreateChild(UiScopeKind.Window));
        overlays = workspace.UseOverlays(Input);
        notifications = workspace.UseNotifications(new UiNotificationStyle
        {
            SplitNotificationFlow = true,
            Dismiss = "Закрыть", Minimize = "Свернуть в значок", Expand = "Развернуть",
            ExpandDetails = "Развернуть уведомление", CollapseDetails = "Свернуть уведомление",
            ClearCompleted = "Очистить завершённые",
            StyleNativeCompactButton = UiWindowsNotificationStyle.StyleCompactButton
        });
        jobs = workspace.Context.Services.GetRequiredService<UiJobScheduler>().CreateGroup(CatalogWork);
    }

    internal bool RequestClose()
    {
        if (active is null) return true;
        closeRequested = true;
        active.Cancel();
        return false;
    }

    internal async Task StopAsync()
    {
        destroyed = true;
        CloseReady = null;
        active?.Cancel();
        try
        {
            if (activeWork is { } work) await work;
        }
        finally
        {
            try { if (jobs is not null) await jobs.DisposeAsync(); }
            finally { if (workspace is not null) await workspace.DisposeAsync(); }
        }
    }

    private bool CanInstall => x64 && active is null && !destroyed;

    private void UpdateControls()
    {
        refresh.IsEnabled = prerelease.IsEnabled = CanInstall;
        catalog.Refresh();
    }

    private void ReadState(AppEntry entry)
    {
        try
        {
            entry.Installed = installer.ReadInstallation(entry.Spec);
            entry.LocalStatus = entry.Installed is { } state ? $"Установлено: {state.Tag}" : "Не установлено через LavHub";
        }
        catch (Exception failure)
        {
            entry.Installed = null;
            entry.LocalStatus = "Ошибка локального состояния: " + failure.Message;
        }
    }

    private Task RunAsync(string title, string message, Func<UiNotification?, CancellationToken, Task<string>> action)
    {
        if (!CanInstall) return Task.CompletedTask;
        return activeWork = ExecuteAsync(title, message, action);
    }

    private async Task ExecuteAsync(string title, string message, Func<UiNotification?, CancellationToken, Task<string>> action)
    {
        using var cts = new CancellationTokenSource();
        active = cts;
        UiNotification? card = null;
        try
        {
            UpdateControls();
            notifications?.TryShowNotification(title, message, out card, running: true);
            card?.Update(message, actions: [new("Отменить", () => { if (ReferenceEquals(active, cts)) cts.Cancel(); })]);
            string completed = await action(card, cts.Token);
            Finish(UiNotificationOutcome.Succeeded, completed);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Finish(UiNotificationOutcome.Cancelled, "Операция отменена.");
        }
        catch (Exception failure)
        {
            Finish(UiNotificationOutcome.Failed, failure.Message);
        }
        finally
        {
            active = null;
            if (!destroyed)
            {
                UpdateControls();
                if (closeRequested) CloseReady?.Invoke();
            }
        }

        void Finish(UiNotificationOutcome outcome, string details)
        {
            if (destroyed) return;
            if (card is null) Notify(title, details);
            else card.Complete(title, details, null, retain: false, outcome);
        }
    }

    private async Task<T> RunJobAsync<T>(UiJobOptions options, Func<UiJobContext, ValueTask<T>> action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var job = jobs!.Submit(options, action);
        using var cancel = token.Register(job.RequestCancellation);
        var result = await job.WaitAsync();
        return result.Status switch
        {
            UiResultStatus.Succeeded => result.Value,
            UiResultStatus.Cancelled => throw new OperationCanceledException(token),
            _ => throw new InvalidOperationException(result.Error?.Message ?? "Фоновая операция не выполнена.")
        };
    }

    private Task RefreshAsync() => RunAsync("Релизы приложений", "Проверка GitHub…", async (_, token) =>
    {
        bool includePreview = prerelease.IsToggled;
        int errors = 0;
        foreach (var entry in entries)
        {
            ReadState(entry);
            entry.RemoteStatus = "Проверка…";
        }
        catalog.Refresh();
        try
        {
            foreach (var entry in entries)
            {
                try { await RefreshReleaseAsync(entry, includePreview, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception failure)
                {
                    errors++;
                    entry.RemoteStatus = "Ошибка проверки: " + failure.Message;
                }
                if (!destroyed) catalog.Refresh();
            }
        }
        finally
        {
            foreach (var entry in entries.Where(static entry => entry.RemoteStatus == "Проверка…"))
                entry.RemoteStatus = "Проверка не завершена";
        }
        return errors == 0 ? "Проверка завершена." : $"Проверка завершена с ошибками: {errors}.";
    });

    private async Task<Package?> RefreshReleaseAsync(AppEntry entry, bool includePreview, CancellationToken token)
    {
        var package = await RunJobAsync<Package?>(ReadWork,
            context => new(installer.GetPackageAsync(entry.Spec, includePreview, context.Stopping)), token);
        entry.RemoteStatus = package is { } release
            ? $"Доступно: {release.Release.Tag}{(release.Release.Prerelease ? " (предварительная)" : "")}"
            : "Подходящего релиза нет";
        return package;
    }

    private Task InstallAsync(AppEntry entry) => RunAsync(entry.Spec.Name, "Проверка доступной версии…", async (card, token) =>
    {
        entry.RemoteStatus = "Проверка…";
        if (!destroyed) catalog.Refresh();
        Package? package;
        try { package = await RefreshReleaseAsync(entry, prerelease.IsToggled, token); }
        catch
        {
            entry.RemoteStatus = "Проверка не завершена";
            throw;
        }
        if (package is null) return "Подходящего релиза в выбранном канале нет.";
        var installed = installer.ReadInstallation(entry.Spec);
        var decision = Installer.CompareVersions(installed?.Tag, package.Release.Tag);
        if (decision == InstallDecision.Current) return "Установлена последняя доступная версия.";
        if (decision == InstallDecision.NewerInstalled) return "Установленная версия новее доступной в выбранном канале.";

        string? confirmedTag = null;
        if (decision == InstallDecision.NeedsConfirmation)
        {
            if (!await ConfirmAsync("Порядок версий неизвестен",
                    $"Заменить {installed!.Tag} на {package.Release.Tag}? Предыдущие файлы сохранятся.", token))
                return "Установка отменена.";
            confirmedTag = installed.Tag;
        }

        card?.Update("Получение контрольной суммы…");
        var digest = await RunJobAsync<string?>(ReadWork,
            context => new(installer.GetExpectedDigestAsync(entry.Spec, package, context.Stopping)), token);
        if (digest is null && !await ConfirmAsync("Нет контрольной суммы",
                "Релиз не содержит SHA-256. Продолжить загрузку из официального репозитория?", token))
            return "Установка отменена.";

        var progress = new Progress<ProgressInfo>(value =>
        {
            if (destroyed || active?.Token != token || card is not { IsRunning: true, IsDismissed: false }) return;
            card.Update(value.Message, value.Percent is double percent ? Math.Clamp(percent / 100, 0, 1) * .95 : .95);
        });

        var state = await RunJobAsync<Installation>(InstallWork, context =>
        {
            EnsureApplicationStopped(entry.Spec);
            return new(installer.InstallAsync(entry.Spec, package, digest, progress, context.Stopping, confirmedTag));
        }, token);
        if (!destroyed) ReadState(entry);
        return $"{entry.Spec.Name} {state.Tag} установлен. Можно запускать.";
    });

    private async Task<bool> ConfirmAsync(string title, string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var cancel = Ui.Button("Отмена");
        var accept = Ui.Button("Продолжить", primary: true);
        var actions = new HorizontalStackLayout { Spacing = 8, Children = { cancel, accept } };
        var session = overlays!.Show(Ui.Card(Ui.Stack(8, Ui.Text(title, UiTextRole.SectionTitle), Ui.Text(message), actions)),
            new() { IsModal = true, InitialFocus = cancel });
        bool accepted = false;
        cancel.Clicked += (_, _) => session.Close();
        accept.Clicked += (_, _) => { accepted = true; session.Close(); };
        try
        {
            await session.Completion.WaitAsync(token);
            return accepted && session.CloseError is null;
        }
        finally { session.Close(); }
    }

    private static void EnsureApplicationStopped(AppSpec spec)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(spec.Executable));
        try { if (processes.Length != 0) throw new InvalidOperationException($"Закройте {spec.Name} перед установкой."); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private void Launch(AppEntry entry)
    {
        if (!CanInstall) return;
        try
        {
            var state = installer.ReadInstallation(entry.Spec) ?? throw new InvalidOperationException("Приложение не установлено.");
            var exe = installer.ResolveExecutable(entry.Spec, state);
            using var process = Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = true });
            Notify(entry.Spec.Name, "Команда запуска отправлена.");
        }
        catch (Exception failure) { Notify(entry.Spec.Name, failure.Message); }
        finally { ReadState(entry); catalog.Refresh(); }
    }

    private void ToggleFavorite(AppEntry entry)
    {
        try
        {
            bool favorite = !entry.IsFavorite;
            Preferences.Default.Set(entry.PreferenceKey, favorite);
            entry.IsFavorite = favorite;
            SortCatalog();
        }
        catch (Exception failure) { Notify(entry.Spec.Name, failure.Message); }
    }

    private void SortCatalog() => catalog.SetItems(entries.OrderByDescending(static entry => entry.IsFavorite).ToArray());

    private void OpenFolder()
    {
        try { Directory.CreateDirectory(installer.Root); Open(installer.Root); }
        catch (Exception failure) { Notify("Папка приложений", failure.Message); }
    }

    private void Open(string target)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception failure) { Notify("Открытие", failure.Message); }
    }

    internal void Notify(string title, string text)
    {
        if (!destroyed) notifications?.TryShowNotification(title, text, out _);
    }

    private sealed class AppEntry
    {
        internal AppEntry(HubPage owner, AppSpec spec)
        {
            Spec = spec;
            PreferenceKey = "Catalog.Favorite." + spec.Repository;
            IsFavorite = Preferences.Default.Get(PreferenceKey, false);
            Action install = () => _ = owner.InstallAsync(this);
            Install = new("Установить", install);
            Update = new("Проверить и обновить", install);
            Action favorite = () => owner.ToggleFavorite(this);
            AddFavorite = new("В избранное", favorite);
            RemoveFavorite = new("Убрать из избранного", favorite);
            Launch = new("Запустить", () => owner.Launch(this));
            OpenReleases = new("Релизы на GitHub", () => owner.Open($"https://github.com/{spec.Repository}/releases"));
        }

        internal AppSpec Spec { get; }
        internal string PreferenceKey { get; }
        internal Installation? Installed { get; set; }
        internal bool IsFavorite { get; set; }
        internal string LocalStatus { get; set; } = "";
        internal string RemoteStatus { get; set; } = "Релиз не проверен";
        private UiOverlayAction Install { get; }
        private UiOverlayAction Update { get; }
        private UiOverlayAction AddFavorite { get; }
        private UiOverlayAction RemoveFavorite { get; }
        internal UiOverlayAction Launch { get; }
        internal UiOverlayAction OpenReleases { get; }
        internal UiOverlayAction UpdateAction => Installed is null ? Install : Update;
        internal UiOverlayAction FavoriteAction => IsFavorite ? RemoveFavorite : AddFavorite;
    }

    private sealed class CatalogRow : ContentView
    {
        private readonly HubPage owner;
        private readonly UiSwipeRow swipe = UiWindowsSwipe.CreateRow();
        private readonly Label title = Ui.Text("", UiTextRole.SectionTitle);
        private readonly Label description = Ui.Text("", UiTextRole.Secondary, UiColorRole.Muted);
        private readonly Label installed = Ui.Text("", UiTextRole.Secondary);
        private readonly Label available = Ui.Text("", UiTextRole.Secondary, UiColorRole.Muted);
        private readonly Label icon = Ui.Text("", UiTextRole.SectionTitle, UiColorRole.Accent);
        private readonly Button more = Ui.Button("⋯");
        private readonly View card;
        private AppEntry? entry;
        private UiOverlaySession? menu;

        internal CatalogRow(HubPage owner)
        {
            this.owner = owner;
            Content = swipe;
            more.VerticalOptions = LayoutOptions.Center;
            icon.HorizontalTextAlignment = TextAlignment.Center;
            icon.VerticalTextAlignment = TextAlignment.Center;
            var summary = Ui.Stack(2, title, description, installed, available);
            foreach (var label in new[] { title, description, installed, available })
                label.LineBreakMode = LineBreakMode.TailTruncation;
            var grid = new Grid
            {
                ColumnSpacing = 10,
                ColumnDefinitions = [new(new GridLength(46)), new(GridLength.Star), new(GridLength.Auto)],
            };
            grid.Add(icon);
            grid.Add(summary, 1);
            grid.Add(more, 2);
            card = Ui.Card(grid, padding: 8);
            more.Clicked += (_, _) => ShowMenu();
            var secondary = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
            secondary.Tapped += (_, _) => ShowMenu();
            grid.GestureRecognizers.Add(secondary);
        }

        internal void Bind(AppEntry value)
        {
            if (!ReferenceEquals(entry, value))
            {
                Release();
                entry = value;
                swipe.Bind(card, GetUpdate, GetFavorite);
            }
            title.Text = value.Spec.Name + (value.IsFavorite ? " ★" : "");
            description.Text = value.Spec.Description;
            installed.Text = value.LocalStatus;
            available.Text = value.RemoteStatus;
            icon.Text = value.Spec.Name == "LavOSC" ? "OSC" : "LP";
            SemanticProperties.SetDescription(more, $"Действия для {value.Spec.Name}");
        }

        internal void Release()
        {
            menu?.Close();
            menu = null;
            entry = null;
            swipe.Unbind();
        }

        private UiOverlayAction? GetUpdate() => owner.CanInstall ? entry?.UpdateAction : null;
        private UiOverlayAction? GetFavorite() => entry?.FavoriteAction;

        private void ShowMenu()
        {
            if (entry is not { } value || owner.overlays is not { } host) return;
            menu?.Close();
            var actions = new List<UiOverlayAction>();
            if (owner.CanInstall)
            {
                if (value.Installed is not null) actions.Add(value.Launch);
                actions.Add(value.UpdateAction);
            }
            actions.Add(value.FavoriteAction);
            actions.Add(value.OpenReleases);
            menu = host.ShowMenu(more, actions);
        }
    }
}
