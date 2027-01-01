using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using TrackMixerv2.UITests.Infrastructure;

namespace TrackMixerv2.UITests.Tests;

/// <summary>
/// Verifies that media keybinds (Space = play/pause, Left/Right = seek) work regardless
/// of where the user last clicked in the UI.
/// A click never takes keyboard focus; Tab does, and Esc or the next click gives the keys back.
/// </summary>
[Collection(UiTestMutatingCollection.Name)]
[Trait("Category", "UI")]
public sealed class GlobalKeybindScenarioTests : IDisposable
{
    private static readonly TimeSpan KeyResponseTimeout = TimeSpan.FromSeconds(10);

    private readonly TrackMixerAppSession _session;

    public GlobalKeybindScenarioTests()
    {
        string clipPath = TrackMixerPaths.CreateTempClipLibrary();
        _session = new TrackMixerAppSession(clipPath);
        _session.Launch();

        // Wait for the clip to fully load before any test runs.
        UiWait.UntilTrue(
            () => _session.GetVolumeSliderCount() >= TrackMixerPaths.FixtureAudioTrackCount,
            TimeSpan.FromSeconds(30),
            "multi-track clip to load");
    }

    [Fact]
    public void Tab_focuses_a_control_until_escape_or_a_click()
    {
        _session.EnsurePaused();
        _session.ClickTabHeader();
        Keyboard.Type(VirtualKeyShort.TAB);
        _session.WaitForDiagnostics(d => d.Focus?.StartsWith("TabViewItem") == true, "Tab to focus the tab header");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        _session.WaitForDiagnostics(d => d.Focus?.Contains("Player") == true, "Esc to give the keys to the player");

        Keyboard.Type(VirtualKeyShort.TAB);
        _session.WaitForDiagnostics(d => d.Focus?.StartsWith("TabViewItem") == true, "Tab to focus the tab header again");
        _session.ClickTabHeader();
        _session.WaitForDiagnostics(d => d.Focus?.Contains("Player") == true, "a click to give the keys to the player");
    }

    [Fact]
    public void Space_plays_video_after_clicking_tab_header()
    {
        _session.EnsurePaused();

        _session.ClickTabHeader();

        Keyboard.Type(VirtualKeyShort.SPACE);

        UiWait.UntilTrue(
            () => _session.IsPlaying(),
            KeyResponseTimeout,
            "playback to start after Space following a tab-header click");

        Assert.True(_session.IsPlaying(),
            "Space should trigger PlayPause regardless of prior pointer interaction.");
    }

    [Fact]
    public void Space_pauses_video_after_clicking_tab_header()
    {
        _session.EnsurePaused();
        _session.ClickPlayPause();
        UiWait.UntilTrue(() => _session.IsPlaying(), KeyResponseTimeout, "playing before test");

        _session.ClickTabHeader();

        Keyboard.Type(VirtualKeyShort.SPACE);

        UiWait.UntilTrue(
            () => !_session.IsPlaying(),
            KeyResponseTimeout,
            "playback to pause after Space following tab-header click");

        Assert.False(_session.IsPlaying(),
            "Space should trigger PlayPause (pause) regardless of prior pointer interaction.");
    }

    [Fact]
    public void Space_play_pause_cycle_works_repeatedly_after_tab_header_clicks()
    {
        _session.EnsurePaused();

        for (int cycle = 1; cycle <= 3; cycle++)
        {
            _session.ClickTabHeader();
            Wait.UntilInputIsProcessed();
            Keyboard.Type(VirtualKeyShort.SPACE);
            UiWait.UntilTrue(
                () => _session.IsPlaying(),
                KeyResponseTimeout,
                $"playing via Space after tab-header click (cycle {cycle})");

            _session.ClickPlayPause();
            UiWait.UntilTrue(
                () => !_session.IsPlaying(),
                KeyResponseTimeout,
                $"paused via transport button (cycle {cycle})");
        }

        Assert.False(_session.Application.HasExited,
            "application should remain stable after repeated Space presses.");
    }

    [Fact]
    public void Arrow_keys_after_tab_header_click_seek_by_the_skip_amount()
    {
        _session.EnsurePaused();
        _session.SetRangeValue("ProgressSlider", 8);
        _session.WaitForDiagnostics(d => Math.Abs(d.Position - 8) < 0.2, "seek to 8 s");
        _session.ClickTabHeader();

        Keyboard.Type(VirtualKeyShort.RIGHT);
        _session.WaitForDiagnostics(d => Math.Abs(d.Position - (8 + LocalSettingsStore.DefaultSkipSeconds)) < 0.2, "Right to skip forward");

        Keyboard.Type(VirtualKeyShort.LEFT);
        _session.WaitForDiagnostics(d => Math.Abs(d.Position - 8) < 0.2, "Left to skip back");
        Assert.Equal(1, _session.GetTabCount());
    }

    [Fact]
    public void Shift_arrows_seek_by_the_fine_skip_amount_without_speeding_up()
    {
        _session.EnsurePaused();
        _session.SetRangeValue("ProgressSlider", 8);
        _session.WaitForDiagnostics(d => Math.Abs(d.Position - 8) < 0.2, "seek to 8 s");
        _session.ClickTabHeader();

        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.RIGHT);
        _session.WaitForDiagnostics(d => Math.Abs(d.Position - (8 + LocalSettingsStore.DefaultFineSkipSeconds)) < 0.2, "Shift+Right to skip forward");

        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.LEFT);
        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.LEFT);
        var diagnostics = _session.WaitForDiagnostics(d => Math.Abs(d.Position - (8 - LocalSettingsStore.DefaultFineSkipSeconds)) < 0.2, "two Shift+Left to skip back");
        Assert.Equal(1.0, diagnostics.Rate);
    }

    [Fact]
    public void Space_works_after_clicking_tab_strip_not_player()
    {
        // Simulates the most common scenario: user clicks somewhere in the chrome
        // (not the video player) and then presses Space.
        _session.EnsurePaused();
        _session.ClickTabHeader();

        Keyboard.Type(VirtualKeyShort.SPACE);

        UiWait.UntilTrue(
            () => _session.IsPlaying(),
            KeyResponseTimeout,
            "playback to start after Space with focus on tab strip");

        Assert.True(_session.IsPlaying());
        Assert.False(_session.Application.HasExited);
    }

    public void Dispose() => _session.Dispose();
}
