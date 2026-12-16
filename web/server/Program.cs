using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using YTSaver.Models;
using YTSaver.Services;

var runner = new WebRunner();
var installer = new ToolInstaller(runner);
if (args.Contains("--prepare"))
{
    await installer.Prepare(true, new Progress<Transfer>(), default);
    return;
}

var builder = WebApplication.CreateBuilder(args);
var origin = builder.Configuration["SITE_ORIGIN"] ?? "https://dolente.se";
var port = int.Parse(Environment.GetEnvironmentVariable("PORT") ?? "8080");
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 2048);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origin)
    .WithMethods("POST", "GET").WithHeaders("Content-Type")));
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddFixedWindowLimiter("jobs", options =>
    {
        options.PermitLimit = 12;
        options.Window = TimeSpan.FromMinutes(1);
    });
});

var app = builder.Build();
var service = new MediaService(runner, installer);
var slot = new SemaphoreSlim(1);
var ready = new ConcurrentDictionary<string, string>();
app.UseCors();
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/file/{key}", async (HttpContext context, string key) =>
{
    if (!ready.TryRemove(key, out var file)) return Results.NotFound();
    try
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var abort = limit.Token.Register(context.Abort);
        await Results.File(file, "application/octet-stream", Path.GetFileName(file)).ExecuteAsync(context);
        return Results.Empty;
    }
    finally { Remove(Path.GetDirectoryName(file)!); }
});

app.MapPost("/save", async (HttpContext context, Request request) =>
{
    var response = context.Response;
    if (context.Request.Headers.Origin != origin) { response.StatusCode = 403; return; }
    if (request.Id == null || request.Id.Length != 11 ||
        !request.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
        request.Format is not ("MP4" or "WebM" or "MP3") ||
        request.Height is not (360 or 480 or 720 or 1080))
    {
        response.StatusCode = 400;
        return;
    }
    if (!slot.Wait(0)) { response.StatusCode = 429; return; }
    string? folder = null;
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
    timeout.CancelAfter(TimeSpan.FromMinutes(8));
    var token = timeout.Token;
    response.ContentType = "application/x-ndjson";
    response.Headers["X-Accel-Buffering"] = "no";
    async Task Send(object update)
    {
        await response.WriteAsync(JsonSerializer.Serialize(update) + "\n", context.RequestAborted);
        await response.Body.FlushAsync(context.RequestAborted);
    }
    try
    {
        if (ready.Count >= 3) { response.StatusCode = 429; return; }
        folder = Directory.CreateTempSubdirectory("ytsaver-").FullName;
        var job = new Download("https://www.youtube.com/watch?v=" + request.Id, folder,
            Enum.Parse<OutputFormat>(request.Format), request.Height);
        var progress = new Status();
        await Send(new { stage = "Connecting to YouTube…" });
        var work = service.Save(job, progress, token);
        try
        {
            while (!work.IsCompleted)
            {
                if (await Task.WhenAny(work, Task.Delay(750, token)) == work) break;
                token.ThrowIfCancellationRequested();
                if (new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)
                    .Sum(f => { try { return f.Length; } catch (IOException) { return 0L; } }) > 500_000_000)
                    timeout.Cancel();
                var current = progress.Current;
                await Send(new { stage = current.Stage, percent = current.Percent });
            }
        }
        finally
        {
            if (!work.IsCompleted) timeout.Cancel();
            await work;
        }
        var file = await work;
        var size = new FileInfo(file).Length;
        if (size is <= 0 or > 200_000_000)
        {
            await Send(new { error = "This file exceeds the download limit. Try a lower resolution." });
            return;
        }
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        ready[key] = file;
        folder = null;
        _ = Expire(key);
        await Send(new { key, size });
    }
    catch (Exception ex) when (!context.RequestAborted.IsCancellationRequested)
    {
        var reason = ex.Message.Replace(request.Id, "[video]", StringComparison.Ordinal);
        reason = System.Text.RegularExpressions.Regex.Replace(reason, @"https?://\S+", "[URL]");
        Console.Error.WriteLine("Media preparation failed ({0}): {1}", ex.GetType().Name,
            reason.ReplaceLineEndings(" ")[..Math.Min(reason.ReplaceLineEndings(" ").Length, 350)]);
        var error = ex switch
        {
            OperationCanceledException => "Processing limit reached. Try a shorter video.",
            _ when reason.Contains("CERTIFICATE_VERIFY_FAILED", StringComparison.OrdinalIgnoreCase)
                => "The server could not verify YouTube’s certificate. Please try again later.",
            _ when reason.Contains("bot", StringComparison.OrdinalIgnoreCase) || reason.Contains("sign in", StringComparison.OrdinalIgnoreCase)
                => "YouTube requires sign-in for this request. YTSaver only supports anonymous downloads.",
            _ when reason.Contains("format is not available", StringComparison.OrdinalIgnoreCase)
                => "This format is unavailable. Try a higher resolution or a different format.",
            _ when reason.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                => "YouTube took too long to respond. Please retry.",
            _ when ex.Message.Contains("403") => "YouTube declined this request. Try another public video.",
            _ => "Could not prepare this video. Check that it is public, recorded and under 10 minutes."
        };
        await Send(new { error });
    }
    finally
    {
        if (folder != null) Remove(folder);
        slot.Release();
    }
}).RequireRateLimiting("jobs");
app.Run();

async Task Expire(string key)
{
    await Task.Delay(TimeSpan.FromMinutes(3));
    if (ready.TryRemove(key, out var file)) Remove(Path.GetDirectoryName(file)!);
}

static void Remove(string folder)
{
    try { Directory.Delete(folder, true); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
}

record Request(string? Id, string? Format, int Height);
sealed class Status : IProgress<Transfer>
{
    public volatile Transfer Current = new(null, "", "", "Preparing…");
    public void Report(Transfer value) => Current = value;
}

sealed class WebRunner : ProcessRunner
{
    public override Task Run(string tool, IEnumerable<string> arguments, Action<string> output,
        CancellationToken token, string? workingDirectory = null)
    {
        if (arguments.Contains("--no-playlist"))
            arguments = ["--max-filesize", "150M", "--no-cache-dir", "--socket-timeout", "20",
                "--retries", "2", "--extractor-retries", "2", "--postprocessor-args", "ffmpeg:-threads 2",
                .. arguments.Where(a => a is not ("--compat-options" or "no-certifi"))
                    .Select(a => a == "!is_live" ? "!is_live & duration <= 600" : a)];
        return base.Run(tool, arguments, output, token, workingDirectory);
    }
}
