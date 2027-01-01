using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TrackMixerv2;

public readonly record struct ClipInfo(double DurationSeconds, int AudioStreamCount);

public static partial class Ffmpeg
{
    private static readonly string Executable = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");

    public static async Task<ClipInfo> ReadClipInfoAsync(string path)
    {
        // Without an output file ffmpeg describes the input and exits with an error.
        var (_, output) = await RunProcessAsync(["-hide_banner", "-nostdin", "-i", path], null, CancellationToken.None);
        return ParseClipInfo(output);
    }

    public static ClipInfo ParseClipInfo(string output)
    {
        Match match = DurationRegex().Match(output);
        double duration = match.Success
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 3600
                + int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 60
                + double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)
            : 0;
        return new ClipInfo(duration, AudioStreamRegex().Count(output));
    }

    public static async Task RunAsync(IEnumerable<string> arguments, Action<string> onOutput, CancellationToken cancellation)
    {
        var (exitCode, output) = await RunProcessAsync(arguments, onOutput, cancellation);
        if (exitCode != 0)
            throw new InvalidOperationException(output);
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(
        IEnumerable<string> arguments,
        Action<string>? onOutput,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo(Executable, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        using Process process = Process.Start(startInfo)!;
        try
        {
            // Playback goes on during an export and must not stutter.
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (InvalidOperationException)
        {
            // It has already exited.
        }

        using CancellationTokenRegistration kill = cancellation.Register(() => process.Kill());
        var lines = new List<string>();
        while (await process.StandardError.ReadLineAsync(CancellationToken.None) is string line)
        {
            lines.Add(line);
            onOutput?.Invoke(line);
        }
        await process.WaitForExitAsync(CancellationToken.None);
        cancellation.ThrowIfCancellationRequested();
        return (process.ExitCode, string.Join('\n', lines));
    }

    [GeneratedRegex(@"^ *Duration: ([0-9]+):([0-9]{2}):([0-9]{2}(?:\.[0-9]+)?)", RegexOptions.Multiline)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"^ *Stream #0:[0-9]+.*?: Audio: ", RegexOptions.Multiline)]
    private static partial Regex AudioStreamRegex();
}
