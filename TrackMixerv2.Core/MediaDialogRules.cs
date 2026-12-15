namespace TrackMixerv2;

public static class MediaDialogRules
{
    public static bool ShouldShowForOpenGeneration(int requestedGeneration, int currentGeneration) =>
        requestedGeneration == currentGeneration;

    public static bool ShouldShowCodecFailureDialog(string? mediaPath, bool mediaFileExists) =>
        !string.IsNullOrWhiteSpace(mediaPath) && mediaFileExists;

    public static bool ShouldFallbackToContainerPlayer(int trackIndex, bool decoderSupported) =>
        trackIndex > 0 && decoderSupported;

    public static bool HasUnsupportedTrack(bool videoSupported, IReadOnlyList<bool> audioDecodedDirectly, IReadOnlyList<bool> audioDecoderSupported)
    {
        if (!videoSupported)
            return true;

        int count = Math.Min(audioDecodedDirectly.Count, audioDecoderSupported.Count);
        for (int i = 0; i < count; i++)
        {
            if (!audioDecodedDirectly[i] && !audioDecoderSupported[i])
                return true;
        }

        return false;
    }
}
