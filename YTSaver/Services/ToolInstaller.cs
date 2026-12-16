using System.Security.Cryptography;
using System.Text.Json;
using Joveler.Compression.XZ;
using System.Formats.Tar;
using System.IO.Compression;
using YTSaver.Models;

namespace YTSaver.Services;

public interface IToolInstaller
{
    Task<(string Downloader, string Runtime, string? Converter)> Prepare(bool download,
        IProgress<Transfer> progress, CancellationToken token);
}

public sealed class ToolInstaller : IToolInstaller
{
    private static readonly Lazy<bool> Xz = new(() =>
    {
        var native = Path.Combine(AppContext.BaseDirectory, "liblzma.so");
        if (!File.Exists(native))
            native = Path.Combine(AppContext.BaseDirectory, "runtimes", "linux-x64", "native", "liblzma.so");
        XZInit.GlobalInit(native);
        return true;
    });

    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly string root;
    private readonly string? legacy;
    private readonly HttpClient client;
    private readonly ProcessRunner runner;
    private static readonly bool Windows = OperatingSystem.IsWindows();
    private static string Exe(string name) => Windows ? name + ".exe" : name;
    private record Package(string Name, string Repository, string Asset, string[] Files);
    private record Receipt(Guid Folder, string Digest, Dictionary<string, string> Hashes, DateTime Checked);
    private static readonly Package Downloader = new("yt-dlp", "yt-dlp/yt-dlp",
        Windows ? "yt-dlp.exe" : "yt-dlp_linux", ["yt-dlp"]);
    private static readonly Package Runtime = new("Deno", "denoland/deno",
        Windows ? "deno-x86_64-pc-windows-msvc.zip" : "deno-x86_64-unknown-linux-gnu.zip", ["deno"]);
    private static readonly Package Converter = new("FFmpeg", "FFmpeg-Builds/FFmpeg-Builds",
        Windows ? "-win64-gpl.zip" : "-linux64-gpl.tar.xz", ["ffmpeg", "ffprobe"]);

    public ToolInstaller(ProcessRunner runner, string? directory = null, HttpClient? client = null)
    {
        this.runner = runner;
        this.client = client ?? Client;
        root = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "YTSaver", "tools");
        if (directory == null)
            legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Streamlet", "tools");
        if (!Path.IsPathFullyQualified(root)) throw new IOException("No local application directory available.");
    }

    public async Task<(string Downloader, string Runtime, string? Converter)> Prepare(bool download,
        IProgress<Transfer> progress, CancellationToken token)
    {
        if (legacy != null && !Directory.Exists(root) && File.Exists(Path.Combine(legacy, ".lock"))
            && File.Exists(Path.Combine(legacy, "yt-dlp.json")))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(root)!);
                Directory.Move(legacy, root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Directory.CreateDirectory(root);
        using var handle = new FileStream(Path.Combine(root, ".lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        foreach (var staging in Directory.EnumerateDirectories(root, "*.partial"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(staging), "N", out _)) Remove(staging);
        var yt = await Ensure(Downloader, progress, token);
        var deno = await Ensure(Runtime, progress, token);
        var ff = download ? await Ensure(Converter, progress, token) : null;
        progress.Report(new(null, "", "", download ? "Preparing download…" : "Loading video…"));
        return (Path.Combine(yt, Exe("yt-dlp")), Path.Combine(deno, Exe("deno")), ff);
    }

    private static async Task<string> Hash(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
    }

    private async Task<Receipt?> Read(string path, Package package, CancellationToken token)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var receipt = JsonSerializer.Deserialize<Receipt>(await File.ReadAllTextAsync(path, token));
            if (receipt?.Hashes == null) return null;
            foreach (var name in package.Files)
            {
                var file = Path.Combine(root, receipt.Folder.ToString("N"), Exe(name));
                if (!File.Exists(file) || !receipt.Hashes.TryGetValue(name, out var hash)
                    || hash != await Hash(file, token)) return null;
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
            return receipt;
        }
        catch (JsonException) { return null; }
    }

    private async Task<string> Ensure(Package package, IProgress<Transfer> progress, CancellationToken token)
    {
        void Report(string stage, double? percent = null) => progress.Report(new(percent, "", "", stage));
        var path = Path.Combine(root, package.Name + ".json");
        Report($"Checking {package.Name}…");
        var old = await Read(path, package, token);
        var previous = old == null ? null : Path.Combine(root, old.Folder.ToString("N"));
        if (old != null && (package != Downloader || DateTime.UtcNow - old.Checked < TimeSpan.FromDays(1)))
            return previous!;

        var id = Guid.NewGuid();
        var final = Path.Combine(root, id.ToString("N"));
        var directory = final + ".partial";
        var temp = directory + ".tmp";
        var committed = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        try
        {
            if (old != null) Report("Checking for yt-dlp updates…");
            using var response = await Get(new($"https://api.github.com/repos/{package.Repository}/releases/latest"), ct);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var release = json.RootElement;
            var asset = release.GetProperty("assets").EnumerateArray().Single(a =>
            {
                var file = a.GetProperty("name").GetString()!;
                return package == Converter ? (file.StartsWith("ffmpeg-N-", StringComparison.Ordinal)
                    || file == "ffmpeg-master-latest" + package.Asset)
                    && file.EndsWith(package.Asset, StringComparison.Ordinal) : file == package.Asset;
            });
            var digest = asset.GetProperty("digest").GetString();
            if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal))
                throw new InvalidDataException("Missing SHA-256 digest.");
            if (old?.Digest == digest)
            {
                Commit(old with { Checked = DateTime.UtcNow });
                return previous!;
            }

            var name = asset.GetProperty("name").GetString()!;
            var tag = release.GetProperty("tag_name").GetString();
            var url = $"https://github.com/{package.Repository}/releases/download/{tag}/{name}";
            if (asset.GetProperty("browser_download_url").GetString() != url)
                throw new InvalidDataException("Unexpected release URL.");
            Directory.CreateDirectory(directory);
            var archive = Path.Combine(directory, "asset");
            var action = (old == null ? "Installing " : "Updating ") + package.Name;
            Report(action, 0);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            await Fetch(new(url), archive, asset.GetProperty("size").GetInt64(), p => Report(action, p), ct);
            Report($"Verifying {package.Name}…");
            if ("sha256:" + await Hash(archive, ct) != digest)
                throw new InvalidDataException("SHA-256 mismatch.");
            Report($"Setting up {package.Name}…");
            if (package == Downloader) File.Move(archive, Path.Combine(directory, Exe("yt-dlp")));
            else
            {
                Extract(archive, directory, package, ct);
                File.Delete(archive);
            }
            var hashes = new Dictionary<string, string>();
            foreach (var tool in package.Files)
            {
                var file = Path.Combine(directory, Exe(tool));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                hashes[tool] = await Hash(file, ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                await runner.Run(file, [package == Converter ? "-version" : "--version"], _ => { }, ct, directory);
            }
            ct.ThrowIfCancellationRequested();
            Directory.Move(directory, final);
            directory = final;
            Commit(new(id, digest, hashes, DateTime.UtcNow));
            committed = true;
            if (previous != null) Remove(previous);
            return directory;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            if (previous != null)
            {
                Report("Update unavailable. Using verified yt-dlp.");
                return previous;
            }
            var reason = ex is OperationCanceledException ? "Connection timed out." :
                ex is HttpRequestException ? "Check your connection or try again later." : ex.Message;
            throw new IOException($"Could not set up {package.Name}. {reason}", ex);
        }
        finally
        {
            if (!committed) Remove(directory);
            try { File.Delete(temp); } catch (IOException) { }
        }

        void Commit(Receipt receipt)
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(receipt));
            File.Move(temp, path, true);
        }
    }

    private static void Remove(string directory)
    {
        try { Directory.Delete(directory, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task<HttpResponseMessage> Get(Uri url, CancellationToken token)
    {
        for (var i = 0; i < 5; i++)
        {
            if (url.Scheme != "https" || !url.IsDefaultPort || url.Host is not
                ("api.github.com" or "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("Unexpected download host.");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("YTSaver/1.1");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location == null)
                    response.EnsureSuccessStatusCode();
                url = new Uri(url, response.Headers.Location!);
            }
        }
        throw new InvalidDataException("Too many redirects.");
    }

    private async Task Fetch(Uri url, string path, long size, Action<double> report, CancellationToken token)
    {
        if (size is <= 0 or > 600_000_000) throw new InvalidDataException("Unexpected download size.");
        using var response = await Get(url, token);
        using var input = await response.Content.ReadAsStreamAsync(token);
        using var output = File.Create(path);
        var buffer = new byte[131072];
        long total = 0, last = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            total += count;
            if (total > size) throw new InvalidDataException("Download too large.");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            var percent = total * 100 / size;
            if (percent != last) report(last = percent);
        }
        if (total != size) throw new InvalidDataException("Incomplete download.");
    }

    private static void Extract(string archive, string directory, Package package, CancellationToken token)
    {
        var pending = package.Files.Select(Exe).ToHashSet();
        if (package == Converter) pending.Add("LICENSE.txt");
        using var stream = File.OpenRead(archive);
        if (package.Asset.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var zip = new ZipArchive(stream);
            foreach (var entry in zip.Entries)
            {
                if (!pending.Contains(entry.Name)) continue;
                using var input = entry.Open();
                Write(entry.Name, entry.Length, input);
            }
        }
        else
        {
            _ = Xz.Value;
            using var xz = new XZStream(stream, new XZDecompressOptions());
            using var tar = new TarReader(xz);
            while (tar.GetNextEntry() is { } entry)
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry.Name);
                if (pending.Contains(name) && entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile
                    && entry.DataStream != null) Write(name, entry.Length, entry.DataStream);
                if (pending.Count == 0) break;
            }
        }
        if (pending.Count > 0) throw new InvalidDataException("Incomplete release archive.");

        void Write(string name, long size, Stream input)
        {
            if (size is <= 0 or > 650_000_000) throw new InvalidDataException("Unexpected file size.");
            using var output = File.Create(Path.Combine(directory, name));
            var buffer = new byte[131072];
            int count;
            while ((count = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if (output.Length + count > size) throw new InvalidDataException("File too large.");
                output.Write(buffer, 0, count);
            }
            if (output.Length != size) throw new InvalidDataException("Incomplete file.");
            pending.Remove(name);
        }
    }
}
