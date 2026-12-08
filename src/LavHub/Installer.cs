using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LavHub;

public sealed record AppSpec(string Name, string Repository, string Executable, string Description);
public sealed record Asset(string Name, long Size, [property:JsonPropertyName("browser_download_url")] string Url, string? Digest);
public sealed record Release([property:JsonPropertyName("tag_name")] string Tag, bool Draft, bool Prerelease, [property:JsonPropertyName("published_at")] DateTimeOffset? Published, Asset[] Assets);
public sealed record Package(Release Release, Asset Asset);
public sealed record Installation(string Tag, string Directory, string Executable, string Sha256);
public sealed record ProgressInfo(string Message, double? Percent = null);

public enum InstallDecision
{
    Install,
    Update,
    Current,
    NewerInstalled,
    NeedsConfirmation
}

public sealed class Installer
{
    public static readonly AppSpec[] Catalog = [
        new("LavPulse", "ivmu5/LavPulse", "Laveyana.LavPulse.exe", "Музыкальный плеер и анализатор"),
        new("LavOSC", "ivmu5/LavOSC", "Laveyana.LavOSC.exe", "Модульный приёмник OSC")];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex WindowsX64 = new(@"(?:^|[-_.])win(?:dows)?[-_.]?x64(?:[-_.]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const long MaxArchive = 2L * 1024 * 1024 * 1024;
    private const long MaxExpanded = 8L * 1024 * 1024 * 1024;
    private readonly ConcurrentDictionary<string, byte> installing = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient http;
    public string Root { get; }
    public Installer(HttpClient http, string root) { this.http = http; Root = Path.GetFullPath(root); }
    private string AppRoot(AppSpec app) => Path.Combine(Root, app.Name);
    private string StatePath(AppSpec app) => Path.Combine(AppRoot(app), "current.json");
    private static string Contained(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь выходит за пределы каталога установки.");
        return full;
    }
    public Installation? ReadInstallation(AppSpec app)
    {
        if (!File.Exists(StatePath(app))) return null;
        var state = JsonSerializer.Deserialize<Installation>(File.ReadAllText(StatePath(app)), Json) ?? throw new InvalidDataException("Некорректное состояние установки.");
        if (string.IsNullOrWhiteSpace(state.Tag)) throw new InvalidDataException("В состоянии установки отсутствует версия.");
        var exe = ResolveExecutable(app, state);
        if (!File.Exists(exe)) throw new InvalidDataException("Файл установленного приложения отсутствует.");
        return state;
    }
    public string ResolveExecutable(AppSpec app, Installation state)
    {
        var version = Contained(AppRoot(app), state.Directory);
        var exe = Contained(version, state.Executable);
        if (!string.Equals(Path.GetFileName(exe), app.Executable, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Неожиданный исполняемый файл.");
        return exe;
    }
    public static Package? SelectPackage(IEnumerable<Release> releases, bool allowPrerelease)
    {
        foreach (var release in releases.Where(r => !r.Draft && (allowPrerelease || !r.Prerelease)).OrderByDescending(r => r.Published))
        {
            var candidates = release.Assets.Where(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && WindowsX64.IsMatch(a.Name)).ToArray();
            if (candidates.Length > 1) throw new InvalidDataException($"Несколько Windows x64 архивов в {release.Tag}; автоматический выбор небезопасен.");
            if (candidates.Length == 1) return new(release, candidates[0]);
        }
        return null;
    }

    public static InstallDecision CompareVersions(string? installedTag, string availableTag)
    {
        if (installedTag is null) return InstallDecision.Install;
        if (string.Equals(installedTag, availableTag, StringComparison.Ordinal)) return InstallDecision.Current;
        var installed = ParseNumericTag(installedTag);
        var available = ParseNumericTag(availableTag);
        if (installed is null || available is null) return InstallDecision.NeedsConfirmation;
        int comparison = installed.CompareTo(available);
        return comparison switch
        {
            > 0 => InstallDecision.NewerInstalled,
            < 0 => InstallDecision.Update,
            _ => InstallDecision.Current
        };
    }

    private static Version? ParseNumericTag(string tag)
    {
        var version = tag.AsSpan();
        if (version.Length > 0 && version[0] is 'v' or 'V') version = version[1..];
        if (version.IndexOfAnyExcept("0123456789.") >= 0 || !Version.TryParse(version, out var parsed)) return null;
        return new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
    }

    public async Task<Package?> GetPackageAsync(AppSpec app, bool prerelease, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{app.Repository}/releases?per_page=100");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var releases = await JsonSerializer.DeserializeAsync<Release[]>(stream, Json, token).ConfigureAwait(false) ?? [];
        return SelectPackage(releases, prerelease);
    }
    private static Uri AssetUri(AppSpec app, Asset asset)
    {
        if (!Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort || uri.Host != "github.com" || uri.UserInfo.Length != 0 || !uri.AbsolutePath.StartsWith($"/{app.Repository}/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Неожиданный адрес файла релиза.");
        return uri;
    }
    public async Task<string?> GetExpectedDigestAsync(AppSpec app, Package package, CancellationToken token)
    {
        if (!string.IsNullOrEmpty(package.Asset.Digest))
        {
            var digest = package.Asset.Digest;
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || !IsSha(digest[7..])) throw new InvalidDataException("Некорректная контрольная сумма GitHub.");
            return digest[7..];
        }
        var sums = package.Release.Assets.SingleOrDefault(a => a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
        if (sums is null) return null;
        if (sums.Size <= 0 || sums.Size > 1024 * 1024) throw new InvalidDataException("Некорректный размер SHA256SUMS.txt.");
        using var response = await http.GetAsync(AssetUri(app, sums), HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) != 0) { if (memory.Length + read > 1024 * 1024) throw new InvalidDataException("Слишком большой файл контрольных сумм."); memory.Write(buffer, 0, read); }
        var content = System.Text.Encoding.UTF8.GetString(memory.ToArray()).TrimStart('\uFEFF');
        var matches = content.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 65 && IsSha(l[..64]) && char.IsWhiteSpace(l[64]) && l[65..].TrimStart(' ', '\t', '*').Equals(package.Asset.Name, StringComparison.Ordinal)).Select(l => l[..64]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Контрольная сумма архива отсутствует или неоднозначна.");
        return matches[0];
    }
    private static bool IsSha(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
    public async Task<Installation> InstallAsync(AppSpec app, Package package, string? expectedDigest,
        IProgress<ProgressInfo> progress, CancellationToken token, string? confirmedInstalledTag = null)
    {
        token.ThrowIfCancellationRequested();
        if (!installing.TryAdd(app.Name, 0))
            throw new InvalidOperationException($"Для {app.Name} уже выполняется установка.");
        try
        {
            var current = ReadInstallation(app);
            var decision = CompareVersions(current?.Tag, package.Release.Tag);
            if (decision == InstallDecision.Current) return current!;
            if (decision == InstallDecision.NewerInstalled)
                throw new InvalidOperationException("Установленная версия новее доступной.");
            if (decision == InstallDecision.NeedsConfirmation &&
                !string.Equals(current?.Tag, confirmedInstalledTag, StringComparison.Ordinal))
                throw new InvalidOperationException("Смену версии нужно подтвердить для текущей установки.");

            return await InstallCoreAsync(app, package, expectedDigest, progress, token).ConfigureAwait(false);
        }
        finally
        {
            installing.TryRemove(app.Name, out _);
        }
    }

    private async Task<Installation> InstallCoreAsync(AppSpec app, Package package, string? expectedDigest,
        IProgress<ProgressInfo> progress, CancellationToken token)
    {
        if (package.Asset.Size <= 0 || package.Asset.Size > MaxArchive) throw new InvalidDataException("Неподдерживаемый размер архива.");
        if (expectedDigest is not null && !IsSha(expectedDigest)) throw new InvalidDataException("Некорректный SHA-256.");
        var root = AppRoot(app);
        Directory.CreateDirectory(root);
        var work = Path.Combine(root, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var archive = Path.Combine(work, "package.zip");
        var extract = Path.Combine(work, "payload");
        string? destination = null;
        bool committed = false;
        try
        {
            using var response = await http.GetAsync(AssetUri(app, package.Asset), HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != package.Asset.Size) throw new InvalidDataException("Размер файла не совпадает с GitHub.");
            string digest;
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[128 * 1024]; long total = 0; int read; long last = -1;
                while ((read = await input.ReadAsync(buffer, token)) != 0)
                {
                    total += read; if (total > package.Asset.Size) throw new InvalidDataException("Размер загрузки превышает заявленный.");
                    hash.AppendData(buffer, 0, read); await output.WriteAsync(buffer.AsMemory(0, read), token);
                    long percent = total * 100 / package.Asset.Size;
                    if (percent != last) { progress.Report(new("Загрузка…", percent)); last = percent; }
                }
                if (total != package.Asset.Size) throw new InvalidDataException("Загрузка прервана.");
                digest = Convert.ToHexString(hash.GetHashAndReset());
            }
            if (expectedDigest is not null && !digest.Equals(expectedDigest, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA-256 не совпадает. Установка отменена.");
            progress.Report(new("Распаковка и проверка…"));
            var relativeExe = await Task.Run(() => ExtractArchive(archive, extract, app.Executable, token), token);
            token.ThrowIfCancellationRequested();
            // Version directories are immutable; the current pointer is the only commit point.
            var versionDirectory = "version-" + Guid.NewGuid().ToString("N");
            destination = Path.Combine(root, versionDirectory);
            Directory.Move(extract, destination);
            var state = new Installation(package.Release.Tag, versionDirectory, relativeExe, digest);
            var temp = Path.Combine(work, "current.json");
            File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
            token.ThrowIfCancellationRequested();
            File.Move(temp, StatePath(app), overwrite: true);
            committed = true;
            return state;
        }
        finally
        {
            if (!committed && destination is not null) TryDelete(destination);
            TryDelete(work);
        }
    }
    private static void TryDelete(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    public static string ExtractArchive(string archive, string root, string executable, CancellationToken token)
    {
        Directory.CreateDirectory(root);
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count > 50000) throw new InvalidDataException("Слишком много файлов в архиве.");
        long total = 0; var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var executables = new List<string>();
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            bool directory = name.EndsWith('/');
            var parts = name.TrimEnd('/').Split('/');
            if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ') || p.Any(c => c < 32 || "<>:\"|?*".Contains(c)) || Regex.IsMatch(p.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)$", RegexOptions.IgnoreCase))) throw new InvalidDataException("Недопустимый путь в ZIP.");
            int mode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (mode == 0xA000 || (entry.ExternalAttributes & 0x400) != 0) throw new InvalidDataException("Ссылки в архиве не поддерживаются.");
            var path = Contained(root, Path.Combine(parts));
            if (!seen.Add(path)) throw new InvalidDataException("Повторяющийся путь в ZIP.");
            if (directory) { Directory.CreateDirectory(path); continue; }
            if (entry.Length < 0 || entry.Length > MaxExpanded - total) throw new InvalidDataException("Превышен лимит распаковки.");
            total += entry.Length;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open(); using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            var buffer = new byte[64 * 1024]; long actual = 0; int read;
            while ((read = input.Read(buffer)) != 0) { token.ThrowIfCancellationRequested(); actual += read; if (actual > entry.Length) throw new InvalidDataException("Некорректный размер записи ZIP."); output.Write(buffer, 0, read); }
            if (actual != entry.Length) throw new InvalidDataException("Неполная запись ZIP.");
            if (Path.GetFileName(path).Equals(executable, StringComparison.OrdinalIgnoreCase)) executables.Add(path);
        }
        if (executables.Count != 1) throw new InvalidDataException("Исполняемый файл приложения отсутствует или неоднозначен.");
        return Path.GetRelativePath(root, executables[0]);
    }
}
