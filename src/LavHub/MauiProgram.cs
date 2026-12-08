using Laveyana.Maui.UI;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;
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
        builder.Services.AddLaveyanaResources(new UiResourceProfile(
            new UiResourceAmounts(1, 2, 1),
            groups: [new UiResourceGroup(HubPage.CatalogWork, new UiResourceAmounts(1, 2, 1))]));
        builder.Services.AddLaveyanaJobs(capacity: 8);
        return builder.Build();
    }
}
