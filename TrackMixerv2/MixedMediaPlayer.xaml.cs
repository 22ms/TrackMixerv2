using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;
using static TrackMixerv2.PlaylistHelper;

namespace TrackMixerv2
{
    /// <summary>
    /// Plays a video with all of its audio tracks at once. Every track gets an audio-only player
    /// (AudioTrackSource never decodes video, and its gain goes above 100%) and the video's own
    /// player is muted; if track 0 can't be read alone, the video player plays it instead. All
    /// players run on one MediaTimelineController, so they share a single clock and never need
    /// re-seeking to stay in sync. Under a timeline controller
    /// MediaPlayer.Play/Pause/Position throw, so this class drives the transport itself.
    /// </summary>
    public sealed partial class MixedMediaPlayer : Page
    {
        public sealed class MediaLoadedEventArgs(string path, IReadOnlyList<string> trackNames) : EventArgs
        {
            public string Path { get; } = path;
            public IReadOnlyList<string> TrackNames { get; } = trackNames;
        }

        private sealed record TrackPlayer(MediaPlayer Player, AudioTrackSource? AudioOnlySource);

        private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(15);
        private const long ScrubSeekIntervalMs = 150;
        private const double MouseHoldRate = 2.0;
        private static readonly TimeSpan MouseHoldDelay = TimeSpan.FromMilliseconds(300);

        private readonly DispatcherQueue dispatcherQueue;
        private readonly DispatcherQueueTimer _progressTimer;
        public AutoplayMode AutoplayMode = AutoplayMode.Off;
        public PlaylistConfig PlaylistConfig { get; } = new();

        /// <summary>Raised when a file starts opening, before anything is loaded.</summary>
        public event EventHandler<string>? MediaOpening;

        /// <summary>
        /// Raised once every track is open and before playback starts, so handlers can apply
        /// saved volumes before anything is audible.
        /// </summary>
        public event EventHandler<MediaLoadedEventArgs>? MediaLoaded;

        /// <summary>An open ended without a clip to play; MediaLoaded will not follow.</summary>
        public event EventHandler? MediaUnavailable;

        public event EventHandler? PlaybackStateChanged;
        public event EventHandler? FullScreenToggleRequested;
        public event EventHandler? SidePanelToggleRequested;
        public event EventHandler? ExportRequested;

        public event EventHandler? ControlBarPinToggleRequested;

        /// <summary>Raised once the control bar exists and whenever its size changes.</summary>
        public event EventHandler? ControlBarSizeChanged;

        private string? currentVideo;
        private int _openGeneration;
        private (int Generation, string Title) _lastProblem;
        private MediaTimelineController? _timeline;
        private MediaPlayer? _mainPlayer;
        /// <summary>Indexed by track; null means the track has no player of its own.</summary>
        private TrackPlayer?[] _trackPlayers = [];
        private TimeSpan _duration;
        private TimeSpan? _seekTarget;
        private long _seekTick;
        private double _baseRate = 1.0;
        private double? _temporaryRate;
        private readonly DispatcherQueueTimer _mouseHoldTimer;
        private Pointer? _heldPointer;
        private bool _scrubbing;
        private bool _resumeAfterScrub;
        private bool _updatingProgress;
        private long _lastScrubSeekTick;
        private bool _controlEventsHooked;
        private bool _isFullScreen;
        private double _sidePanelWidth;
        private bool _controlBarPinned = true;
        private bool _controlBarFocused;
        private ControlAvailability _available = ControlAvailability.For(ClipState.Loading, true, true);

        public MixedMediaPlayer()
        {
            InitializeComponent();
            dispatcherQueue = DispatcherQueue.GetForCurrentThread();
            _progressTimer = dispatcherQueue.CreateTimer();
            _progressTimer.Interval = TimeSpan.FromMilliseconds(200);
            _progressTimer.Tick += (_, _) => UpdateTransport();
            PlaylistConfig.PropertyChanged += PlaylistConfig_PropertyChanged;
            SizeChanged += (_, _) => UpdatePlacement();
            MainMediaPlayer.DragStarting += MainMediaPlayer_DragStarting;
            _mouseHoldTimer = dispatcherQueue.CreateTimer();
            _mouseHoldTimer.Interval = MouseHoldDelay;
            _mouseHoldTimer.IsRepeating = false;
            _mouseHoldTimer.Tick += (_, _) => BeginMouseHold();
            customMixedMediaPlayerControl.Loaded += (_, _) => HookControlEvents();
            if (UiTestBootstrap.IsEnabled)
                PlaybackDiagnostics.Visibility = Visibility.Visible;
        }

        public string? CurrentVideo => currentVideo;

        public bool IsPlaying => _timeline?.State == MediaTimelineControllerState.Running;

        public double PlaybackRate => _temporaryRate ?? _baseRate;

        /// <summary>Zero until the clip is loaded.</summary>
        public TimeSpan Duration => _duration;

        private bool _exportFormOpen;

        /// <summary>Shows the form above the timeline. Meanwhile the clip stays open when it ends and the controls stay visible.</summary>
        public void SetExportForm(UIElement? form)
        {
            _exportFormOpen = form != null;
            customMixedMediaPlayerControl.ExportFormHost.Child = form;
            Visibility visibility = _exportFormOpen ? Visibility.Visible : Visibility.Collapsed;
            customMixedMediaPlayerControl.ExportFormHost.Visibility = visibility;
            customMixedMediaPlayerControl.TrimRange.Visibility = visibility;
            ApplyControlBarMode();
        }

        public TimeSpan Position
        {
            get
            {
                if (_timeline == null)
                    return TimeSpan.Zero;

                TimeSpan position = _timeline.Position;
                // The controller reports a new Position only about a millisecond after it is
                // set, so two quick skips would both start from the old position.
                if (_seekTarget is TimeSpan target)
                {
                    if (Math.Abs((position - target).TotalMilliseconds) < 250 || Environment.TickCount64 - _seekTick > 1000)
                        _seekTarget = null;
                    else
                        position = target;
                }

                if (position < TimeSpan.Zero)
                    return TimeSpan.Zero;
                return _duration > TimeSpan.Zero && position > _duration ? _duration : position;
            }
        }

        public async void OpenMedia(string filePath)
        {
            int generation = ++_openGeneration;
            try
            {
                await OpenMediaCoreAsync(filePath, generation);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Opening '{filePath}' failed: {ex}");
            }

            if (generation == _openGeneration && _timeline == null)
                MediaUnavailable?.Invoke(this, EventArgs.Empty);
        }

        private async Task OpenMediaCoreAsync(string filePath, int generation)
        {
            ReleasePlayers();
            currentVideo = filePath;
            MediaOpening?.Invoke(this, filePath);

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                await AdvancePastUnavailableAsync(filePath, generation);
                return;
            }

            PlaylistIndexCache.NotifyMediaOpened(filePath, PlaylistConfig.SubfolderOnly);
            PrewarmPlaylistIndex(PlaylistConfig, filePath);

            StorageFile file;
            try
            {
                file = await StorageFile.GetFileFromPathAsync(filePath);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"Opening '{filePath}' failed: {ex.Message}");
                if (generation == _openGeneration)
                    await AdvancePastUnavailableAsync(filePath, generation);
                return;
            }

            if (generation != _openGeneration)
                return;

            var mainPlayer = CreatePlayer();
            var trackPlayers = new List<TrackPlayer?>();
            bool owned = false;
            try
            {
                var mainItem = new MediaPlaybackItem(MediaSource.CreateFromStorageFile(file));
                TrackCodec? video = null;
                TrackCodec[]? audio = null;
                string? earlyFailure = null;
                // The decoder can fail while the audio tracks are still opening.
                mainPlayer.MediaFailed += (_, args) =>
                {
                    string detail = FormatMediaFailure(args);
                    Trace.WriteLine($"Main player MediaFailed for '{filePath}': {detail}");
                    dispatcherQueue.TryEnqueue(() =>
                    {
                        if (audio == null)
                            earlyFailure = detail;
                        else
                            ReportPlaybackProblem(generation, filePath, video, audio, detail);
                    });
                };
                string? openFailure = await OpenAsync(mainPlayer, mainItem);
                if (generation != _openGeneration)
                    return;

                if (mainItem.VideoTracks.Count > 0)
                    video = ReadVideoCodec(mainItem.VideoTracks[0]);
                if (openFailure != null)
                {
                    ReportPlaybackProblem(generation, filePath, video, [], openFailure);
                    return;
                }

                List<AudioTrack> audioTracks = mainItem.AudioTracks.ToList();
                List<string> trackNames = audioTracks
                    .Select((track, index) => string.IsNullOrWhiteSpace(track.Name) ? $"Track {index + 1}" : track.Name)
                    .ToList();

                trackPlayers.AddRange(await Task.WhenAll(
                    audioTracks.Select((track, index) => OpenTrackPlayerAsync(filePath, file, track, index))));
                if (generation != _openGeneration)
                    return;

                audio = audioTracks
                    .Select((track, index) => new TrackCodec(
                        track.GetEncodingProperties().Subtype,
                        trackPlayers[index]?.AudioOnlySource != null || IsDecodable(track.SupportInfo.DecoderStatus),
                        trackNames[index]))
                    .ToArray();
                ReportPlaybackProblem(generation, filePath, video, audio, earlyFailure);

                // Switching the track can make the video decoder fail near the end of the clip, so it
                // is only done when this player's own audio is needed.
                if (trackPlayers.Count > 0 && trackPlayers[0] != null)
                    mainPlayer.IsMuted = true;
                else if (audioTracks.Count > 0)
                    mainItem.AudioTracks.SelectedIndex = 0;

                var timeline = new MediaTimelineController { ClockRate = PlaybackRate };
                // Start/Pause/Resume change State asynchronously, so the transport follows the event.
                timeline.StateChanged += (sender, _) => dispatcherQueue.TryEnqueue(() =>
                {
                    if (ReferenceEquals(_timeline, sender))
                        NotifyPlaybackState();
                });
                mainPlayer.TimelineController = timeline;
                foreach (TrackPlayer? track in trackPlayers)
                {
                    if (track != null)
                        track.Player.TimelineController = timeline;
                }

                _mainPlayer = mainPlayer;
                _trackPlayers = trackPlayers.ToArray();
                _timeline = timeline;
                _duration = mainPlayer.PlaybackSession.NaturalDuration;
                owned = true;

                MainMediaPlayer.SetMediaPlayer(mainPlayer);
                VisualStateManager.GoToState(customMixedMediaPlayerControl, "Normal", false);
                mainPlayer.MediaEnded += (_, _) => dispatcherQueue.TryEnqueue(() =>
                {
                    if (generation == _openGeneration)
                        OnMediaEnded();
                });
                ConfigureSystemMediaControls(mainPlayer, filePath, generation);

                MediaLoaded?.Invoke(this, new MediaLoadedEventArgs(filePath, trackNames));
                if (generation != _openGeneration)
                    return;

                timeline.Start();
                NotifyPlaybackState();
                UpdateTransport();
                _progressTimer.Start();
            }
            finally
            {
                if (!owned)
                {
                    DisposePlayer(mainPlayer);
                    foreach (TrackPlayer? track in trackPlayers)
                        DisposeTrack(track);
                }
            }
        }

        private static async Task<TrackPlayer?> OpenTrackPlayerAsync(string path, StorageFile file, AudioTrack track, int trackIndex)
        {
            var player = CreatePlayer();
            if (uint.TryParse(track.Id, out uint streamIndex))
            {
                AudioTrackSource? source = null;
                try
                {
                    source = await Task.Run(() => new AudioTrackSource(path, streamIndex, PlaybackRates.MaxTransportRate));
                    if (await OpenAsync(player, MediaSource.CreateFromMediaStreamSource(source.MediaStreamSource)) == null)
                        return new TrackPlayer(player, source);
                }
                catch (Exception ex) when (ex is COMException or ArgumentOutOfRangeException)
                {
                    Trace.WriteLine($"Audio-only open of track {trackIndex} failed, falling back: {ex.Message}");
                }

                source?.Dispose();
            }

            // Track 0 plays in the video's own player; tracks MF cannot decode get no fallback
            // because opening the container again would only spin up redundant video decoders.
            if (!MediaDialogRules.ShouldFallbackToContainerPlayer(
                trackIndex,
                track.SupportInfo.DecoderStatus == MediaDecoderStatus.FullySupported))
            {
                DisposePlayer(player);
                return null;
            }

            // Fallback: the whole container with this track selected. This decodes the video a
            // second time, so it is only used when Media Foundation can't read the track alone.
            player.IsVideoFrameServerEnabled = true;
            var item = new MediaPlaybackItem(MediaSource.CreateFromStorageFile(file));
            if (await OpenAsync(player, item) == null)
            {
                item.AudioTracks.SelectedIndex = trackIndex;
                return new TrackPlayer(player, null);
            }

            DisposePlayer(player);
            return null;
        }

        private static MediaPlayer CreatePlayer()
        {
            // UI test runs happen on the developer's machine and must stay silent; volume
            // still reflects the sliders, so tests can check it.
            var player = new MediaPlayer { AutoPlay = false, IsMuted = UiTestBootstrap.IsEnabled };
            player.CommandManager.IsEnabled = false;
            return player;
        }

        /// <summary>Returns null once the media is open, otherwise why it failed.</summary>
        private static async Task<string?> OpenAsync(MediaPlayer player, IMediaPlaybackSource source)
        {
            var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            TypedEventHandler<MediaPlayer, object> opened = (_, _) => result.TrySetResult(null);
            TypedEventHandler<MediaPlayer, MediaPlayerFailedEventArgs> failed = (_, args) =>
            {
                string detail = FormatMediaFailure(args);
                Trace.WriteLine($"Media failed: {detail}");
                result.TrySetResult(detail);
            };

            player.MediaOpened += opened;
            player.MediaFailed += failed;
            try
            {
                player.Source = source;
                return await result.Task.WaitAsync(OpenTimeout);
            }
            catch (TimeoutException)
            {
                return $"no response after {OpenTimeout.TotalSeconds:0} s";
            }
            finally
            {
                player.MediaOpened -= opened;
                player.MediaFailed -= failed;
            }
        }

        /// <summary>Stops playback and releases every player and file handle.</summary>
        /// <summary>Also cancels a clip that is still opening, which would keep its file locked.</summary>
        public void CloseMedia()
        {
            ++_openGeneration;
            ReleasePlayers();
        }

        private void ReleasePlayers()
        {
            _progressTimer.Stop();
            _scrubbing = false;

            _timeline?.Pause();
            _timeline = null;

            MediaPlayer? mainPlayer = _mainPlayer;
            _mainPlayer = null;
            if (mainPlayer != null)
            {
                try
                {
                    MainMediaPlayer.SetMediaPlayer(null);
                    VisualStateManager.GoToState(customMixedMediaPlayerControl, "Normal", false);
                }
                catch (Exception ex) when (ex is COMException or ArgumentException)
                {
                }

                DisposePlayer(mainPlayer);
            }

            foreach (TrackPlayer? track in _trackPlayers)
                DisposeTrack(track);
            _trackPlayers = [];
            _duration = TimeSpan.Zero;
            _seekTarget = null;
            NotifyPlaybackState();
            UpdateTransport();
        }

        public void Dispose()
        {
            CloseMedia();
            PlaylistConfig.PropertyChanged -= PlaylistConfig_PropertyChanged;
        }

        private static void DisposeTrack(TrackPlayer? track)
        {
            if (track == null)
                return;

            DisposePlayer(track.Player);
            track.AudioOnlySource?.Dispose();
        }

        private static void DisposePlayer(MediaPlayer player)
        {
            try
            {
                player.Source = null;
                player.Dispose();
            }
            catch (COMException)
            {
            }
        }

        public void Play()
        {
            if (_timeline == null)
                return;

            if (_duration > TimeSpan.Zero && Position >= _duration - TimeSpan.FromMilliseconds(50))
                SetTimelinePosition(TimeSpan.Zero);

            _timeline.Resume();
            NotifyPlaybackState();
        }

        public void Pause()
        {
            if (_timeline == null)
                return;

            _timeline.Pause();
            NotifyPlaybackState();
        }

        public void TogglePlayPause()
        {
            if (IsPlaying)
                Pause();
            else
                Play();
        }

        public void Seek(TimeSpan position)
        {
            if (_timeline == null)
                return;

            if (position < TimeSpan.Zero)
                position = TimeSpan.Zero;
            if (_duration > TimeSpan.Zero && position > _duration)
                position = _duration;

            SetTimelinePosition(position);
            UpdateTransport();
        }

        private void SetTimelinePosition(TimeSpan position)
        {
            _timeline!.Position = position;
            _seekTarget = position;
            _seekTick = Environment.TickCount64;
        }

        public void FastForward(int timeMillis) =>
            Seek(SeekMath.AddOffset(Position, timeMillis, _duration));

        public void Rewind(int timeMillis) =>
            Seek(SeekMath.AddOffset(Position, -timeMillis, _duration));

        /// <summary>The speed picked in the speed flyout; it survives video changes.</summary>
        public void SetPlaybackRate(double rate)
        {
            _baseRate = rate;
            ApplyPlaybackRate();
        }

        /// <summary>A hold speed (keyboard or right mouse button); ending it restores the picked speed.</summary>
        public void BeginTemporaryRate(double rate)
        {
            _temporaryRate = rate;
            ApplyPlaybackRate();
        }

        public void EndTemporaryRate()
        {
            if (_temporaryRate == null)
                return;

            _temporaryRate = null;
            ApplyPlaybackRate();
        }

        private void ApplyPlaybackRate()
        {
            if (_timeline != null)
                _timeline.ClockRate = PlaybackRate;
            customMixedMediaPlayerControl?.SetPlaybackRateSelection(PlaybackRate);
        }

        /// <summary>
        /// 100 is unchanged. MediaPlayer.Volume handles up to 100 so slider moves are heard at
        /// once; above that the audio-only source amplifies. A track without one stops at 100.
        /// </summary>
        public void SetVolume(int trackIndex, double volume)
        {
            volume /= 100;
            if (trackIndex >= 0 && trackIndex < _trackPlayers.Length && _trackPlayers[trackIndex] is TrackPlayer track)
            {
                track.Player.Volume = Math.Min(volume, 1);
                if (track.AudioOnlySource != null)
                    track.AudioOnlySource.Gain = volume;
            }
            else if (trackIndex == 0 && _mainPlayer != null)
            {
                _mainPlayer.Volume = Math.Min(volume, 1);
            }
        }

        private void OnMediaEnded()
        {
            if (!IsPlaying)
                return;

            _timeline!.Pause();
            SetTimelinePosition(_duration);
            NotifyPlaybackState();
            UpdateTransport();

            if (_exportFormOpen)
                return;

            switch (AutoplayMode)
            {
                case AutoplayMode.Forward:
                    PlayNextTrack();
                    break;
                case AutoplayMode.Backward:
                    PlayPreviousTrack();
                    break;
            }
        }

        public void PlayNextTrack() => _ = NavigateAsync(Direction.Next);

        public void PlayPreviousTrack() => _ = NavigateAsync(Direction.Previous);

        private async Task NavigateAsync(Direction direction)
        {
            try
            {
                string? target = await GetTrack(PlaylistConfig, currentVideo, direction);
                if (target != null)
                    OpenMedia(target);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Playlist navigation failed: {ex}");
            }
        }

        private async Task AdvancePastUnavailableAsync(string? unavailablePath, int generation)
        {
            currentVideo = null;
            if (string.IsNullOrWhiteSpace(unavailablePath))
                return;

            foreach (Direction direction in new[] { Direction.Next, Direction.Previous })
            {
                string? target = await GetTrack(PlaylistConfig, unavailablePath, direction);
                if (generation != _openGeneration)
                    return;

                if (target != null && !string.Equals(target, unavailablePath, StringComparison.OrdinalIgnoreCase))
                {
                    OpenMedia(target);
                    return;
                }
            }
        }

        private void PlaylistConfig_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (currentVideo != null)
                PrewarmPlaylistIndex(PlaylistConfig, currentVideo);
        }

        public void SetAvailability(ControlAvailability available)
        {
            _available = available;
            customMixedMediaPlayerControl.SetAvailability(available);
        }

        private void NotifyPlaybackState()
        {
            customMixedMediaPlayerControl?.SetPlaying(IsPlaying);
            if (_mainPlayer != null)
            {
                _mainPlayer.SystemMediaTransportControls.PlaybackStatus = IsPlaying
                    ? MediaPlaybackStatus.Playing
                    : MediaPlaybackStatus.Paused;
            }

            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ConfigureSystemMediaControls(MediaPlayer player, string path, int generation)
        {
            // With the CommandManager off (required by the timeline controller) the media keys
            // and the Windows media flyout are this class's job.
            SystemMediaTransportControls controls = player.SystemMediaTransportControls;
            controls.IsEnabled = true;
            controls.IsPlayEnabled = true;
            controls.IsPauseEnabled = true;
            controls.DisplayUpdater.Type = MediaPlaybackType.Video;
            controls.DisplayUpdater.VideoProperties.Title = Path.GetFileName(path);
            controls.DisplayUpdater.Update();
            controls.ButtonPressed += (_, args) => dispatcherQueue.TryEnqueue(() =>
            {
                if (generation != _openGeneration)
                    return;

                if (args.Button == SystemMediaTransportControlsButton.Play)
                    Play();
                else if (args.Button == SystemMediaTransportControlsButton.Pause)
                    Pause();
            });
        }

        private void UpdateTransport()
        {
            MixedMediaPlayerControl control = customMixedMediaPlayerControl;
            if (control == null)
                return;

            // The template can be applied after Loaded; hooking is idempotent.
            HookControlEvents();

            TimeSpan position = Position;
            if (_timeline != null && IsPlaying && _duration > TimeSpan.Zero && _timeline.Position >= _duration)
            {
                // Safety net in case MediaEnded never arrives: the controller keeps running past the end.
                OnMediaEnded();
                return;
            }

            Slider? slider = control.ProgressSlider;
            if (slider != null && !_scrubbing)
            {
                _updatingProgress = true;
                slider.Maximum = Math.Max(_duration.TotalSeconds, 0);
                slider.Value = position.TotalSeconds;
                _updatingProgress = false;
            }

            control.SetTimes(_scrubbing && slider != null ? TimeSpan.FromSeconds(slider.Value) : position, _duration);

            if (UiTestBootstrap.IsEnabled)
                UpdateDiagnostics(position);
        }

        private void UpdateDiagnostics(TimeSpan position)
        {
            var tracks = new JsonArray();
            for (int i = 0; i < _trackPlayers.Length; i++)
            {
                if (_trackPlayers[i] is TrackPlayer track)
                    tracks.Add(DescribePlayer(i, track.Player, track.AudioOnlySource != null ? "audio-only" : "fallback", track.AudioOnlySource?.Gain ?? 1));
                else if (i == 0 && _mainPlayer != null)
                    tracks.Add(DescribePlayer(0, _mainPlayer, "video", 1));
                else
                    tracks.Add((JsonNode)new JsonObject { ["index"] = i, ["kind"] = "missing" });
            }

            PlaybackDiagnostics.Text = new JsonObject
            {
                ["path"] = currentVideo,
                ["state"] = _timeline?.State.ToString() ?? "None",
                ["position"] = position.TotalSeconds,
                ["duration"] = _duration.TotalSeconds,
                ["rate"] = PlaybackRate,
                ["video"] = _mainPlayer == null ? null : DescribePlayer(-1, _mainPlayer, "video", 1),
                ["tracks"] = tracks,
                ["focus"] = DescribeFocus(),
            }.ToJsonString();
        }

        private string? DescribeFocus()
        {
            if (XamlRoot == null || FocusManager.GetFocusedElement(XamlRoot) is not FrameworkElement focused)
                return null;

            string name = AutomationProperties.GetName(focused) is { Length: > 0 } label ? label : focused.Name;
            object? content = (focused as ContentControl)?.Content;
            string state = focused is Control control ? control.FocusState.ToString() : "";
            return $"{focused.GetType().Name} {name} {(content is string or PlaylistRow or KeybindRow ? content : "")} {state}";
        }

        private static JsonNode DescribePlayer(int index, MediaPlayer player, string kind, double gain)
        {
            try
            {
                return new JsonObject
                {
                    ["index"] = index,
                    ["kind"] = kind,
                    ["position"] = player.PlaybackSession.Position.TotalSeconds,
                    ["state"] = player.PlaybackSession.PlaybackState.ToString(),
                    ["volume"] = player.Volume * gain,
                };
            }
            catch (COMException)
            {
                return new JsonObject { ["index"] = index, ["kind"] = kind, ["state"] = "Error" };
            }
        }

        private void HookControlEvents()
        {
            MixedMediaPlayerControl control = customMixedMediaPlayerControl;
            if (_controlEventsHooked || control?.ProgressSlider == null)
                return;

            _controlEventsHooked = true;
            if (control.ControlBar != null)
            {
                control.ControlBar.SizeChanged += (_, _) => ControlBarSizeChanged?.Invoke(this, EventArgs.Empty);
                control.ControlBar.GotFocus += (_, _) => SetControlBarFocused(true);
                control.ControlBar.LostFocus += (_, _) => SetControlBarFocused(false);
                ControlBarSizeChanged?.Invoke(this, EventArgs.Empty);
            }
            if (control.PlayPauseButton != null)
                control.PlayPauseButton.Click += (_, _) => TogglePlayPause();
            if (control.PlayPauseButtonOnLeft != null)
                control.PlayPauseButtonOnLeft.Click += (_, _) => TogglePlayPause();
            if (control.NextTrackButton != null)
                control.NextTrackButton.Click += (_, _) => PlayNextTrack();
            if (control.PreviousTrackButton != null)
                control.PreviousTrackButton.Click += (_, _) => PlayPreviousTrack();
            control.ExportButton.Click += (_, _) => ExportRequested?.Invoke(this, EventArgs.Empty);
            if (control.SidePanelButton != null)
                control.SidePanelButton.Click += (_, _) => SidePanelToggleRequested?.Invoke(this, EventArgs.Empty);
            if (control.PinControlBarButton != null)
                control.PinControlBarButton.Click += (_, _) => ControlBarPinToggleRequested?.Invoke(this, EventArgs.Empty);
            if (control.FullScreenButton != null)
                control.FullScreenButton.Click += (_, _) => FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);

            control.EnsureCustomPlaybackRateFlyout();
            if (control.PlaybackRateSlider != null)
                control.PlaybackRateSlider.ValueChanged += PlaybackRateSlider_ValueChanged;

            Slider slider = control.ProgressSlider;
            slider.Minimum = 0;
            slider.SmallChange = 1;
            slider.LargeChange = 10;
            slider.StepFrequency = 0.1;
            slider.ValueChanged += ProgressSlider_ValueChanged;
            // The slider marks pointer events handled while it drags, so listen to handled ones too.
            slider.AddHandler(PointerPressedEvent, new PointerEventHandler(ProgressSlider_PointerPressed), true);
            slider.AddHandler(PointerReleasedEvent, new PointerEventHandler(ProgressSlider_PointerReleased), true);
            slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(ProgressSlider_PointerReleased), true);

            control.TrimRange.DragStarted += (_, _) => Pause();
            control.TrimRange.Dragged += (_, time) => SeekWhileDragging(time);
            control.TrimRange.DragCompleted += (_, time) => Seek(time);

            control.SetPlaybackRateSelection(PlaybackRate);
            control.SetPlaying(IsPlaying);
            control.SetAvailability(_available);
            UpdateTransport();
        }

        private void ProgressSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (_timeline == null || _scrubbing)
                return;

            _scrubbing = true;
            _resumeAfterScrub = IsPlaying;
            _lastScrubSeekTick = 0;
            Pause();
        }

        private void ProgressSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_scrubbing)
                return;

            _scrubbing = false;
            Seek(TimeSpan.FromSeconds(((Slider)sender).Value));
            if (_resumeAfterScrub)
                Play();
        }

        // Clicks, drags, the mouse wheel (SliderWheelBehavior: SmallChange is one second) and
        // the keyboard all arrive here; programmatic progress updates are filtered out.
        private void ProgressSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_updatingProgress || _timeline == null)
                return;

            TimeSpan time = TimeSpan.FromSeconds(e.NewValue);
            if (_scrubbing)
                SeekWhileDragging(time);
            else
                Seek(time);
        }

        private void SeekWhileDragging(TimeSpan time)
        {
            long now = Environment.TickCount64;
            if (now - _lastScrubSeekTick < ScrubSeekIntervalMs)
                return;

            _lastScrubSeekTick = now;
            Seek(time);
        }

        private void PlaybackRateSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            MixedMediaPlayerControl control = customMixedMediaPlayerControl;
            if (control == null || control.IsSyncingPlaybackRateSlider)
                return;

            if (control.TryGetSelectedPlaybackRate(out double rate))
                SetPlaybackRate(rate);
        }

        /// <summary>Height the pinned control bar takes below the video; 0 while it overlays the video.</summary>
        private double DockedControlBarHeight =>
            IsControlBarOverlay ? 0 : customMixedMediaPlayerControl.ControlBar?.ActualHeight ?? 0;

        private bool IsControlBarOverlay => _isFullScreen || !_controlBarPinned;

        /// <summary>Space on the right that the video leaves free in windowed mode.</summary>
        /// <param name="fits">False while the window is too narrow for the panel.</param>
        public void SetSidePanelWidth(double width, bool fits)
        {
            _sidePanelWidth = width;
            UpdatePlacement();
            if (customMixedMediaPlayerControl.SidePanelButton != null)
            {
                customMixedMediaPlayerControl.SidePanelButton.IsEnabled = fits;
                SetLabel(customMixedMediaPlayerControl.SidePanelButton, width > 0 ? "Hide panel" : "Show panel");
            }
        }

        /// <summary>Pinned, the control bar sits below the video; unpinned, it overlays the video and auto-hides.</summary>
        public void SetControlBarPinned(bool pinned)
        {
            _controlBarPinned = pinned;
            ApplyControlBarMode();
            if (customMixedMediaPlayerControl.PinControlBarSymbol != null)
                customMixedMediaPlayerControl.PinControlBarSymbol.Glyph = ((char)(pinned ? Symbol.UnPin : Symbol.Pin)).ToString();
            if (customMixedMediaPlayerControl.PinControlBarButton != null)
                SetLabel(customMixedMediaPlayerControl.PinControlBarButton, pinned ? "Hide controls when idle" : "Keep controls visible");
        }

        private static void SetLabel(Button button, string label)
        {
            ToolTipService.SetToolTip(button, label);
            AutomationProperties.SetName(button, label);
        }

        private void UpdatePlacement()
        {
            double right = _isFullScreen ? 0 : _sidePanelWidth;
            MainMediaPlayer.Padding = new Thickness(0, 0, right, DockedControlBarHeight);
            if (customMixedMediaPlayerControl.ControlBar != null)
                customMixedMediaPlayerControl.ControlBar.Margin = new Thickness(0, 0, right, 0);
        }

        private void ApplyControlBarMode()
        {
            // While auto-hidden the bar drops pointer input, which made wheel tests flaky.
            customMixedMediaPlayerControl.ShowAndHideAutomatically = IsControlBarOverlay && !_exportFormOpen && !_controlBarFocused && !UiTestBootstrap.IsEnabled;
            // Switching auto-hide on does not start its timer; Show does.
            customMixedMediaPlayerControl.Show();
            VisualStateManager.GoToState(customMixedMediaPlayerControl, IsControlBarOverlay ? "Overlay" : "Docked", false);
            UpdatePlacement();
        }

        internal bool IsFullScreenButtonFocused =>
            customMixedMediaPlayerControl.FullScreenButton?.FocusState == FocusState.Keyboard;

        internal void FocusFullScreenButtonWhenLoaded()
        {
            Loaded += OnLoaded;

            void OnLoaded(object sender, RoutedEventArgs e)
            {
                Loaded -= OnLoaded;
                customMixedMediaPlayerControl.FullScreenButton?.Focus(FocusState.Keyboard);
            }
        }

        private void SetControlBarFocused(bool focused)
        {
            if (_controlBarFocused == focused)
                return;

            _controlBarFocused = focused;
            if (IsControlBarOverlay)
                ApplyControlBarMode();
        }

        public void SetFullScreen(bool isFullScreen)
        {
            _isFullScreen = isFullScreen;
            ApplyControlBarMode();
            Visibility windowedOnly = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
            if (customMixedMediaPlayerControl.SidePanelButton != null)
                customMixedMediaPlayerControl.SidePanelButton.Visibility = windowedOnly;
            if (customMixedMediaPlayerControl.PinControlBarButton != null)
                customMixedMediaPlayerControl.PinControlBarButton.Visibility = windowedOnly;

            if (customMixedMediaPlayerControl?.FullScreenSymbol != null)
                customMixedMediaPlayerControl.FullScreenSymbol.Glyph = isFullScreen
                    ? ((char)Symbol.BackToWindow).ToString()
                    : ((char)Symbol.FullScreen).ToString();
            if (customMixedMediaPlayerControl?.FullScreenButton != null)
                SetLabel(customMixedMediaPlayerControl.FullScreenButton, isFullScreen ? "Exit fullscreen" : "Fullscreen");
        }

        private async void MainMediaPlayer_DragStarting(UIElement sender, DragStartingEventArgs args)
        {
            EndMouseHold();
            string? video = currentVideo;
            if (video == null || !File.Exists(video))
            {
                args.Cancel = true;
                return;
            }

            var deferral = args.GetDeferral();
            try
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(video);
                StorageItemThumbnail thumbnail = await file.GetThumbnailAsync(ThumbnailMode.VideosView);
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(thumbnail);

                args.DragUI.SetContentFromBitmapImage(bitmap);
                args.Data.RequestedOperation = DataPackageOperation.Copy;
                args.AllowedOperations = DataPackageOperation.Copy;
                args.Data.SetStorageItems(new[] { file }, false);
                Pause();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Drag of '{video}' failed: {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void MainMediaPlayer_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
                return;
            if (!e.GetCurrentPoint((UIElement)sender).Properties.IsLeftButtonPressed)
                return;
            // Only on the video itself, not on the transport bar.
            if ((e.OriginalSource as Grid)?.Name != "RootGrid")
                return;

            _heldPointer = e.Pointer;
            _mouseHoldTimer.Start();
        }

        private void BeginMouseHold()
        {
            if (_heldPointer == null)
                return;

            MainMediaPlayer.CanDrag = false;
            MainMediaPlayer.CapturePointer(_heldPointer);
            BeginTemporaryRate(MouseHoldRate);
        }

        private void MainMediaPlayer_PointerReleased(object sender, PointerRoutedEventArgs e) => EndMouseHold();

        private void EndMouseHold()
        {
            _mouseHoldTimer.Stop();
            _heldPointer = null;
            if (MainMediaPlayer.CanDrag)
                return;

            MainMediaPlayer.CanDrag = true;
            MainMediaPlayer.ReleasePointerCaptures();
            EndTemporaryRate();
        }

        private static string FormatMediaFailure(MediaPlayerFailedEventArgs args)
        {
            string hr = args.ExtendedErrorCode != null ? $" 0x{args.ExtendedErrorCode.HResult:X8}" : "";
            string msg = string.IsNullOrWhiteSpace(args.ErrorMessage) ? "" : $" ({args.ErrorMessage.Trim()})";
            return $"{args.Error}{hr}{msg}";
        }

        private static TrackCodec ReadVideoCodec(VideoTrack track) =>
            new(track.GetEncodingProperties().Subtype, IsDecodable(track.SupportInfo.DecoderStatus));

        private static bool IsDecodable(MediaDecoderStatus status) =>
            status is MediaDecoderStatus.FullySupported or MediaDecoderStatus.Degraded;

        private void ReportPlaybackProblem(int generation, string filePath, TrackCodec? video, IReadOnlyList<TrackCodec> audio, string? failure)
        {
            if (UiTestBootstrap.IsEnabled)
                return;

            PlaybackProblem? problem = PlaybackProblem.Diagnose(video, audio, failure, Path.GetExtension(filePath), AppVersion());
            if (problem != null)
                dispatcherQueue.TryEnqueue(() => _ = ShowPlaybackProblemAsync(generation, problem));
        }

        private async Task ShowPlaybackProblemAsync(int generation, PlaybackProblem problem)
        {
            if (!MediaDialogRules.ShouldShowForOpenGeneration(generation, _openGeneration))
                return;

            if (!MediaDialogRules.ShouldShowCodecFailureDialog(currentVideo, File.Exists(currentVideo)))
                return;

            // MediaFailed can fire more than once for the same clip.
            if (_lastProblem == (generation, problem.Title))
                return;
            _lastProblem = (generation, problem.Title);

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = problem.Title,
                Content = new TextBlock { Text = problem.Message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "Dismiss"
            };
            if (problem.StoreProductId != null)
                dialog.PrimaryButtonText = "Open Microsoft Store";
            else if (problem.Details != null)
                dialog.PrimaryButtonText = "Copy details";

            if (await ContentDialogPresenter.ShowAsync(dialog) != ContentDialogResult.Primary)
                return;

            if (problem.StoreProductId != null)
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri($"ms-windows-store://pdp/?ProductId={problem.StoreProductId}"));
            }
            else
            {
                var data = new DataPackage();
                data.SetText(problem.Details);
                Clipboard.SetContent(data);
                Clipboard.Flush();
            }
        }

        private static string AppVersion()
        {
            try
            {
                PackageVersion version = Package.Current.Id.Version;
                return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
            }
            catch (InvalidOperationException)
            {
                return "(unpackaged)";
            }
        }
    }
}
