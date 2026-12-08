using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace LavHub;

/// <summary>Fetches a bounded UTF-8 README from an official catalog repository.
/// The native viewer displays headings and text, never executes HTML or scripts.</summary>
internal sealed class AppReadme(HttpClient http)
{
    private const int MaxBytes = 512 * 1024;
    internal async Task<string?> GetAsync(AppSpec app, CancellationToken cancellationToken)
    {
        if (!Installer.Catalog.Any(candidate => candidate.Repository == app.Repository))
            throw new ArgumentException("Unknown catalog repository.", nameof(app));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        foreach (var name in new[] { "README.ru.md", "README.md" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://raw.githubusercontent.com/{app.Repository}/master/{name}");
            request.Headers.Accept.Clear();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) continue;
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException("README слишком большой.");
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > MaxBytes) throw new InvalidDataException("README слишком большой.");
                output.Write(buffer, 0, count);
            }
            return new UTF8Encoding(false, true).GetString(output.ToArray()).TrimStart('\uFEFF');
        }
        return null;
    }

    internal static IEnumerable<(bool Heading, string Text)> Blocks(string source)
    {
        // Keep the text lossless for unsupported Markdown constructs, including
        // tables, code, links and HTML. Only ATX headings receive special styling.
        using var reader = new StringReader(source);
        var paragraph = new StringBuilder();
        bool fenced = false;
        int blocks = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (blocks >= 399)
            {
                paragraph.AppendLine(line);
                paragraph.Append(reader.ReadToEnd());
                break;
            }
            bool fence = line.TrimStart().StartsWith("```", StringComparison.Ordinal) ||
                         line.TrimStart().StartsWith("~~~", StringComparison.Ordinal);
            int level = 0;
            while (level < line.Length && level < 6 && line[level] == '#') level++;
            bool heading = !fenced && level > 0 && level < line.Length && line[level] == ' ';
            if (heading || !fenced && string.IsNullOrWhiteSpace(line))
            {
                if (paragraph.Length > 0)
                {
                    blocks++;
                    yield return (false, paragraph.ToString().TrimEnd());
                    paragraph.Clear();
                }
                if (heading)
                {
                    blocks++;
                    yield return (true, line[(level + 1)..]);
                }
            }
            else paragraph.AppendLine(line);
            if (fence) fenced = !fenced;
        }
        if (paragraph.Length > 0) yield return (false, paragraph.ToString().TrimEnd());
    }
}
