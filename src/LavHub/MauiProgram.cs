using Laveyana.Maui.UI;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Themes;
using Microsoft.Maui.Hosting;

namespace LavHub;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<HubApplication>()
            .UseLaveyanaMauiUi(new UiThemeSettings
            {
                Mode = UiThemeMode.System,
                Preset = UiPalettePreset.Laveyana
            });
        builder.Services.AddLaveyanaUiCore();
        return builder.Build();
    }
}
