using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Media.Imaging;
using Streamlet.Models;
using Streamlet.Services;

namespace Streamlet.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(6) };
    private readonly MediaService media;
    private CancellationTokenSource? active;
    private string? inspected;
    private string url = "";
    private OutputFormat format;
    private int quality;
    private Video? video;
    private string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public MainViewModel(MediaService media)
    {
        this.media = media;
        Preview = new Command(() => Run(false));
        Save = new Command(() => Run(!Failed || retryDownload));
        Cancel = new Command(() => { Stop(); return Task.CompletedTask; });
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public ICommand Preview { get; }
    public ICommand Save { get; }
    public ICommand Cancel { get; }
    public bool Busy => active != null;
    private bool retryDownload;
    public string ActionText => Failed ? "Retry" : "Download";
    public bool CanSave => !Busy && (Failed || !string.IsNullOrWhiteSpace(url));
    public bool Ready => inspected != null && !Busy;
    public bool VideoMode => Format != OutputFormat.MP3;
    public OutputFormat[] Formats { get; } = Enum.GetValues<OutputFormat>();
    public string[] Qualities { get; private set; } = ["Best available"];
    public string Title => video?.Title ?? "Video preview";
    public string Duration => video?.Duration ?? "Enter a link and select Preview";
    public Bitmap? Thumbnail { get; private set; }
    public string Status { get; private set; } = "";
    public string Details { get; private set; } = "";
    public bool Failed { get; private set; }
    public double Percent { get; private set; }
    public bool Waiting { get; private set; }
    public string Url
    {
        get => url;
        set
        {
            if (url == value || Busy) return;
            url = value;
            inspected = null;
            video = null;
            Thumbnail?.Dispose();
            Thumbnail = null;
            quality = 0;
            Qualities = ["Best available"];
            Reset();
            Refresh();
        }
    }

    public string Folder
    {
        get => folder;
        set { folder = value; Refresh(); }
    }

    public OutputFormat Format
    {
        get => format;
        set { if (format != value) { format = value; Refresh(); } }
    }

    public int Quality
    {
        get => quality;
        set { if (value >= 0 && value < Qualities.Length) quality = value; }
    }

    private void Reset()
    {
        Status = Details = "";
        Percent = 0;
        Failed = false;
    }

    public Task Current { get; private set; } = Task.CompletedTask;

    public Task Run(bool download)
    {
        if (Busy || (download && !CanSave)) return Current;
        Current = Execute(download);
        return Current;
    }

    private async Task Execute(bool download)
    {
        retryDownload = download;
        using var operation = new CancellationTokenSource();
        active = operation;
        var token = operation.Token;
        Reset();
        Waiting = true;
        Status = download ? "Preparing download…" : "Loading video…";
        Refresh();
        try
        {
            var progress = new Progress<Transfer>(p =>
            {
                if (active != operation || token.IsCancellationRequested) return;
                Waiting = p.Percent == null;
                Percent = p.Percent ?? 0;
                Status = Waiting ? p.Stage : $"{p.Stage}  {Percent:0.#}%";
                Details = string.Join("   ·   ", new[] { p.Speed, p.Eta == "" ? "" : $"{p.Eta} left" }
                    .Where(s => s.Length > 0));
                Refresh();
            });
            if (!download)
            {
                var link = YouTube.Normalize(url);
                var info = await Task.Run(() => media.Inspect(link, token, progress), token);
                token.ThrowIfCancellationRequested();
                video = info;
                inspected = link;
                Qualities = ["Best available", .. info.Heights.Select(h => $"Up to {h}p")];
                Refresh();
                Thumbnail = await LoadThumbnail(info.Thumbnail, token);
                token.ThrowIfCancellationRequested();
                Status = "Ready to download";
            }
            else
            {
                var request = new Download(inspected ?? YouTube.Normalize(url), Folder, Format,
                    quality == 0 || !VideoMode ? null : video!.Heights[quality - 1]);
                var path = await Task.Run(() => media.Save(request, progress, token), token);
                Percent = 100;
                Status = "Saved " + Path.GetFileName(path);
            }
        }
        catch (OperationCanceledException) { Status = "Cancelled"; Percent = 0; }
        catch (Exception ex) { Failed = true; Status = ex.Message; Percent = 0; }
        finally
        {
            active = null;
            Waiting = false;
            Details = "";
            Refresh();
        }
    }

    private static async Task<Bitmap?> LoadThumbnail(string? address, CancellationToken token)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || !uri.Host.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var bytes = await Client.GetByteArrayAsync(uri, token);
            return await Task.Run(() => Bitmap.DecodeToWidth(new MemoryStream(bytes), 400), token);
        }
        catch (Exception) when (!token.IsCancellationRequested) { return null; }
    }

    public void ShowError(string message) { retryDownload = inspected != null; Status = message; Failed = true; Refresh(); }
    public void Stop() => active?.Cancel();
    public void Dispose() { Stop(); Thumbnail?.Dispose(); }

    private sealed class Command(Func<Task> action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter) => await action();
    }
}
