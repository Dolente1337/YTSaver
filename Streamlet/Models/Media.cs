using System.Text.Json;
using System.Text.RegularExpressions;

namespace Streamlet.Models;

public enum OutputFormat { MP4, WebM, MP3 }

public record Video(string Title, string Duration, string? Thumbnail, int[] Heights)
{
    public static Video Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.TryGetProperty("is_live", out var live) && live.ValueKind == JsonValueKind.True)
            throw new InvalidOperationException("Live streams are not supported. Try a recorded video.");

        var duration = "Unknown duration";
        if (root.TryGetProperty("duration", out var seconds) && seconds.ValueKind == JsonValueKind.Number)
        {
            var time = TimeSpan.FromSeconds(Math.Round(seconds.GetDouble()));
            duration = time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
                : $"{time.Minutes}:{time.Seconds:00}";
        }

        var heights = root.GetProperty("formats").EnumerateArray()
            .Where(f => f.TryGetProperty("vcodec", out var codec) && codec.GetString() != "none")
            .Select(f => f.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number
                ? h.GetInt32() : 0)
            .Where(h => h > 0).Distinct().OrderDescending().ToArray();

        return new(root.GetProperty("title").GetString() ?? "Untitled", duration,
            root.TryGetProperty("thumbnail", out var thumbnail) ? thumbnail.GetString() : null, heights);
    }
}

public record Download(string Url, string Folder, OutputFormat Format, int? Height);
public record Transfer(double? Percent, string Speed, string Eta, string Stage);

public static class YouTube
{
    public static string Normalize(string input)
    {
        const string error = "Enter a YouTube video link, such as youtube.com/watch?v=…";
        var value = input.Trim();
        if (!value.Contains("://")) value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length > 0) throw new ArgumentException(error);

        var path = uri.AbsolutePath.Trim('/');
        var id = uri.Host switch
        {
            "youtu.be" or "www.youtu.be" => path,
            "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com" =>
                path == "watch" ? Regex.Match(uri.Query, @"[?&]v=([^&]+)").Groups[1].Value :
                Regex.Match(path, @"^(?:shorts|embed|live)/([^/]+)$").Groups[1].Value,
            _ => ""
        };
        if (!Regex.IsMatch(id, "^[a-zA-Z0-9_-]{11}$")) throw new ArgumentException(error);
        return "https://www.youtube.com/watch?v=" + id;
    }
}
