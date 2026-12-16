using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Streamlet.Services;

static class InstallerTests
{
    public static async Task Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("Streamlet tests ");
        using var server = new Releases();
        using var client = new HttpClient(server);
        var tools = new ToolInstaller(new FixtureRunner(), root.FullName, client);
        var progress = new Reporter();
        async Task Reject(string name)
        {
            try { await tools.Prepare(false, progress, default); throw new Exception(name); }
            catch (IOException) { check(root.GetDirectories().Length == 0, name); }
        }
        try
        {
            server.Redirect = true;
            await Reject("reject redirects outside GitHub");
            server.Redirect = false;
            server.Corrupt = true;
            await Reject("reject wrong SHA-256 and clean staging");
            server.Corrupt = false;
            var first = await tools.Prepare(false, progress, default);
            check(File.Exists(first.Downloader) && File.Exists(first.Runtime) && first.Converter == null,
                "retry installs preview dependencies only");
            var count = server.Count;
            await tools.Prepare(false, progress, default);
            check(server.Count == count, "reuse verified installation offline");
            void Expire()
            {
                var path = Path.Combine(root.FullName, "yt-dlp.json");
                var json = JsonNode.Parse(File.ReadAllText(path))!;
                json["Checked"] = DateTime.UtcNow.AddDays(-2);
                File.WriteAllText(path, json.ToJsonString());
            }
            Expire();
            server.Version++;
            server.Corrupt = true;
            var fallback = await tools.Prepare(false, progress, default);
            check(fallback == first && File.Exists(first.Downloader), "failed update preserves verified version");
            server.Corrupt = false;
            var next = await tools.Prepare(false, progress, default);
            check(next.Downloader != first.Downloader && next.Runtime == first.Runtime, "automatic daily update");
            File.Delete(next.Runtime);
            var fixedTools = await tools.Prepare(false, progress, default);
            check(File.Exists(fixedTools.Runtime) && fixedTools.Runtime != next.Runtime, "automatic repair");
            Expire();
            using var cancel = new CancellationTokenSource();
            server.Cancel = cancel;
            server.Version++;
            try { await tools.Prepare(false, progress, cancel.Token); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { check(File.Exists(next.Downloader), "cancel during update"); }
        }
        finally { root.Delete(true); }
    }

    private sealed class Releases : HttpMessageHandler
    {
        public int Count, Version;
        public bool Corrupt, Redirect;
        public CancellationTokenSource? Cancel;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            var uri = request.RequestUri!;
            var deno = uri.AbsolutePath.Contains("denoland");
            var repo = deno ? "denoland/deno" : "yt-dlp/yt-dlp";
            var windows = OperatingSystem.IsWindows();
            var name = deno ? (windows ? "deno-x86_64-pc-windows-msvc.zip" : "deno-x86_64-unknown-linux-gnu.zip")
                : windows ? "yt-dlp.exe" : "yt-dlp_linux";
            byte[] data = [(byte)Version, 1, 2];
            if (deno)
            {
                using var buffer = new MemoryStream();
                using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
                {
                    var entry = zip.CreateEntry(windows ? "deno.exe" : "deno");
                    entry.LastWriteTime = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var file = entry.Open();
                    file.Write(data);
                }
                data = buffer.ToArray();
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (uri.Host == "api.github.com")
            {
                var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(data));
                var asset = new { name, size = data.Length, digest, browser_download_url = $"https://github.com/{repo}/releases/download/v1/{name}" };
                response.Content = JsonContent.Create(new { tag_name = "v1", assets = new[] { asset } });
            }
            else if (Redirect)
            {
                response.StatusCode = HttpStatusCode.Redirect;
                response.Headers.Location = new Uri("https://example.com/tool");
            }
            else
            {
                Cancel?.Cancel();
                if (Corrupt) data[0]++;
                response.Content = new ByteArrayContent(data);
            }
            return Task.FromResult(response);
        }
    }
}
