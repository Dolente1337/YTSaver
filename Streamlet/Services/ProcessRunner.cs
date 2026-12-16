using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Streamlet.Services;

public class ProcessRunner
{
    public virtual async Task Run(string tool, IEnumerable<string> arguments, Action<string> output,
        CancellationToken token, string? workingDirectory = null)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(tool)
        {
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment["DENO_NO_UPDATE_CHECK"] = "1";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"Could not start {tool}. Please retry.", ex);
        }

        using var registration = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });

        var errors = process.StandardError.ReadToEndAsync();
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            output(line);
        await process.WaitForExitAsync().ConfigureAwait(false);
        var details = (await errors).Trim();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode == 0) return;
        var last = details.Split('\n').LastOrDefault(s => s.StartsWith("ERROR:")) ?? details;
        throw new InvalidOperationException(last.Length == 0 ? $"{tool} exited with code {process.ExitCode}."
            : last[..Math.Min(last.Length, 450)]);
    }
}
