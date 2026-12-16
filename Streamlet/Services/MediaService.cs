using System.Globalization;
using Streamlet.Models;

namespace Streamlet.Services;

public class MediaService(ProcessRunner runner, IToolInstaller? installer = null)
{
    private readonly IToolInstaller tools = installer ?? new ToolInstaller(runner);
    private static readonly string[] Common =
        ["--ignore-config", "--no-plugin-dirs", "--compat-options", "no-certifi", "--no-playlist", "--match-filter", "!is_live", "--no-color", "--encoding", "utf-8", "--no-warnings"];

    public async Task<Video> Inspect(string url, CancellationToken token, IProgress<Transfer>? progress = null)
    {
        string json = "";
        var paths = await tools.Prepare(false, progress ?? new Progress<Transfer>(), token);
        await runner.Run(paths.Downloader, [.. Common, "--no-js-runtimes", "--js-runtimes",
            "deno:" + paths.Runtime, "--dump-single-json", "--skip-download", "--", url],
            line => json = line, token);
        try { return Video.Parse(json); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException)
        {
            throw new InvalidOperationException("Could not read video details. Please retry.", ex);
        }
    }

    public static string[] Options(Download job)
    {
        if (job.Format == OutputFormat.MP3)
            return ["-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0"];

        var ext = job.Format.ToString().ToLowerInvariant();
        var cap = job.Height is int h ? $"[height<={h}]" : "";
        return ["-f", $"bv{cap}+ba/b{cap}", "-S", $"res,ext:{ext}:{(ext == "mp4" ? "m4a" : "webm")}",
            "--merge-output-format", ext + "/mkv", "--recode-video", ext];
    }

    public static Transfer? ParseProgress(string line)
    {
        if (line == "processing") return new(null, "", "", "Processing media…");
        var fields = line.Split('|', StringSplitOptions.TrimEntries);
        if (fields.Length != 4 || fields[0] != "transfer") return null;
        double? percent = double.TryParse(fields[1].TrimEnd('%'), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, 0, 100) : null;
        return new(percent, fields[2] == "N/A" ? "" : fields[2],
            fields[3] is "NA" or "Unknown" ? "" : fields[3], "Downloading");
    }

    public async Task<string> Save(Download job, IProgress<Transfer> progress, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(job.Folder))
            throw new ArgumentException("Choose a destination folder with an absolute path.");
        var paths = await tools.Prepare(true, progress, token);
        var work = Directory.CreateDirectory(Path.Combine(job.Folder, ".streamlet-" + Guid.NewGuid().ToString("N")));
        try
        {
            string? file = null;
            await runner.Run(paths.Downloader, [.. Common, "--no-js-runtimes", "--js-runtimes",
                "deno:" + paths.Runtime, "--ffmpeg-location", paths.Converter!, .. Options(job), "--windows-filenames",
                "-o", "%(title).100B [%(id)s].%(ext)s",
                "--newline", "--no-simulate", "--progress", "--progress-delta", "0.25",
                "--progress-template", "download:transfer|%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
                "--progress-template", "postprocess:processing",
                "--print", "after_move:result|%(filepath)s", "--", job.Url], line =>
            {
                if (line.StartsWith("result|")) file = line[7..];
                else if (ParseProgress(line) is { } update) progress.Report(update);
            }, token, work.FullName);

            token.ThrowIfCancellationRequested();
            if (file == null || !File.Exists(file) || !string.Equals(Path.GetExtension(file),
                "." + job.Format, StringComparison.OrdinalIgnoreCase))
                throw new IOException("No finished file in the selected format. Check FFmpeg and try again.");
            var target = Path.Combine(job.Folder, Path.GetFileName(file));
            if (File.Exists(target)) throw new IOException("This file already exists. Choose another folder.");
            File.Move(file, target);
            return target;
        }
        finally
        {
            try { work.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
