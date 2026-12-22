namespace TrackMixerv2;

public static class MediaDialogRules
{
    public static bool ShouldShowForOpenGeneration(int requestedGeneration, int currentGeneration) =>
        requestedGeneration == currentGeneration;

    public static bool ShouldShowCodecFailureDialog(string? mediaPath, bool mediaFileExists) =>
        !string.IsNullOrWhiteSpace(mediaPath) && mediaFileExists;

    public static bool ShouldFallbackToContainerPlayer(int trackIndex, bool decoderSupported) =>
        trackIndex > 0 && decoderSupported;
}
