using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using YTSaver;
using YTSaver.Models;
using YTSaver.Services;
using YTSaver.ViewModels;
using YTSaver.Views;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine("PASS  " + name);
}

if (args.Contains("--fixture-tools"))
{
    var tools = await new ToolInstaller(new()).Prepare(true, new Reporter(), default);
    Console.WriteLine(tools.Converter);
    return;
}

if (args.Contains("--setup"))
{
    var tools = await new ToolInstaller(new()).Prepare(true, new Progress<Transfer>(p => Console.WriteLine($"{p.Stage} {p.Percent}")), default);
    Console.WriteLine(tools);
    return;
}

await InstallerTests.Run(Check);

const string link = "https://www.youtube.com/watch?v=abcdefghijk";
Check(YouTube.Normalize("youtu.be/abcdefghijk?t=42") == link &&
      YouTube.Normalize(link + "&list=abc") == link &&
      YouTube.Normalize("youtube.com/shorts/abcdefghijk") == link, "single-video URLs");
try { YouTube.Normalize("https://youtube.com.example.org/watch?v=abcdefghijk"); throw new Exception(); }
catch (ArgumentException) { Check(true, "reject unrelated hosts"); }

var video = Video.Parse("""
    {"title":"Test","duration":3671,"formats":[{"vcodec":"none","height":1080},
    {"vcodec":"vp9","height":720},{"vcodec":"vp9","height":360},{"vcodec":"av1","height":720}]}
    """);
Check(video.Heights.SequenceEqual([720,360]) && video.Duration == "1:01:11", "metadata and resolutions");
Check(MediaService.ParseProgress("transfer| 34.2%| 2MiB/s|00:08") is
    { Percent: 34.2, Speed: "2MiB/s", Eta: "00:08" }, "progress");
Check(MediaService.ParseProgress("transfer| N/A| N/A|Unknown")?.Percent == null, "unknown total");
Check(MediaService.Options(new(link, "", OutputFormat.WebM, 720)).Contains("bv[height<=720]+ba/b[height<=720]"),
    "quality cap");

using (var vm = new MainViewModel(new(new FixtureRunner(), new FixtureInstaller())) { Url = link })
{
    Check(vm.CanSave, "download available before preview");
    await vm.Run(false);
    Check(vm.Ready && vm.Qualities.Length == 2, "preview enables download");
    vm.Url = "invalid";
    Check(!vm.Ready, "editing URL clears preview");
    await vm.Run(false);
    Check(vm.Failed && !vm.Busy, "invalid input restores controls");
}

using (var vm = new MainViewModel(new(new FixtureRunner(), new RetryInstaller())) { Url = link })
{
    await vm.Run(false);
    Check(vm.Failed && vm.CanSave && vm.ActionText == "Retry", "setup error offers retry");
    vm.Save.Execute(null);
    await vm.Current;
    Check(vm.Ready && !vm.Failed && vm.ActionText == "Download", "retry resumes preview");
}

if (args.Contains("--media"))
{
    var runner = new ProcessRunner();
    var service = new MediaService(runner);
    var converter = (await new ToolInstaller(runner).Prepare(true, new Reporter(), default)).Converter!;
    var folder = Directory.CreateTempSubdirectory("YTSaver test ");
    const string source = "http://127.0.0.1:18381/demo.mp4";
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var info = await service.Inspect(source, timeout.Token);
        Check(info.Title.Contains("demo"), "real metadata process");
        foreach (var format in Enum.GetValues<OutputFormat>())
        {
            var progress = new Reporter();
            var path = await service.Save(new(source, folder.FullName, format, null), progress, timeout.Token);
            var streams = new List<string>();
            await runner.Run(Path.Combine(converter, "ffprobe"), ["-v", "error", "-show_entries", "stream=codec_type",
                "-of", "csv=p=0", path], streams.Add, timeout.Token);
            Check(streams.Contains("audio") && streams.Contains("video") == (format != OutputFormat.MP3)
                && progress.Reported, "download and probe " + format);
        }
        try
        {
            await service.Save(new(source, folder.FullName, OutputFormat.MP4, null), new Reporter(), timeout.Token);
            throw new Exception("Replaced existing file");
        }
        catch (IOException) { Check(folder.GetFiles().Length == 3 && folder.GetDirectories().Length == 0, "collision cleanup"); }
        using var cancel = new CancellationTokenSource(400);
        try
        {
            await runner.Run(Path.Combine(converter, "ffmpeg"), ["-re", "-f", "lavfi", "-i", "sine", "-t", "10", "-f", "null", "-"],
                _ => { }, cancel.Token);
            throw new Exception("Process did not cancel");
        }
        catch (OperationCanceledException) { Check(true, "cancel running process"); }
    }
    finally { folder.Delete(true); }
}

if (Environment.GetEnvironmentVariable("YTSAVER_TEST_URL") is { Length: > 0 } url)
{
    var service = new MediaService(new ProcessRunner());
    var source = YouTube.Normalize(url);
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    var info = await service.Inspect(source, timeout.Token);
    Check(info.Title.Length > 0 && info.Heights.Length > 0, "YouTube preview");
    var folder = Directory.CreateTempSubdirectory("YTSaver-live-");
    try
    {
        var path = await service.Save(new(source, folder.FullName, OutputFormat.MP4, info.Heights.Min()),
            new Reporter(), timeout.Token);
        Check(new FileInfo(path).Length > 0, "YouTube MP4");
    }
    finally { folder.Delete(true); }
}

AppBuilder.Configure<App>().UseSkia().WithInterFont()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
var window = new MainWindow();
window.Show();
Check(window.Title == "YTSaver" && typeof(App).Assembly.GetName().Name == "YTSaver", "application name");
foreach (var width in new[] { 700, 420 })
{
    window.Width = width;
    using var frame = window.CaptureRenderedFrame();
    var formats = window.FindControl<ListBox>("Formats")!;
    Check(formats.ItemCount == 3 && formats.ContainerFromIndex(2)!.Bounds.Right <= formats.Bounds.Width + 1,
        $"format choices at {width}px");
    Check(frame != null && window.FindControl<TextBox>("Link")!.Bounds.Width > 100, $"window at {width}px");
}
window.FindControl<ListBox>("Formats")!.SelectedIndex = 2;
Check(window.DataContext is MainViewModel { VideoMode: false }, "MP3 selection binding");
window.FindControl<ListBox>("Formats")!.SelectedIndex = 1;
Check(window.DataContext is MainViewModel { VideoMode: true, Format: OutputFormat.WebM }, "WebM selection binding");
window.Close();

sealed class FixtureRunner : ProcessRunner
{
    public override Task Run(string tool, IEnumerable<string> arguments, Action<string> output, CancellationToken token, string? workingDirectory = null)
    {
        output("""{"title":"Test","formats":[{"vcodec":"vp9","height":720}]}""");
        return Task.CompletedTask;
    }
}

sealed class Reporter : IProgress<Transfer>
{
    public bool Reported { get; private set; }
    public void Report(Transfer value) => Reported |= value.Percent != null;
}

sealed class FixtureInstaller : IToolInstaller
{
    public Task<(string, string, string?)> Prepare(bool download, IProgress<Transfer> progress, CancellationToken token)
        => Task.FromResult<(string, string, string?)>(("yt-dlp", "deno", "ffmpeg"));
}

sealed class RetryInstaller : IToolInstaller
{
    private bool failed;
    public Task<(string, string, string?)> Prepare(bool download, IProgress<Transfer> progress, CancellationToken token)
    {
        if (!failed)
        {
            failed = true;
            throw new IOException("Download interrupted");
        }
        return new FixtureInstaller().Prepare(download, progress, token);
    }
}
