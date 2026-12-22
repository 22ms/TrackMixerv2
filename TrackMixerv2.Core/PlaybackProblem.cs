namespace TrackMixerv2;

public readonly record struct TrackCodec(string Subtype, bool Playable, string Name = "");

/// <summary>What the playback error dialog says. At most one of StoreProductId and Details is set.</summary>
public sealed record PlaybackProblem(string Title, string Message, string? StoreProductId = null, string? Details = null)
{
    // Media Foundation reports a subtype it has no name for as a GUID that starts with the FourCC.
    private const string FourCcGuidSuffix = "-767A-494D-B478-F29D25DC9037}";

    private sealed record StoreExtension(string Codec, string Name, string ProductId, bool Paid = false);

    /// <summary>Returns null when every track plays and nothing failed.</summary>
    public static PlaybackProblem? Diagnose(TrackCodec? video, IReadOnlyList<TrackCodec> audio, string? failure, string container, string appVersion)
    {
        if (video is { Playable: false } missing && FindExtension(missing.Subtype) is StoreExtension extension)
        {
            string paid = extension.Paid ? " It is a paid extension." : "";
            return new PlaybackProblem(
                $"{extension.Codec} video can't be played",
                $"Windows needs the {extension.Name} to play this clip.{paid}",
                StoreProductId: extension.ProductId);
        }

        if (failure != null || video is { Playable: false })
        {
            string codec = video is TrackCodec track ? $"{CodecName(track.Subtype) ?? "Unknown"} video" : "Unknown format";
            string error = failure ?? "no decoder";
            string audioCodecs = audio.Count == 0
                ? "none"
                : string.Join(", ", audio.Select(track => CodecName(track.Subtype) ?? "Unknown"));
            string details = string.Join(Environment.NewLine,
                $"TrackMixer {appVersion}",
                $"File type: {container}",
                $"Video: {(video is TrackCodec v ? CodecName(v.Subtype) ?? "Unknown" : "none")}",
                $"Audio tracks: {audio.Count} ({audioCodecs})",
                $"Error: {error}");
            return new PlaybackProblem("This clip couldn't be played", $"{codec}, {error}", Details: details);
        }

        List<int> broken = Enumerable.Range(0, audio.Count).Where(i => !audio[i].Playable).ToList();
        if (broken.Count == 0)
            return null;

        IEnumerable<string> lines = broken.Select(i =>
        {
            string number = $"Track {i + 1}";
            string label = audio[i].Name.Length == 0 || audio[i].Name == number ? number : $"{number} ({audio[i].Name})";
            string codec = CodecName(audio[i].Subtype) is string name ? $": {name}" : "";
            return $"{label} uses an unsupported format{codec}.";
        });
        string message = string.Join(Environment.NewLine, lines);
        StoreExtension? audioExtension = broken.Select(i => FindExtension(audio[i].Subtype)).FirstOrDefault(found => found != null);
        if (audioExtension != null)
            message += $"{Environment.NewLine}Windows needs the {audioExtension.Name} to play {audioExtension.Codec} audio.";

        return new PlaybackProblem("Some audio tracks can't be played", message, StoreProductId: audioExtension?.ProductId);
    }

    private static StoreExtension? FindExtension(string subtype) => CodecName(subtype)?.ToUpperInvariant() switch
    {
        "AV1" or "AV01" => new("AV1", "AV1 Video Extension", "9MVZQVXJBQ9V"),
        "HEVC" or "HVC1" or "HEV1" => new("HEVC", "HEVC Video Extensions", "9NMZLZ57R3T7", Paid: true),
        "VP9" or "VP90" or "VP09" => new("VP9", "VP9 Video Extensions", "9N4D0MSMP0PT"),
        "VORBIS" => new("Vorbis", "Web Media Extensions", "9N5TDP8VCMHS"),
        _ => null,
    };

    private static string? CodecName(string subtype)
    {
        if (subtype.Length == 0 || subtype.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!subtype.StartsWith('{'))
            return subtype;

        if (!subtype.EndsWith(FourCcGuidSuffix, StringComparison.OrdinalIgnoreCase))
            return null;

        string fourCc = string.Concat(Convert.FromHexString(subtype.AsSpan(1, 8)).Select(value => (char)value));
        return fourCc.All(char.IsAsciiLetterOrDigit) ? fourCc : null;
    }
}
