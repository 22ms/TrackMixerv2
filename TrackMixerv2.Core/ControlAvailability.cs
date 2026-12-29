namespace TrackMixerv2;

public enum ClipState
{
    Loading,
    Ready,
    /// <summary>The file is there, but Windows can't play it.</summary>
    Unplayable,
    Deleting,
    /// <summary>The last clip was deleted, or the file is gone.</summary>
    None
}

/// <summary>Which controls of a tab do something at the moment; the others are disabled.</summary>
/// <param name="Playback">Play, timeline, speed and volume.</param>
/// <param name="Clip">Rating, autoplay and opening the export form.</param>
/// <param name="StartExport">The buttons that queue an export. The length is unknown while a clip loads.</param>
/// <param name="Open">Opening another clip in the tab.</param>
public readonly record struct ControlAvailability(
    bool Playback,
    bool Clip,
    bool StartExport,
    bool Delete,
    bool Previous,
    bool Next,
    bool Open)
{
    /// <param name="exporting">An export of this clip is waiting or running and still needs the file.</param>
    public static ControlAvailability For(ClipState state, bool exporting, bool hasPrevious, bool hasNext)
    {
        bool hasClip = state is ClipState.Loading or ClipState.Ready or ClipState.Unplayable;
        return new ControlAvailability(
            Playback: state is ClipState.Loading or ClipState.Ready,
            Clip: hasClip,
            StartExport: state is ClipState.Ready or ClipState.Unplayable,
            Delete: hasClip && !exporting,
            Previous: hasClip && hasPrevious,
            Next: hasClip && hasNext,
            Open: state != ClipState.Deleting);
    }
}
