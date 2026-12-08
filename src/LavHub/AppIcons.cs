using System.Net.Http;
using Laveyana.Maui.UI.Images;
using Microsoft.Maui.Controls;

namespace LavHub;

internal sealed class AppIcons(HttpClient http)
{
    private readonly UiRemoteImageCache cache = new(http);

    internal Task<ImageSource?> GetAsync(AppSpec app, CancellationToken cancellationToken)
    {
        string? url = app.Repository switch
        {
            "ivmu5/LavPulse" => "https://raw.githubusercontent.com/ivmu5/LavPulse/master/samples/LavPulse/Resources/AppIcon/appicon_mark.png",
            "ivmu5/LavOSC" => "https://raw.githubusercontent.com/ivmu5/LavOSC/master/src/LavOSC/Resources/AppIcon/lavosc.ico",
            _ => null
        };
        return url is null ? Task.FromResult<ImageSource?>(null) : cache.TryLoadAsync(new Uri(url), cancellationToken);
    }
}
