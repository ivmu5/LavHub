using System.Diagnostics;
using System.Runtime.InteropServices;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Design;
using Laveyana.Maui.UI.Themes;
using Microsoft.Maui.Controls;
using Microsoft.Maui;

namespace LavHub;

internal sealed class HubPage : ContentPage
{
    private readonly Installer installer;
    private readonly List<AppRow> rows = [];
    private readonly Microsoft.Maui.Controls.Switch prerelease = Ui.Switch();
    private readonly Button refresh = Ui.Button("Проверить релизы", primary: true);
    private readonly Button cancel = Ui.Button("Отменить");
    private readonly Label status = Ui.Text("");
    private readonly ProgressBar bar = new() { HeightRequest = 6, IsVisible = false };
    private readonly ActivityIndicator busy = new() { IsVisible = false, IsRunning = false, HeightRequest = 24 };
    private CancellationTokenSource? active;
    private readonly bool x64 = RuntimeInformation.OSArchitecture == Architecture.X64;
    private bool closeRequested, loaded, destroyed;
    internal Action? CloseReady { get; set; }
    internal Action? ReleaseAfterWork { get; set; }

    public HubPage(Installer installer)
    {
        this.installer = installer;
        Title = "LavHub";
        SetDynamicResource(BackgroundColorProperty, UiThemeManager.ColorKey(UiColorRole.Background));
        bar.SetDynamicResource(ProgressBar.ProgressColorProperty, UiThemeManager.ColorKey(UiColorRole.Accent));
        busy.SetDynamicResource(ActivityIndicator.ColorProperty, UiThemeManager.ColorKey(UiColorRole.Accent));
        var root = Ui.Stack(12, Ui.Text("Приложения", UiTextRole.PageTitle),
            Ui.Text("Экосистема Laveyana · Windows x64 · 0.1.0", UiTextRole.Secondary, UiColorRole.Muted),
            Actions(refresh, cancel), Ui.SettingRow("Включать предварительные версии", prerelease));
        var cards = Ui.Cards(2, 300);
        foreach (var spec in Installer.Catalog)
        {
            var row = new AppRow(spec); rows.Add(row);
            row.Install.Clicked += async (_, _) => await InstallAsync(row);
            row.Launch.Clicked += (_, _) => Launch(row);
            row.ReleasePage.Clicked += (_, _) => OpenUrl($"https://github.com/{row.Spec.Repository}/releases");
        }
        cards.SetCards(rows.Select(r => (View)r.View).ToArray());
        root.Children.Add(cards);
        root.Children.Add(Ui.Card(Ui.Stack(6, status, busy, bar)));
        var location = Ui.Button("Открыть папку приложений");
        location.Clicked += (_, _) => { try { Directory.CreateDirectory(installer.Root); OpenUrl(installer.Root); } catch (Exception ex) { status.Text = ex.Message; } };
        root.Children.Add(location);
        root.Children.Add(Ui.Text("Без сервера и фоновых служб. Приложения устанавливаются только по вашей команде.", UiTextRole.Secondary, UiColorRole.Muted));
        root.Padding = new Thickness(20);
        root.MaximumWidthRequest = 900;
        root.HorizontalOptions = LayoutOptions.Fill;
        Content = new ScrollView { Content = root };
        refresh.Clicked += async (_, _) => await RefreshAsync();
        cancel.Clicked += (_, _) => active?.Cancel();
        prerelease.Toggled += async (_, _) => { if (loaded) await RefreshAsync(); };
        Loaded += async (_, _) => { if (loaded || destroyed) return; loaded = true; if (x64) await RefreshAsync(); else { status.Text = "Эта версия поддерживает только Windows x64."; UpdateButtons(); } };
        UpdateButtons();
    }
    private static FlexLayout Actions(params Button[] buttons)
    {
        var layout = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Direction = Microsoft.Maui.Layouts.FlexDirection.Row };
        foreach (var button in buttons) { button.Margin = new Thickness(0, 0, 8, 6); layout.Children.Add(button); }
        return layout;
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
    private void OpenUrl(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception ex) { status.Text = ex.Message; } }
    private void UpdateButtons()
    {
        bool idle = active is null;
        refresh.IsEnabled = idle && x64; prerelease.IsEnabled = idle && x64; cancel.IsEnabled = !idle;
        foreach (var row in rows)
        {
            row.Install.IsEnabled = idle && x64 && row.Package is not null && (row.State is null || row.State.Tag != row.Package.Release.Tag);
            row.Install.Text = row.State is null ? "Установить" : "Сменить версию";
            row.Launch.IsEnabled = idle && x64 && row.State is not null;
        }
    }
    private void ReadState(AppRow row)
    {
        try { row.State = installer.ReadInstallation(row.Spec); row.Local.Text = row.State is null ? "Не установлено через LavHub" : $"Установлено: {row.State.Tag}"; }
        catch (Exception ex) { row.State = null; row.Local.Text = "Ошибка локального состояния: " + ex.Message; }
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (destroyed || active is not null || !x64) return;
        using var cts = new CancellationTokenSource(); active = cts; UpdateButtons();
        bar.IsVisible = false; busy.IsVisible = busy.IsRunning = true;
        try { await action(cts.Token); }
        catch (OperationCanceledException) { if (!destroyed) status.Text = cts.IsCancellationRequested ? "Операция отменена." : "Превышено время ожидания сети."; }
        catch (Exception ex) { if (!destroyed) status.Text = "Ошибка: " + ex.Message; }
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
                bar.IsVisible = false;
                busy.IsVisible = busy.IsRunning = false;
                UpdateButtons();
                if (closeRequested) CloseReady?.Invoke();
            }
        }
    }
    private Task RefreshAsync() => RunAsync(async token =>
    {
        status.Text = "Проверяем GitHub Releases…";
        foreach (var row in rows) { ReadState(row); row.Package = null; row.Remote.Text = "Проверка…"; }
        int errors = 0;
        try
        {
            foreach (var row in rows)
            {
                try
                {
                    row.Package = await installer.GetPackageAsync(row.Spec, prerelease.IsToggled, token);
                    token.ThrowIfCancellationRequested();
                    row.Remote.Text = row.Package is { } p ? $"Доступно: {p.Release.Tag}{(p.Release.Prerelease ? " (предварительная)" : "")} · {p.Asset.Size / 1048576.0:F1} МиБ" : "Подходящего релиза нет";
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) { errors++; row.Remote.Text = "Не удалось получить релиз: " + ex.Message; }
            }
        }
        finally { if (!destroyed) foreach (var row in rows.Where(r => r.Remote.Text == "Проверка…")) row.Remote.Text = "Проверка не завершена"; }
        status.Text = errors == 0 ? "Проверка завершена." : $"Проверка завершена с ошибками: {errors}.";
    });
    private Task InstallAsync(AppRow row) => RunAsync(async token =>
    {
        var package = row.Package; if (package is null) return;
        // Avoid switching versions while a known application executable is running.
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(row.Spec.Executable));
        try { if (processes.Length != 0) throw new InvalidOperationException($"Закройте {row.Spec.Name} перед установкой."); }
        finally { foreach (var process in processes) process.Dispose(); }
        if (row.State is not null && !await DisplayAlertAsync("Смена версии", $"Сменить {row.State.Tag} на {package.Release.Tag}? Предыдущие файлы сохранятся, но совместимость пользовательских данных при понижении версии не гарантируется.", "Продолжить", "Отмена")) return;
        token.ThrowIfCancellationRequested();
        status.Text = $"{row.Spec.Name}: получение контрольной суммы…";
        var digest = await installer.GetExpectedDigestAsync(row.Spec, package, token);
        if (digest is null && !await DisplayAlertAsync("Нет контрольной суммы", "Релиз не содержит SHA-256. Проверить целостность по опубликованной сумме невозможно. Продолжить загрузку из официального репозитория?", "Продолжить", "Отмена")) { status.Text = "Установка отменена."; return; }
        token.ThrowIfCancellationRequested();
        var progress = new Progress<ProgressInfo>(p => { if (destroyed || active is null || active.Token != token) return; status.Text = $"{row.Spec.Name}: {p.Message}"; busy.IsRunning = busy.IsVisible = p.Percent is null; bar.IsVisible = p.Percent is not null; if (p.Percent is double v) bar.Progress = Math.Clamp(v / 100, 0, 1); });
        await installer.InstallAsync(row.Spec, package, digest, progress, token);
        if (!destroyed) { ReadState(row); status.Text = $"{row.Spec.Name} {package.Release.Tag} установлен. Можно запускать."; }
    });
    private void Launch(AppRow row)
    {
        try
        {
            ReadState(row); UpdateButtons();
            if (row.State is null) throw new InvalidOperationException("Приложение не установлено.");
            var exe = installer.ResolveExecutable(row.Spec, row.State);
            Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = true });
            status.Text = $"Команда запуска {row.Spec.Name} отправлена.";
        }
        catch (Exception ex) { status.Text = "Ошибка запуска: " + ex.Message; }
    }
    private sealed class AppRow
    {
        public AppSpec Spec { get; }
        public Package? Package { get; set; }
        public Installation? State { get; set; }
        public Label Local { get; } = Ui.Text("");
        public Label Remote { get; } = Ui.Text("Не проверено", UiTextRole.Secondary, UiColorRole.Muted);
        public Button Install { get; } = Ui.Button("Установить", primary: true);
        public Button Launch { get; } = Ui.Button("Запустить");
        public Button ReleasePage { get; } = Ui.Button("GitHub");
        public Border View { get; }
        public AppRow(AppSpec spec)
        {
            Spec = spec;
            View = Ui.Card(Ui.Stack(8, Ui.Text(spec.Name, UiTextRole.SectionTitle), Ui.Text(spec.Description),
                Local, Remote, Actions(Install, Launch, ReleasePage)));
        }
    }
}
