using System.Net.Http;
using System.Net.Http.Headers;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace LavHub;

/// <summary>Fetches a bounded icon from each official repository and normalizes it to PNG on Windows.</summary>
internal sealed class AppIcons(HttpClient http)
{
    private const int MaxBytes = 2 * 1024 * 1024;
    private const uint MaxDimension = 1024;

    private static string? Source(AppSpec app) => app.Repository switch
    {
        "ivmu5/LavPulse" => "https://raw.githubusercontent.com/ivmu5/LavPulse/master/samples/LavPulse/Resources/AppIcon/appicon_mark.png",
        "ivmu5/LavOSC" => "https://raw.githubusercontent.com/ivmu5/LavOSC/master/src/LavOSC/Resources/AppIcon/lavosc.ico",
        _ => null
    };

    internal async Task<byte[]?> GetAsync(AppSpec app, CancellationToken cancellationToken)
    {
        if (Source(app) is not { } url) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/png"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/x-icon"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes) return null;
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), token)) != 0)
        {
            if (bytes.Length + read > MaxBytes) return null;
            bytes.Write(buffer, 0, read);
        }
        var data = bytes.ToArray();
        // Reject unrelated formats before handing data to the platform decoder.
        bool png = data.Length >= 8 && data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        bool ico = data.Length >= 6 && data[0] == 0 && data[1] == 0 && data[2] == 1 && data[3] == 0;
        if (!png && !ico) return null;
        using var input = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(input))
        {
            writer.WriteBytes(data);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        token.ThrowIfCancellationRequested();
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        if (decoder.PixelWidth is 0 or > MaxDimension || decoder.PixelHeight is 0 or > MaxDimension) return null;
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        token.ThrowIfCancellationRequested();
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        if (output.Size is 0 or > MaxBytes) return null;
        output.Seek(0);
        using var reader = new DataReader(output);
        await reader.LoadAsync((uint)output.Size);
        var result = new byte[(int)output.Size];
        reader.ReadBytes(result);
        token.ThrowIfCancellationRequested();
        return result;
    }
}
