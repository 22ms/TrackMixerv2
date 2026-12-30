namespace TrackMixerv2;

/// <summary>What the export form accepts. Errors are texts to show next to the field, null when it is fine.</summary>
public static class ExportFormRules
{
    /// <summary>An empty start or end means the start or end of the clip. A zero duration is unknown.</summary>
    public static (TimeSpan? Start, TimeSpan? End, string? Error) ReadTrim(string startText, string endText, TimeSpan duration)
    {
        TimeSpan? start, end;
        try
        {
            start = string.IsNullOrWhiteSpace(startText) ? null : ExportPipeline.ParseTimeInput(startText);
            end = string.IsNullOrWhiteSpace(endText) ? null : ExportPipeline.ParseTimeInput(endText);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return (null, null, "Use a time like 4.2, 00:04 or 01:02:03.");
        }

        if (start >= end)
            return (start, end, "The start must be before the end.");
        if (duration > TimeSpan.Zero && (start >= duration || end > duration))
            return (start, end, $"The clip is only {FormatTime(duration)} long.");
        return (start, end, null);
    }

    private static readonly TimeSpan ShortestTrim = TimeSpan.FromSeconds(0.1);

    /// <summary>Where the start can be dragged to: inside the clip and before the end.</summary>
    public static TimeSpan LimitStart(TimeSpan start, TimeSpan end)
    {
        TimeSpan latest = end - ShortestTrim;
        start = start < latest ? start : latest;
        return start > TimeSpan.Zero ? start : TimeSpan.Zero;
    }

    /// <summary>Where the end can be dragged to: inside the clip and after the start.</summary>
    public static TimeSpan LimitEnd(TimeSpan end, TimeSpan start, TimeSpan duration)
    {
        TimeSpan earliest = start + ShortestTrim;
        end = end > earliest ? end : earliest;
        return end < duration ? end : duration;
    }

    /// <summary>Rounded down, so the end of a clip never reads as past its end.</summary>
    public static string FormatTime(TimeSpan time) =>
        time.ToString(time.TotalHours >= 1 ? @"hh\:mm\:ss\.ff" : @"mm\:ss\.ff");

    public static string? GetSizeError(double targetSizeMB, double durationSeconds) =>
        durationSeconds > 0 && ExportPipeline.ComputeVideoBitrateKbps(targetSizeMB, durationSeconds) <= 0
            ? "Too small for a clip this long."
            : null;

    /// <summary>A free name in <paramref name="folder"/>, numbered when the plain one is taken.</summary>
    public static string GetDefaultOutputPath(string folder, string clipPath, Func<string, bool> isTaken)
    {
        string name = Path.GetFileNameWithoutExtension(clipPath) + "_MIXED";
        string extension = ExportPipeline.GetOutputExtension(clipPath);
        string path = Path.Combine(folder, name + extension);
        for (int number = 2; isTaken(path); number++)
            path = Path.Combine(folder, $"{name} ({number}){extension}");
        return path;
    }

    /// <summary>Adds the clip's export extension when the name has none that can hold the export.</summary>
    public static string CompleteOutputPath(string path, string clipPath)
    {
        path = path.Trim().Trim('"');
        string extension = Path.GetExtension(path);
        return extension.Length > 0 && ExportPipeline.GetOutputExtension(path) == extension.ToLowerInvariant()
            && Path.GetFileName(path).Length > extension.Length
            ? path
            : path + ExportPipeline.GetOutputExtension(clipPath);
    }

    /// <param name="replaceConfirmed">The path the save dialog returned, which already asked about replacing.</param>
    public static string? GetPathError(string path, string clipPath, string? replaceConfirmed, Func<string, bool> isQueued)
    {
        if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return "Enter a full path or pick one with Browse.";

        path = Path.GetFullPath(path);
        if (Same(path, Path.GetFullPath(clipPath)))
            return "The export can't replace the clip it is made from.";
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            return "This folder doesn't exist.";
        if (isQueued(path))
            return "Another export is already saving to this file.";
        if (File.Exists(path) && !Same(path, replaceConfirmed))
            return "This file already exists. Pick it with Browse to replace it.";
        return null;
    }

    private static bool Same(string path, string? other) => string.Equals(path, other, StringComparison.OrdinalIgnoreCase);
}
