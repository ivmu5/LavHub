using System.Diagnostics;
using System.Runtime.InteropServices;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Design;
using Laveyana.Maui.UI.Layout;
using Laveyana.Maui.UI.Notifications;
using Laveyana.Maui.UI.Overlays;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windows.Input;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;

namespace LavHub;

internal sealed class HubPage : ContentPage
{
    internal static readonly UiKey<UiResourceGroup> CatalogWork = new("LavHub.Catalog");
    private static readonly UiJobOptions ReadWork = new(new(CatalogWork, Reads: 1), UiJobExecution.Io);
    private static readonly UiJobOptions InstallWork = new(new(CatalogWork, Reads: 1, Writes: 1), UiJobExecution.Io);

    private readonly Installer installer;
    private readonly AppIcons icons;
    private readonly AppReadme readmes;
    private readonly ContentView outlet = new();
    private readonly ContentView details = new();
    private readonly Grid catalog;
    private readonly Label headingTitle = Ui.Text("Приложения", UiTextRole.PageTitle);
    private AppRow? selected;
    private CancellationTokenSource? readmeLoad;
    private readonly List<Task> readmeTasks = [];
    private Button? pageInstall, pageLaunch;
    private Microsoft.Maui.Controls.Switch? pageFavorite;
    private Label? pageLocal, pageRemote;
    private bool showingReadme;
    private Func<bool>? hasDetailsRail;
    internal View Navigation { get; }
    internal View Details => details;
    private readonly List<AppRow> rows = [];
    private readonly UiVirtualList<AppRow, UiSwipeRow> list;
    private readonly Microsoft.Maui.Controls.Switch prerelease = Ui.Switch();
    private readonly Button refresh = Ui.Button("Проверить");
    private readonly Button cancel = Ui.Button("Отменить");
    private readonly Button all = Ui.Button("Все приложения", primary: true);
    private readonly Button music = Ui.Button("Музыка");
    private readonly Button control = Ui.Button("Управление");
    private readonly Button server = Ui.Button("Сервер");
    private readonly Microsoft.Maui.Controls.Switch favoritesOnly = Ui.Switch();
    private CatalogCategory category = CatalogCategory.All;
    private bool showingServer;
    private readonly Label status = Ui.Text("", UiTextRole.Secondary, UiColorRole.Muted);
    private readonly Label empty = Ui.Text("Нет подходящих приложений.", UiTextRole.Secondary, UiColorRole.Muted);
    private UiOverlayHost? overlays;
    private UiNotificationHost? notifications;
    private UiJobGroup? jobs;
    private CancellationTokenSource? active;
    private readonly bool x64 = RuntimeInformation.OSArchitecture == Architecture.X64;
    private bool closeRequested, loaded, destroyed, onlyFavorites;
    internal Action? CloseReady { get; set; }
    internal Action? ReleaseAfterWork { get; set; }
    internal View Body { get; }

    public HubPage(Installer installer, AppIcons icons, AppReadme readmes)
    {
        this.installer = installer;
        this.icons = icons;
        this.readmes = readmes;
        Title = "LavHub";
        SetDynamicResource(BackgroundColorProperty, UiThemeManager.ColorKey(UiColorRole.Background));
        foreach (var spec in Installer.Catalog)
        {
            var row = new AppRow(this, spec);
            try { row.Favorite = Preferences.Default.Get(FavoriteKey(row), false); }
            catch (Exception ex) { Debug.WriteLine(ex); }
            row.UpdateTitle();
            ReadState(row);
            row.Menu.Clicked += (_, _) => ShowMenu(row);
            row.Launch.Clicked += (_, _) => Launch(row);
            var context = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
            context.Tapped += (_, _) => ShowMenu(row);
            row.View.GestureRecognizers.Add(context);
            var select = new TapGestureRecognizer { Buttons = ButtonsMask.Primary };
            select.Tapped += (_, _) => Select(row);
            row.SelectTarget.GestureRecognizers.Add(select);
            rows.Add(row);
        }
        list = new UiVirtualList<AppRow, UiSwipeRow>(108, UiWindowsSwipe.CreateRow,
            static (view, row, _) => view.Bind(row.View, row.InstallProvider, row.FavoriteProvider),
            static view => view.Unbind(), spacing: 6) { ScrollAnchorKey = static row => row.Spec.Repository };
        var location = Ui.Button("Папка приложений");
        location.Clicked += (_, _) =>
        {
            try { Directory.CreateDirectory(installer.Root); OpenUrl(installer.Root); }
            catch (Exception ex) { Notify("Ошибка", ex.Message); }
        };
        all.Clicked += (_, _) => NavigateCatalog(CatalogCategory.All);
        music.Clicked += (_, _) => NavigateCatalog(CatalogCategory.Music);
        control.Clicked += (_, _) => NavigateCatalog(CatalogCategory.Control);
        server.Clicked += (_, _) => NavigateServer();
        favoritesOnly.Toggled += (_, e) =>
        {
            onlyFavorites = e.Value;
            if (!showingServer) NavigateCatalog(category);
        };
        // Auto-sized rows keep the navigation together, independently of
        // the height of the workspace rail. A narrow rail has one column;
        // the compact workspace above the catalog can use multiple columns.
        var nav = new UiAdaptiveGrid(maximumColumns: 4, minimumColumnWidth: 140, spacing: 6)
        {
            VerticalOptions = LayoutOptions.Start
        };
        var navButtons = new[] { all, music, control, server };
        foreach (var button in navButtons)
        {
            button.HorizontalOptions = LayoutOptions.Fill;
            button.VerticalOptions = LayoutOptions.Start;
            button.LineBreakMode = LineBreakMode.WordWrap;
        }
        nav.SetCards(navButtons);
        SemanticProperties.SetDescription(favoritesOnly, "Показывать только избранные приложения");
        var favoriteFilter = Ui.SettingRow("Избранное", favoritesOnly);
        favoriteFilter.VerticalOptions = LayoutOptions.Start;
        var divider = new BoxView { HeightRequest = 1 };
        divider.SetDynamicResource(BoxView.ColorProperty, UiThemeManager.ColorKey(UiColorRole.Border));
        var navigation = Ui.Card(Ui.Stack(8, nav, divider, favoriteFilter), padding: 8);
        navigation.VerticalOptions = LayoutOptions.Start;
        Navigation = navigation;
        details.Content = Ui.Card(Ui.Stack(8, Ui.Text("Приложение", UiTextRole.SectionTitle),
            Ui.Text("Выберите приложение в списке.", UiTextRole.Caption, UiColorRole.Muted)));
        var tools = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Direction = Microsoft.Maui.Layouts.FlexDirection.Row };
        foreach (var button in new[] { refresh, cancel, location })
        {
            button.Margin = new Thickness(0, 0, 8, 4);
            tools.Children.Add(button);
        }
        var heading = Ui.Stack(6, headingTitle, tools, Ui.SettingRow("Предварительные версии", prerelease),
            Ui.Text("Вправо — установка или обновление · влево — избранное", UiTextRole.Caption, UiColorRole.Muted));
        var root = new Grid
        {
            Padding = new Thickness(16), RowSpacing = 8, MaximumWidthRequest = 1000,
            HorizontalOptions = LayoutOptions.Fill,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) }
        };
        root.Add(heading);
        var listArea = new Grid();
        listArea.Add(list);
        empty.HorizontalOptions = LayoutOptions.Center;
        empty.VerticalOptions = LayoutOptions.Center;
        listArea.Add(empty);
        root.Add(listArea, 0, 1);
        root.Add(status, 0, 2);
        catalog = root;
        outlet.Content = catalog;
        Body = outlet;
        UpdateNavigation();
        UpdateList();
        refresh.Clicked += async (_, _) => await RefreshAsync();
        cancel.Clicked += (_, _) => active?.Cancel();
        prerelease.Toggled += async (_, _) => { if (loaded) await RefreshAsync(); };
        Loaded += async (_, _) =>
        {
            if (loaded || destroyed) return;
            loaded = true;
            if (x64) await RefreshAsync();
            else { status.Text = "Эта версия поддерживает только Windows x64."; UpdateButtons(); }
        };
        UpdateButtons();
    }

    internal void AttachServices(UiOverlayHost menus, UiNotificationHost messages, UiJobGroup catalogJobs, Func<bool> detailsVisible)
        => (overlays, notifications, jobs, hasDetailsRail) = (menus, messages, catalogJobs, detailsVisible);

    private void LeaveReadme()
    {
        CancelReadme();
        showingReadme = false;
        pageInstall = pageLaunch = null;
        pageFavorite = null;
        pageLocal = pageRemote = null;
    }

    private void NavigateCatalog(CatalogCategory nextCategory)
    {
        if (destroyed) return;
        LeaveReadme();
        showingServer = false;
        category = nextCategory;
        outlet.Content = catalog;
        UpdateNavigation();
        UpdateList();
        if (selected is null || !CatalogFilter.Matches(selected.Spec, selected.Favorite, category, onlyFavorites))
            ClearDetails();
        else RenderDetails();
    }

    private void NavigateServer()
    {
        if (destroyed) return;
        LeaveReadme();
        showingServer = true;
        selected = null;
        details.Content = null;
        var placeholder = Ui.Stack(8, Ui.Text("Сервер", UiTextRole.PageTitle),
            Ui.Text("В разработке", UiTextRole.SectionTitle));
        placeholder.HorizontalOptions = LayoutOptions.Center;
        placeholder.VerticalOptions = LayoutOptions.Center;
        outlet.Content = placeholder;
        UpdateNavigation();
    }

    private void Select(AppRow row)
    {
        if (destroyed) return;
        selected = row;
        RenderDetails();
        if (hasDetailsRail?.Invoke() != true) OpenReadme(row);
    }

    private void ClearDetails()
    {
        selected = null;
        details.Content = Ui.Card(Ui.Stack(8, Ui.Text("Приложение", UiTextRole.SectionTitle),
            Ui.Text("Выберите приложение в списке.", UiTextRole.Caption, UiColorRole.Muted)));
    }

    private void RenderDetails()
    {
        if (selected is not { } row || destroyed) return;
        var title = Ui.Text(row.Spec.Name, UiTextRole.SectionTitle);
        var icon = new Image { WidthRequest = 52, HeightRequest = 52, Aspect = Aspect.AspectFit, Source = row.Icon.Source };
        var installed = Ui.Text(row.Local.Text ?? "", UiTextRole.Caption);
        var remote = Ui.Text(row.Remote.Text ?? "", UiTextRole.Caption, UiColorRole.Muted);
        var open = Ui.Button("Подробнее / README", primary: true);
        open.Clicked += (_, _) => OpenReadme(row);
        var install = Ui.Button(row.State is null ? "Установить" : "Проверить обновление");
        install.IsEnabled = row.InstallProvider() is not null;
        install.Clicked += (_, _) => row.InstallProvider()?.Invoke();
        var launch = Ui.Button("Запустить");
        launch.IsEnabled = active is null && row.State is not null;
        launch.Clicked += (_, _) => Launch(row);
        var star = Ui.Switch(row.Favorite);
        SemanticProperties.SetDescription(star, "Избранное: " + row.Spec.Name);
        star.Toggled += (_, e) =>
        {
            SetFavorite(row, e.Value);
            if (star.IsToggled != row.Favorite) star.IsToggled = row.Favorite;
        };
        var github = Ui.Button("GitHub");
        github.Clicked += (_, _) => OpenUrl($"https://github.com/{row.Spec.Repository}");
        details.Content = new ScrollView { Content = Ui.Card(Ui.Stack(8, icon, title,
            Ui.Text(row.Spec.Description), Ui.Text(CatalogFilter.Name(CatalogFilter.Category(row.Spec)), UiTextRole.Caption, UiColorRole.Muted), installed, remote, open, install, launch, Ui.SettingRow("Избранное", star), github), padding: 8) };
        UpdateReadmeActions();
    }

    private void CancelReadme()
    {
        readmeLoad?.Cancel();
        readmeLoad = null;
    }

    private void OpenReadme(AppRow row)
    {
        if (destroyed) return;
        LeaveReadme();
        selected = row;
        showingServer = false;
        showingReadme = true;
        UpdateNavigation();
        RenderDetails();
        var back = Ui.Button("← К приложениям");
        back.Clicked += (_, _) => NavigateCatalog(category);
        var reload = Ui.Button("Обновить README");
        reload.Clicked += (_, _) => OpenReadme(row);
        var github = Ui.Button("На GitHub");
        github.Clicked += (_, _) => OpenUrl($"https://github.com/{row.Spec.Repository}#readme");
        var text = Ui.Text("Загрузка README…");
        text.LineBreakMode = LineBreakMode.WordWrap;
        var document = new VerticalStackLayout { Spacing = 10, Children = { text } };
        var toolbar = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { back, reload, github } };
        pageInstall = Ui.Button("Установить", primary: true);
        pageLaunch = Ui.Button("Запустить");
        pageFavorite = Ui.Switch(row.Favorite);
        pageInstall.Clicked += (_, _) => row.InstallProvider()?.Invoke();
        pageLaunch.Clicked += (_, _) => Launch(row);
        var favoriteSwitch = pageFavorite;
        SemanticProperties.SetDescription(favoriteSwitch, "Избранное: " + row.Spec.Name);
        favoriteSwitch.Toggled += (_, e) =>
        {
            if (!ReferenceEquals(pageFavorite, favoriteSwitch) || !ReferenceEquals(selected, row)) return;
            SetFavorite(row, e.Value);
            if (favoriteSwitch.IsToggled != row.Favorite) favoriteSwitch.IsToggled = row.Favorite;
        };
        pageLocal = Ui.Text("", UiTextRole.Caption);
        pageRemote = Ui.Text("", UiTextRole.Caption, UiColorRole.Muted);
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { pageInstall, pageLaunch, new HorizontalStackLayout { Spacing = 6, Children = { Ui.Text("Избранное"), pageFavorite } } } };
        UpdateReadmeActions();
        var header = Ui.Stack(6, Ui.Text(row.Spec.Name, UiTextRole.PageTitle), Ui.Text(row.Spec.Description),
            pageLocal, pageRemote, actions, toolbar);
        var view = Ui.Stack(12, header, document);
        view.Padding = new Thickness(16);
        outlet.Content = new ScrollView { Content = view };
        var cts = new CancellationTokenSource();
        readmeLoad = cts;
        readmeTasks.RemoveAll(task => task.IsCompleted);
        readmeTasks.Add(LoadReadmeAsync(row, document, text, cts));
    }

    private void UpdateReadmeActions()
    {
        if (!showingReadme || selected is not { } row || pageInstall is null || pageLaunch is null ||
            pageFavorite is null || pageLocal is null || pageRemote is null) return;
        pageInstall.Text = row.State is null ? "Установить" : "Проверить обновление";
        pageInstall.IsEnabled = row.InstallProvider() is not null;
        pageLaunch.IsEnabled = active is null && x64 && row.State is not null;
        pageFavorite.IsToggled = row.Favorite;
        pageLocal.Text = row.Local.Text;
        pageRemote.Text = row.Remote.Text;
    }

    private async Task LoadReadmeAsync(AppRow row, VerticalStackLayout document, Label text, CancellationTokenSource cts)
    {
        try
        {
            var source = await readmes.GetAsync(row.Spec, cts.Token);
            if (destroyed || !ReferenceEquals(readmeLoad, cts)) return;
            document.Children.Clear();
            if (source is null) { document.Children.Add(Ui.Text("README не найден в репозитории.")); return; }
            foreach (var block in AppReadme.Blocks(source))
            {
                var label = Ui.Text(block.Text, block.Heading ? UiTextRole.SectionTitle : UiTextRole.Body);
                label.LineBreakMode = LineBreakMode.WordWrap;
                document.Children.Add(label);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!destroyed && ReferenceEquals(readmeLoad, cts)) text.Text = "Не удалось загрузить README: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(readmeLoad, cts)) readmeLoad = null;
            cts.Dispose();
        }
    }

    private static string FavoriteKey(AppRow row) => "favorite:" + row.Spec.Repository;

    private void UpdateNavigation()
    {
        headingTitle.Text = category switch
        {
            CatalogCategory.Music => "Музыка",
            CatalogCategory.Control => "Управление",
            _ => "Приложения"
        };
        favoritesOnly.IsEnabled = !showingServer;
        foreach (var (button, isSelected) in new[] {
            (all, !showingServer && category == CatalogCategory.All),
            (music, !showingServer && category == CatalogCategory.Music),
            (control, !showingServer && category == CatalogCategory.Control),
            (server, showingServer) })
        {
            button.SetDynamicResource(Button.BackgroundColorProperty, UiThemeManager.ColorKey(isSelected ? UiColorRole.Primary : UiColorRole.Button));
            button.SetDynamicResource(Button.TextColorProperty, UiThemeManager.ColorKey(isSelected ? UiColorRole.OnPrimary : UiColorRole.Text));
            button.FontAttributes = isSelected ? FontAttributes.Bold : FontAttributes.None;
        }
    }

    private void UpdateList()
    {
        var visible = rows.Where(row => CatalogFilter.Matches(row.Spec, row.Favorite, category, onlyFavorites)).ToArray();
        list.SetItems(visible);
        empty.Text = onlyFavorites ? "В этой категории нет избранных приложений." : "В этой категории нет приложений.";
        empty.IsVisible = visible.Length == 0;
    }

    private void ToggleFavorite(AppRow row) => SetFavorite(row, !row.Favorite);

    private void SetFavorite(AppRow row, bool value)
    {
        if (destroyed || row.Favorite == value) return;
        try
        {
            Preferences.Default.Set(FavoriteKey(row), value);
            row.Favorite = value;
            row.UpdateTitle();
            if (onlyFavorites) UpdateList();
            if (ReferenceEquals(selected, row))
            {
                if (!showingReadme && !CatalogFilter.Matches(row.Spec, row.Favorite, category, onlyFavorites)) ClearDetails();
                else RenderDetails();
            }
            Notify(row.Spec.Name, row.Favorite ? "Добавлено в избранное." : "Удалено из избранного.");
        }
        catch (Exception ex) { Notify("Избранное", ex.Message); }
    }

    private void ShowMenu(AppRow row)
    {
        if (destroyed || overlays is null || row.View.Parent is null) return;
        var actions = new List<UiOverlayAction> { new("Подробнее", () => OpenReadme(row)) };
        if (row.InstallProvider() is { } install) actions.Add(install);
        if (active is null && row.State is not null)
        {
            actions.Add(new("Запустить", () => Launch(row)));
            actions.Add(new("Открыть папку", () => OpenInstalledFolder(row)));
        }
        if (row.FavoriteProvider() is { } favorite) actions.Add(favorite);
        actions.Add(new("Релизы на GitHub", () => OpenUrl($"https://github.com/{row.Spec.Repository}/releases")));
        actions.Add(new("Репозиторий", () => OpenUrl($"https://github.com/{row.Spec.Repository}")));
        try { overlays.ShowMenu(row.Menu, actions); }
        catch (Exception ex) { Notify("Контекстное меню", ex.Message); }
    }

    internal bool RequestClose()
    {
        if (active is null) return true;
        closeRequested = true;
        active.Cancel();
        return false;
    }

    internal void Stop(Action release)
    {
        destroyed = true;
        CancelReadme();
        CloseReady = null;
        async void ReleaseWhenReadmesFinish()
        {
            try { await Task.WhenAll(readmeTasks.ToArray()); }
            catch (Exception ex) { Debug.WriteLine(ex); }
            finally { readmeTasks.Clear(); release(); }
        }
        if (active is null) ReleaseWhenReadmesFinish();
        else { ReleaseAfterWork = ReleaseWhenReadmesFinish; active.Cancel(); }
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Notify("Ошибка", ex.Message); }
    }

    private void Notify(string title, string message)
    {
        if (destroyed) return;
        status.Text = message;
        try { notifications?.TryShowNotification(title, message, out _); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void UpdateButtons()
    {
        bool idle = active is null;
        refresh.IsEnabled = idle && x64;
        prerelease.IsEnabled = idle && x64;
        cancel.IsEnabled = !idle;
        foreach (var row in rows) row.Launch.IsEnabled = idle && x64 && row.State is not null;
        RenderDetails();
    }

    private void ReadState(AppRow row)
    {
        try
        {
            row.State = installer.ReadInstallation(row.Spec);
            row.StateError = false;
            row.Local.Text = row.State is null ? "Не установлено через LavHub" : $"Установлено: {row.State.Tag}";
        }
        catch (Exception ex)
        {
            row.State = null;
            row.StateError = true;
            row.Local.Text = "Ошибка состояния: " + ex.Message;
        }
    }

    private async Task RunAsync(string title, Func<CancellationToken, Func<UiNotification?>, Task<string>> action)
    {
        if (destroyed || active is not null || !x64) return;
        using var cts = new CancellationTokenSource();
        active = cts;
        UpdateButtons();
        UiNotification? card = null;
        var outcome = UiNotificationOutcome.Succeeded;
        string message = "Выполнено.";
        UiNotification? StartOperation()
        {
            if (card is not null || destroyed) return card;
            try
            {
                if (notifications?.TryShowNotification(title, "Подготовка…", out card, running: true) == true)
                    card?.Update("Подготовка…", actions: [new("Отменить", () => { if (ReferenceEquals(active, cts)) cts.Cancel(); })]);
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
            return card;
        }
        try { message = await action(cts.Token, StartOperation); }
        catch (OperationCanceledException)
        {
            outcome = cts.IsCancellationRequested ? UiNotificationOutcome.Cancelled : UiNotificationOutcome.Failed;
            message = cts.IsCancellationRequested ? "Операция отменена." : "Превышено время ожидания сети.";
        }
        catch (Exception ex) { outcome = UiNotificationOutcome.Failed; message = "Ошибка: " + ex.Message; }
        finally
        {
            active = null;
            if (destroyed)
            {
                var release = ReleaseAfterWork;
                ReleaseAfterWork = null;
                release?.Invoke();
            }
            else
            {
                if (card is not null)
                {
                    status.Text = message;
                    try { card.Complete(title, message, null, retain: true, outcome: outcome); }
                    catch (Exception ex) { Debug.WriteLine(ex); }
                }
                else Notify(title, message);
                UpdateButtons();
                if (closeRequested) CloseReady?.Invoke();
            }
        }
    }

    private async Task<Package?> CheckReleaseAsync(AppRow row, CancellationToken token)
    {
        row.Remote.Text = "Проверка релиза…";
        try
        {
            bool includePreview = prerelease.IsToggled;
            var package = await RunIoAsync(ReadWork, stopping => installer.GetPackageAsync(row.Spec, includePreview, stopping), token);
            token.ThrowIfCancellationRequested();
            row.Remote.Text = package is { } p
                ? $"Доступно: {p.Release.Tag}{(p.Release.Prerelease ? " (предварительная)" : "")} · {p.Asset.Size / 1048576.0:F1} МиБ"
                : "Подходящего релиза нет";
            return package;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { row.Remote.Text = "Проверка отменена"; throw; }
        catch (Exception ex) { row.Remote.Text = "Ошибка проверки: " + ex.Message; throw; }
    }

    private Task RefreshAsync() => RunAsync("Каталог", async (token, _) =>
    {
        status.Text = "Проверяем GitHub Releases…";
        int errors = 0;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            ReadState(row);
            try { await CheckReleaseAsync(row, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch { errors++; }
        }
        await Task.WhenAll(rows.Select(async row =>
        {
            if (row.Icon.Source is not null) return;
            try
            {
                var image = await icons.GetAsync(row.Spec, token);
                if (image is not null && !destroyed && !token.IsCancellationRequested)
                {
                    row.Icon.Source = image;
                    row.Placeholder.IsVisible = false;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }));
        return errors == 0 ? "Проверка завершена." : $"Проверка завершена с ошибками: {errors}.";
    });

    private Task InstallAsync(AppRow row) => RunAsync(row.Spec.Name, async (token, startOperation) =>
    {
        ReadState(row);
        if (row.StateError) throw new InvalidDataException("Сначала необходимо восстановить локальное состояние установки.");
        var package = await CheckReleaseAsync(row, token);
        if (package is null)
            return prerelease.IsToggled ? "Подходящего релиза нет." : "Стабильного релиза нет. Можно проверить предварительные версии.";
        string? confirmedInstalledTag = null;
        switch (ReleaseDecision.Get(row.State?.Tag, package.Release.Tag))
        {
            case ReleaseAction.Current: return $"Установлена последняя версия: {row.State!.Tag}.";
            case ReleaseAction.NewerInstalled: return $"Установлена более новая версия: {row.State!.Tag}. Понижение не выполняется.";
            case ReleaseAction.Unknown:
                var previousTag = row.State!.Tag;
                if (!await ConfirmAsync("Порядок версий неизвестен",
                        $"Заменить {previousTag} на {package.Release.Tag}? Предыдущие файлы сохранятся.", token))
                    return "Установка отменена.";
                confirmedInstalledTag = previousTag;
                break;
        }
        token.ThrowIfCancellationRequested();
        var card = startOperation();
        UpdateCard(card, "Получение контрольной суммы…");
        status.Text = $"{row.Spec.Name}: получение контрольной суммы…";
        var digest = await RunIoAsync(ReadWork, stopping => installer.GetExpectedDigestAsync(row.Spec, package, stopping), token);
        if (digest is null)
        {
            UpdateCard(card, "Ожидание подтверждения", waiting: true);
            if (!await ConfirmAsync("Нет контрольной суммы", "Релиз не содержит SHA-256. Продолжить загрузку из официального репозитория?", token))
                { active?.Cancel(); token.ThrowIfCancellationRequested(); }
        }
        token.ThrowIfCancellationRequested();
        var progress = new Progress<ProgressInfo>(p =>
        {
            if (destroyed || active is null || active.Token != token) return;
            status.Text = $"{row.Spec.Name}: {p.Message}";
            UpdateCard(card, p.Message, p.Percent / 100);
        });
        var installed = await RunIoAsync(InstallWork, stopping =>
        {
            EnsureStopped(row.Spec);
            return installer.InstallAsync(row.Spec, package, digest, progress, stopping, confirmedInstalledTag);
        }, token);
        if (!destroyed)
        {
            ReadState(row);
            if (row.StateError) return "Установка завершена, но не удалось прочитать локальное состояние.";
        }
        return $"{row.Spec.Name} {installed.Tag} установлен. Можно запускать.";
    });

    private async Task<T> RunIoAsync<T>(UiJobOptions options, Func<CancellationToken, Task<T>> action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var group = jobs ?? throw new InvalidOperationException("Фоновые задачи каталога недоступны.");
        var job = group.Submit<T>(options, context => new(action(context.Stopping)));
        using var cancellation = token.Register(job.RequestCancellation);
        var result = await job.WaitAsync();
        return result.Status switch
        {
            UiResultStatus.Succeeded => result.Value,
            UiResultStatus.Cancelled => throw new OperationCanceledException(token),
            _ => throw new InvalidOperationException(result.Error?.Message ?? "Фоновая операция не выполнена.")
        };
    }

    private static void EnsureStopped(AppSpec spec)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(spec.Executable));
        try { if (processes.Length != 0) throw new InvalidOperationException($"Закройте {spec.Name} перед установкой."); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static void UpdateCard(UiNotification? card, string message, double? progress = null, bool waiting = false)
    {
        try { card?.Update(message, progress, null, waiting); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private async Task<bool> ConfirmAsync(string title, string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (overlays is null) return await DisplayAlertAsync(title, message, "Продолжить", "Отмена");
        bool accepted = false;
        var yes = Ui.Button("Продолжить", primary: true);
        var no = Ui.Button("Отмена");
        var content = Ui.Card(Ui.Stack(12, Ui.Text(title, UiTextRole.SectionTitle), Ui.Text(message),
            new HorizontalStackLayout { Spacing = 8, Children = { yes, no } }));
        content.MaximumWidthRequest = 400;
        var session = overlays.Show(content, new UiOverlayOptions { IsModal = true, DismissOnBack = true, DismissOnOutsideTap = false });
        yes.Clicked += (_, _) => { accepted = true; session.Close(); };
        no.Clicked += (_, _) => session.Close();
        try
        {
            await session.Completion.WaitAsync(token);
            return accepted && session.CloseError is null;
        }
        finally { session.Close(); }
    }

    private void OpenInstalledFolder(AppRow row)
    {
        try
        {
            ReadState(row);
            if (row.State is null) throw new InvalidOperationException("Приложение не установлено.");
            OpenUrl(Path.GetDirectoryName(installer.ResolveExecutable(row.Spec, row.State))!);
        }
        catch (Exception ex) { Notify("Ошибка", ex.Message); }
    }

    private void Launch(AppRow row)
    {
        if (destroyed || active is not null) return;
        try
        {
            ReadState(row);
            UpdateButtons();
            if (row.State is null) throw new InvalidOperationException("Приложение не установлено.");
            var exe = installer.ResolveExecutable(row.Spec, row.State);
            Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = true })?.Dispose();
            Notify(row.Spec.Name, "Команда запуска отправлена.");
        }
        catch (Exception ex) { Notify("Ошибка запуска", ex.Message); }
    }

    private sealed class AppRow
    {
        public AppSpec Spec { get; }
        public Installation? State { get; set; }
        public bool StateError { get; set; }
        public bool Favorite { get; set; }
        public Label Title { get; } = Ui.Text("", UiTextRole.ItemTitle);
        public Label Local { get; } = Ui.Text("", UiTextRole.Caption);
        public Label Remote { get; } = Ui.Text("Не проверено", UiTextRole.Caption, UiColorRole.Muted);
        public Image Icon { get; } = new() { Aspect = Aspect.AspectFit, WidthRequest = 48, HeightRequest = 48 };
        public Label Placeholder { get; }
        public Button Launch { get; } = Ui.Button("▶");
        public Button Menu { get; } = Ui.Button("⋯");
        public Border View { get; }
        public View SelectTarget { get; }

        public Func<UiOverlayAction?> InstallProvider { get; }
        public Func<UiOverlayAction?> FavoriteProvider { get; }

        public AppRow(HubPage owner, AppSpec spec)
        {
            Spec = spec;
            Action install = () => _ = owner.InstallAsync(this);
            var firstInstall = new UiOverlayAction("Установить", install);
            var update = new UiOverlayAction("Проверить обновление", install);
            InstallProvider = () => owner.destroyed || !owner.x64 || owner.active is not null ? null
                : State is null ? firstInstall : update;
            Action favorite = () => owner.ToggleFavorite(this);
            var add = new UiOverlayAction("В избранное", favorite);
            var remove = new UiOverlayAction("Убрать из избранного", favorite);
            FavoriteProvider = () => owner.destroyed ? null : Favorite ? remove : add;
            Placeholder = Ui.Text(spec.Name == "LavPulse" ? "LP" : "LO", UiTextRole.SectionTitle);
            Placeholder.HorizontalTextAlignment = TextAlignment.Center;
            Placeholder.VerticalTextAlignment = TextAlignment.Center;
            var icon = new Grid { WidthRequest = 56, HeightRequest = 56, VerticalOptions = LayoutOptions.Center };
            icon.Add(Placeholder);
            icon.Add(Icon);
            var description = Ui.Text(spec.Description, UiTextRole.Caption, UiColorRole.Muted);
            foreach (var label in new[] { description, Local, Remote })
            {
                label.MaxLines = 1;
                label.LineBreakMode = LineBreakMode.TailTruncation;
            }
            var detail = Ui.Stack(2, Title, description, Local, Remote);
            detail.VerticalOptions = LayoutOptions.Center;
            SelectTarget = detail;
            Launch.VerticalOptions = Menu.VerticalOptions = LayoutOptions.Center;
            Launch.WidthRequest = Menu.WidthRequest = 44;
            ToolTipProperties.SetText(Launch, "Запустить " + spec.Name);
            ToolTipProperties.SetText(Menu, "Действия " + spec.Name);
            SemanticProperties.SetDescription(Launch, "Запустить " + spec.Name);
            SemanticProperties.SetDescription(Menu, "Действия " + spec.Name);
            var line = new Grid
            {
                ColumnSpacing = 10,
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) }
            };
            line.Add(icon);
            line.Add(detail, 1);
            line.Add(Launch, 2);
            line.Add(Menu, 3);
            View = Ui.Card(line, padding: 8);
        }

        public void UpdateTitle() => Title.Text = Favorite ? "★ " + Spec.Name : Spec.Name;
    }
}
