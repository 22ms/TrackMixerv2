using TrackMixerv2;

namespace TrackMixerv2.ScenarioTests.Scenarios;

public sealed class ControlAvailabilityScenarioTests
{
    private static ControlAvailability For(ClipState state, bool exporting = false, bool hasPrevious = true, bool hasNext = true) =>
        ControlAvailability.For(state, exporting, hasPrevious, hasNext);

    [Fact]
    public void A_loaded_clip_has_every_control() =>
        Assert.Equal(new ControlAvailability(true, true, true, true, true, true, true), For(ClipState.Ready));

    [Fact]
    public void A_loading_clip_only_blocks_starting_an_export() =>
        Assert.Equal(For(ClipState.Ready) with { StartExport = false }, For(ClipState.Loading));

    [Fact]
    public void An_unplayable_clip_only_blocks_playback() =>
        Assert.Equal(For(ClipState.Ready) with { Playback = false }, For(ClipState.Unplayable));

    [Fact]
    public void An_exporting_clip_only_blocks_delete() =>
        Assert.Equal(For(ClipState.Ready) with { Delete = false }, For(ClipState.Ready, exporting: true));

    [Fact]
    public void Deleting_blocks_everything() =>
        Assert.Equal(default, For(ClipState.Deleting));

    [Fact]
    public void Without_a_clip_only_opening_one_is_left() =>
        Assert.Equal(default(ControlAvailability) with { Open = true }, For(ClipState.None));

    [Fact]
    public void The_ends_of_the_playlist_block_previous_and_next()
    {
        Assert.Equal(For(ClipState.Ready) with { Previous = false }, For(ClipState.Ready, hasPrevious: false));
        Assert.Equal(For(ClipState.Ready) with { Next = false }, For(ClipState.Ready, hasNext: false));
    }
}
