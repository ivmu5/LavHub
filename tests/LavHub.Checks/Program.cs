using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using LavHub;

static void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
static async Task Reject(Func<Task> action, string name) { try { await action(); } catch (InvalidDataException) { Console.WriteLine("PASS: " + name); return; } throw new Exception("FAIL: " + name); }
static async Task RejectVersion(Func<Task> action, string name) { try { await action(); } catch (InvalidOperationException) { Console.WriteLine("PASS: " + name); return; } throw new Exception("FAIL: " + name); }
static byte[] Zip(params (string Name, string Data)[] entries)
{
    using var memory = new MemoryStream();
    using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        foreach (var entry in entries) { using var writer = new StreamWriter(zip.CreateEntry(entry.Name).Open()); writer.Write(entry.Data); }
    return memory.ToArray();
}
Check(ReleaseDecision.Get(null, "v1.26.12.10") == ReleaseAction.Install, "new application installs");
Check(ReleaseDecision.Get("v1.26.12.09", "v1.26.12.10") == ReleaseAction.Update, "numeric version upgrade");
Check(ReleaseDecision.Get("1.26.12.010", "v1.26.12.10") == ReleaseAction.Current, "equivalent numeric versions");
Check(ReleaseDecision.Get("v1.26.12.10", "v1.26.12.9") == ReleaseAction.NewerInstalled, "no automatic downgrade");
Check(ReleaseDecision.Get("custom", "v1.26.12.10") == ReleaseAction.Unknown, "unknown tag is not upgraded");
Check(ReleaseDecision.Get("custom", "custom") == ReleaseAction.Current, "identical opaque tag is current");
var markdown = AppReadme.Blocks("# Title\n\nDescription\n\n" + "```text\n# Not a heading\n```\n\n## Section\n<script>literal</script>").ToArray();
Check(markdown.Count(block => block.Heading) == 2, "README headings are distinguished from fenced code");
Check(markdown.Any(block => !block.Heading && block.Text.Contains("# Not a heading")), "README preserves fenced code");
Check(markdown.Any(block => block.Text.Contains("<script>literal</script>")), "README retains HTML as literal text");
var pulse = Installer.Catalog.Single(item => item.Repository == "ivmu5/LavPulse");
var osc = Installer.Catalog.Single(item => item.Repository == "ivmu5/LavOSC");
Check(CatalogFilter.Matches(pulse, false, CatalogCategory.All, false), "all applications includes non-favorites");
Check(CatalogFilter.Matches(pulse, true, CatalogCategory.Music, true), "favorite and category filters intersect");
Check(!CatalogFilter.Matches(osc, true, CatalogCategory.Music, true), "category filters exclude unrelated favorites");
Check(!CatalogFilter.Matches(pulse, false, CatalogCategory.Music, true), "favorite filter excludes non-favorites");
Check(CatalogFilter.Matches(osc, false, CatalogCategory.Control, false), "OSC categorized as control");
var app = Installer.Catalog[0];
var now = DateTimeOffset.UtcNow;
var payload = Zip(("nested/" + app.Executable, "test executable"), ("nested/data.dll", "test dll"));
var asset = new Asset("LavPulse-win-x64.zip", payload.Length, "https://github.com/ivmu5/LavPulse/releases/download/v1/LavPulse-win-x64.zip", null);
var stable = new Release("v1", false, false, now, [asset]);
var preview = new Release("v2", false, true, now.AddMinutes(1), [asset]);
var draft = new Release("v3", true, false, now.AddMinutes(2), [asset]);
Check(Installer.SelectPackage([stable with { Assets = [asset with { Name = "LavPulse-v1.26.12.01-windows-x64.zip" }] }], false) is not null, "LavPulse published filename pattern");
Check(Installer.SelectPackage([stable with { Assets = [asset with { Name = "LavOSC-win-x64.zip" }] }], false) is not null, "LavOSC published filename pattern");
Check(Installer.SelectPackage([draft, preview, stable], false)?.Release.Tag == "v1", "stable skips previews and drafts");
Check(Installer.SelectPackage([draft, preview, stable], true)?.Release.Tag == "v2", "preview is opt-in");
Check(Installer.SelectPackage([stable with { Assets = [asset with { Name = "LavPulse-android-arm64.apk" }] }], false) is null, "non-Windows asset skipped");
await Reject(() => Task.FromResult(Installer.SelectPackage([stable with { Assets = [asset, asset with { Name = "LavPulse-windows-x64.zip" }] }], false)), "ambiguous archives rejected");
var root = Path.Combine(Path.GetTempPath(), "LavHub-checks-" + Guid.NewGuid().ToString("N"));
try
{
    Directory.CreateDirectory(root);
    using var http = new HttpClient(new FakeHttp(payload));
    var installer = new Installer(http, root);
    var digest = Convert.ToHexString(SHA256.HashData(payload));
    var state = await installer.InstallAsync(app, new(stable, asset), digest, new Progress<ProgressInfo>(), default);
    Check(File.Exists(installer.ResolveExecutable(app, state)), "nested executable installed");
    Check(installer.ReadInstallation(app) == state, "state persisted");
    await Reject(() => installer.InstallAsync(app, new(preview, asset), new string('0', 64), new Progress<ProgressInfo>(), default), "bad hash rejected");
    Check(installer.ReadInstallation(app) == state, "failed update preserves current version");
    var unchanged = await installer.InstallAsync(app, new(stable, asset), digest, new Progress<ProgressInfo>(), default);
    Check(unchanged == state, "current release leaves the active installation intact");
    var updated = await installer.InstallAsync(app, new(preview, asset), digest, new Progress<ProgressInfo>(), default);
    Check(updated.Tag == preview.Tag && File.Exists(installer.ResolveExecutable(app, state)), "update preserves the previous files");
    await RejectVersion(() => installer.InstallAsync(app, new(stable, asset), digest, new Progress<ProgressInfo>(), default, updated.Tag), "service blocks older versions even with confirmation");
    var custom = new Package(preview with { Tag = "rolling" }, asset);
    await RejectVersion(() => installer.InstallAsync(app, custom, digest, new Progress<ProgressInfo>(), default, state.Tag), "service rejects stale confirmation");
    Check(installer.ReadInstallation(app) == updated, "declined replacements preserve the active installation");
    var confirmed = await installer.InstallAsync(app, custom, digest, new Progress<ProgressInfo>(), default, updated.Tag);
    Check(confirmed.Tag == "rolling", "explicit confirmation allows an unordered replacement");
    using var delayed = new DelayedHttp(payload);
    using var delayedClient = new HttpClient(delayed);
    var other = new Installer(delayedClient, Path.Combine(root, "parallel"));
    var first = other.InstallAsync(app, new(stable, asset), digest, new Progress<ProgressInfo>(), default);
    try
    {
        await delayed.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await RejectVersion(() => other.InstallAsync(app, new(stable, asset), digest, new Progress<ProgressInfo>(), default), "service rejects overlapping installations");
    }
    finally
    {
        delayed.Release.TrySetResult();
        await first;
    }
    foreach (var name in new[] { "../escape.txt", "C:/escape.txt", "nested/CON.txt", "nested/data.dll:stream", "nested/../escape.txt" })
    {
        var zip = Path.Combine(root, "malicious.zip"); File.WriteAllBytes(zip, Zip((name, "bad")));
        await Reject(() => Task.FromResult(Installer.ExtractArchive(zip, Path.Combine(root, Guid.NewGuid().ToString("N")), app.Executable, default)), "reject " + name);
    }
    var ambiguous = Path.Combine(root, "ambiguous.zip"); File.WriteAllBytes(ambiguous, Zip(("a/"+app.Executable,"a"),("b/"+app.Executable,"b")));
    await Reject(() => Task.FromResult(Installer.ExtractArchive(ambiguous, Path.Combine(root, "ambiguous"), app.Executable, default)), "ambiguous executable rejected");
    var missing = Path.Combine(root, "missing.zip"); File.WriteAllBytes(missing, Zip(("readme.txt","a")));
    await Reject(() => Task.FromResult(Installer.ExtractArchive(missing, Path.Combine(root, "missing"), app.Executable, default)), "missing executable rejected");
    Check(!Directory.EnumerateDirectories(Path.Combine(root, app.Name), ".stage-*").Any(), "temporary directories cleaned");
}
finally { Directory.Delete(root, true); }
Console.WriteLine("All checks passed.");
sealed class FakeHttp(byte[] data) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
}
sealed class DelayedHttp(byte[] data) : HttpMessageHandler
{
    internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Started.TrySetResult();
        await Release.Task.WaitAsync(token);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    }
}
