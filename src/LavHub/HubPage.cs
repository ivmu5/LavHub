using System.Diagnostics;
using System.Runtime.InteropServices;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Design;
using Laveyana.Maui.UI.Layout;
using Laveyana.Maui.UI.Notifications;
using Laveyana.Maui.UI.Overlays;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windows.Input;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;

namespace LavHub;

internal sealed class HubPage : ContentPage
{
    private readonly Installer installer;
    private readonly AppIcons icons;
    private readonly List<AppRow> rows = [];
    private readonly UiVirtualList<AppRow, UiSwipeRow> list;
    private readonly Microsoft.Maui.Controls.Switch prerelease = Ui.Switch();
    private readonly Button refresh = Ui.Button("Проверить");
    private readonly Button cancel = Ui.Button("Отменить");
    private readonly Button all = Ui.Button("Все приложения", primary: true);
    private readonly Button favorites = Ui.Button("Избранное");
    private readonly Label status = Ui.Text("", UiTextRole.Secondary, UiColorRole.Muted);
    private readonly Label empty = Ui.Text("В избранном пока нет приложений.", UiTextRole.Secondary, UiColorRole.Muted);
    private UiOverlayHost? overlays;
    private UiNotificationHost? notifications;
    private CancellationTokenSource? active;
    private readonly bool x64 = RuntimeInformation.OSArchitecture == Architecture.X64;
    private bool closeRequested, loaded, destroyed, onlyFavorites;
    internal Action? CloseReady { get; set; }
    internal Action? ReleaseAfterWork { get; set; }
    internal View Body { get; }

    public HubPage(Installer installer, AppIcons icons)
    {
        this.installer = installer;
        this.icons = icons;
        Title = "LavHub";
        SetDynamicResource(BackgroundColorProperty, UiThemeManager.ColorKey(UiColorRole.Background));
        foreach (var spec in Installer.Catalog)
        {
            var row = new AppRow(spec);
            try { row.Favorite = Preferences.Default.Get(FavoriteKey(row), false); }
            catch (Exception ex) { Debug.WriteLine(ex); }
            row.UpdateTitle();
            ReadState(row);
            row.Menu.Clicked += (_, _) => ShowMenu(row);
            row.Launch.Clicked += (_, _) => Launch(row);
            var context = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
            context.Tapped += (_, _) => ShowMenu(row);
            row.View.GestureRecognizers.Add(context);
            rows.Add(row);
        }
        list = new UiVirtualList<AppRow, UiSwipeRow>(108, UiWindowsSwipe.CreateRow,
            (view, row, _) => view.Bind(row.View, () => InstallAction(row), () => FavoriteAction(row)),
            view => view.Unbind(), spacing: 6) { ScrollAnchorKey = row => row.Spec.Repository };
        var location = Ui.Button("Папка приложений");
        location.Clicked += (_, _) =>
        {
            try { Directory.CreateDirectory(installer.Root); OpenUrl(installer.Root); }
            catch (Exception ex) { Notify("Ошибка", ex.Message); }
        };
        all.Clicked += (_, _) => SetFilter(false);
        favorites.Clicked += (_, _) => SetFilter(true);
        var tabs = new HorizontalStackLayout { Spacing = 8, Children = { all, favorites } };
        var tools = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Direction = Microsoft.Maui.Layouts.FlexDirection.Row };
        foreach (var button in new[] { refresh, cancel, location })
        {
            button.Margin = new Thickness(0, 0, 8, 4);
            tools.Children.Add(button);
        }
        var heading = Ui.Stack(6, tabs, tools, Ui.SettingRow("Предварительные версии", prerelease),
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
        Body = root;
        SetFilter(false);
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

    internal void AttachServices(UiOverlayHost menus, UiNotificationHost messages)
        => (overlays, notifications) = (menus, messages);

    private static string FavoriteKey(AppRow row) => "favorite:" + row.Spec.Repository;

    private void SetFilter(bool selected)
    {
        onlyFavorites = selected;
        foreach (var (button, isSelected) in new[] { (all, !selected), (favorites, selected) })
        {
            button.SetDynamicResource(Button.BackgroundColorProperty, UiThemeManager.ColorKey(isSelected ? UiColorRole.Primary : UiColorRole.Button));
            button.SetDynamicResource(Button.TextColorProperty, UiThemeManager.ColorKey(isSelected ? UiColorRole.OnPrimary : UiColorRole.Text));
        }
        UpdateList();
    }

    private void UpdateList()
    {
        var visible = rows.Where(row => !onlyFavorites || row.Favorite).ToArray();
        list.SetItems(visible);
        empty.IsVisible = visible.Length == 0;
    }

    private void ToggleFavorite(AppRow row)
    {
        if (destroyed) return;
        try
        {
            Preferences.Default.Set(FavoriteKey(row), !row.Favorite);
            row.Favorite = !row.Favorite;
            row.UpdateTitle();
            if (onlyFavorites) UpdateList();
            Notify(row.Spec.Name, row.Favorite ? "Добавлено в избранное." : "Удалено из избранного.");
        }
        catch (Exception ex) { Notify("Избранное", ex.Message); }
    }

    private UiOverlayAction? FavoriteAction(AppRow row) => destroyed ? null :
        new(row.Favorite ? "Убрать из избранного" : "В избранное", () => ToggleFavorite(row));

    private UiOverlayAction? InstallAction(AppRow row) => destroyed || !x64 || active is not null ? null :
        new(row.State is null ? "Установить" : "Проверить обновление", () => _ = InstallAsync(row));

    private void ShowMenu(AppRow row)
    {
        if (destroyed || overlays is null || row.View.Parent is null) return;
        var actions = new List<UiOverlayAction>();
        if (InstallAction(row) is { } install) actions.Add(install);
        if (active is null && row.State is not null)
        {
            actions.Add(new("Запустить", () => Launch(row)));
            actions.Add(new("Открыть папку", () => OpenInstalledFolder(row)));
        }
        if (FavoriteAction(row) is { } favorite) actions.Add(favorite);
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
        CloseReady = null;
        if (active is null) release();
        else { ReleaseAfterWork = release; active.Cancel(); }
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
            var package = await installer.GetPackageAsync(row.Spec, prerelease.IsToggled, token);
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
                    row.Icon.Source = ImageSource.FromStream(() => new MemoryStream(image, writable: false));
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
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(row.Spec.Executable));
        try { if (processes.Length != 0) throw new InvalidOperationException($"Закройте {row.Spec.Name} перед установкой."); }
        finally { foreach (var process in processes) process.Dispose(); }
        token.ThrowIfCancellationRequested();
        var card = startOperation();
        UpdateCard(card, "Получение контрольной суммы…");
        status.Text = $"{row.Spec.Name}: получение контрольной суммы…";
        var digest = await installer.GetExpectedDigestAsync(row.Spec, package, token);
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
        await installer.InstallAsync(row.Spec, package, digest, progress, token, confirmedInstalledTag);
        if (!destroyed)
        {
            ReadState(row);
            if (row.StateError) return "Установка завершена, но не удалось прочитать локальное состояние.";
        }
        return $"{row.Spec.Name} {package.Release.Tag} установлен. Можно запускать.";
    });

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

        public AppRow(AppSpec spec)
        {
            Spec = spec;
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
