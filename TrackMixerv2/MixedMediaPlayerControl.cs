using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using Windows.Foundation;

namespace TrackMixerv2
{
    /// <summary>
    /// The players run on a MediaTimelineController, where MediaPlayer.Play/Pause/Position
    /// throw. So the template parts the stock transport controls would wire to the
    /// MediaPlayer (play/pause, progress, time labels) carry Transport* names and
    /// MixedMediaPlayer drives them.
    /// </summary>
    public sealed class MixedMediaPlayerControl : MediaTransportControls
    {
        private const double SliderThumbWidth = 24;
        private const string PlayGlyph = "\uF5B0";
        private const string PauseGlyph = "\uF8AE";

        // The template parts are set in OnApplyTemplate.
        public Border ControlBar = null!;
        public Slider ProgressSlider = null!;
        public TrimRange TrimRange = null!;
        public Border ExportFormHost = null!;
        public AppBarButton PlayPauseButton = null!, PlayPauseButtonOnLeft = null!;
        public TextBlock TimeElapsed = null!, TimeRemaining = null!;
        private FontIcon _playPauseSymbol = null!, _playPauseSymbolLeft = null!;
        public Button NextTrackButton = null!, PreviousTrackButton = null!;
        public StackPanel TrackVolumeFlyoutContent = null!;
        public Button ExportButton = null!;
        public Border RatingHost = null!;
        private ProgressBar _exportProgressBar = null!;
        private StackPanel _leftTools = null!;
        public Button SpeedSelectButton = null!;
        private AppBarButton _trackVolumeButton = null!;
        public AppBarButton FullScreenButton = null!;
        public AppBarButton SidePanelButton = null!;
        public AppBarButton PinControlBarButton = null!;
        public FontIcon PinControlBarSymbol = null!;
        private Grid _transportCommandsRoot = null!;
        public FontIcon FullScreenSymbol = null!;
        public Slider PlaybackRateSlider = null!;

        private Canvas _playbackRateTickLabelsCanvas = null!;
        private StackPanel _speedSelectFlyoutContent = null!;
        private Thumb? _playbackRateThumb;
        private ToolTip? _playbackRateThumbToolTip;
        private readonly List<double> _transportRates = new List<double>();
        private bool _syncingPlaybackRateSlider;
        private bool _playbackRateSliderChromeHooked;

        public MixedMediaPlayerControl()
        {
            this.DefaultStyleKey = typeof(MixedMediaPlayerControl);
        }

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            ControlBar = (Border)GetTemplateChild("ControlPanel_ControlPanelVisibilityStates_Border");
            ProgressSlider = (Slider)GetTemplateChild("TransportProgressSlider");
            TrimRange = (TrimRange)GetTemplateChild("TrimRange");
            TrimRange.Timeline = ProgressSlider;
            ExportFormHost = (Border)GetTemplateChild("ExportFormHost");
            PlayPauseButton = (AppBarButton)GetTemplateChild("TransportPlayPauseButton");
            PlayPauseButtonOnLeft = (AppBarButton)GetTemplateChild("TransportPlayPauseButtonOnLeft");
            _playPauseSymbol = (FontIcon)GetTemplateChild("TransportPlayPauseSymbol");
            _playPauseSymbolLeft = (FontIcon)GetTemplateChild("TransportPlayPauseSymbolLeft");
            TimeElapsed = (TextBlock)GetTemplateChild("TransportTimeElapsed");
            TimeRemaining = (TextBlock)GetTemplateChild("TransportTimeRemaining");
            NextTrackButton = (Button)GetTemplateChild("NextTrackButton");
            PreviousTrackButton = (Button)GetTemplateChild("PreviousTrackButton");
            _trackVolumeButton = (AppBarButton)GetTemplateChild("TrackVolumeButton");
            TrackVolumeFlyoutContent = (StackPanel)GetTemplateChild("TrackVolumeFlyoutContent");
            ExportButton = (Button)GetTemplateChild("ExportButton");
            RatingHost = (Border)GetTemplateChild("RatingHost");
            _exportProgressBar = (ProgressBar)GetTemplateChild("ExportProgressBar");
            _leftTools = (StackPanel)GetTemplateChild("LeftTools");
            SpeedSelectButton = (Button)GetTemplateChild("SpeedSelectButton");
            _speedSelectFlyoutContent = (StackPanel)GetTemplateChild("SpeedSelectFlyoutContent");
            PlaybackRateSlider = (Slider)GetTemplateChild("PlaybackRateSlider");
            _playbackRateTickLabelsCanvas = (Canvas)GetTemplateChild("PlaybackRateTickLabelsCanvas");
            FullScreenButton = (AppBarButton)GetTemplateChild("FullScreenButton");
            SidePanelButton = (AppBarButton)GetTemplateChild("SidePanelButton");
            PinControlBarButton = (AppBarButton)GetTemplateChild("PinControlBarButton");
            PinControlBarSymbol = (FontIcon)GetTemplateChild("PinControlBarSymbol");
            _transportCommandsRoot = (Grid)GetTemplateChild("TransportCommandsRoot");
            if (_transportCommandsRoot != null && _leftTools != null)
            {
                _transportCommandsRoot.SizeChanged += (_, __) => PlaceLeftTools();
                _leftTools.SizeChanged += (_, __) => PlaceLeftTools();
            }
            FullScreenSymbol = (FontIcon)GetTemplateChild("FullScreenSymbol");

            EnsurePlaybackRateSliderChrome();
            if (_playbackRateTickLabelsCanvas != null)
                _playbackRateTickLabelsCanvas.SizeChanged += (_, __) => LayoutPlaybackRateTickLabels();

            EnsureCustomPlaybackRateFlyout();
        }

        /// <summary>The tools go left of the previous button, or below the buttons when they would cover them.</summary>
        private void PlaceLeftTools()
        {
            double rightOfPlay = _transportCommandsRoot.ColumnDefinitions[2].ActualWidth;
            double free = _transportCommandsRoot.ActualWidth - rightOfPlay - PlayPauseButton.ActualWidth * 2;
            Grid.SetRow(_leftTools, _leftTools.ActualWidth <= free ? 0 : 1);
        }

        public void SetAvailability(ControlAvailability available)
        {
            Enable(available.Playback, PlayPauseButton, PlayPauseButtonOnLeft, ProgressSlider, SpeedSelectButton, _trackVolumeButton);
            Enable(available.Clip, ExportButton);
            Enable(available.Previous, PreviousTrackButton);
            Enable(available.Next, NextTrackButton);

            static void Enable(bool enabled, params Control[] controls)
            {
                foreach (Control control in controls)
                {
                    if (control != null)
                        control.IsEnabled = enabled;
                }
            }
        }

        /// <param name="percent">Null while nothing is exporting.</param>
        public void SetExportProgress(double? percent)
        {
            if (_exportProgressBar == null)
                return;

            _exportProgressBar.Visibility = percent != null ? Visibility.Visible : Visibility.Collapsed;
            _exportProgressBar.Value = percent ?? 0;
        }

        public void SetPlaying(bool playing)
        {
            string glyph = playing ? PauseGlyph : PlayGlyph;
            string name = playing ? "Pause" : "Play";
            if (_playPauseSymbol != null)
                _playPauseSymbol.Glyph = glyph;
            if (_playPauseSymbolLeft != null)
                _playPauseSymbolLeft.Glyph = glyph;
            if (PlayPauseButton != null)
                AutomationProperties.SetName(PlayPauseButton, name);
            if (PlayPauseButtonOnLeft != null)
                AutomationProperties.SetName(PlayPauseButtonOnLeft, name);
        }

        public void SetTimes(TimeSpan position, TimeSpan duration)
        {
            if (TimeElapsed != null)
                TimeElapsed.Text = FormatTime(position);
            if (TimeRemaining != null)
                TimeRemaining.Text = FormatTime(duration - position);
        }

        private static string FormatTime(TimeSpan time)
        {
            if (time < TimeSpan.Zero)
                time = TimeSpan.Zero;
            return time.TotalHours >= 1
                ? time.ToString(@"h\:mm\:ss")
                : time.ToString(@"mm\:ss");
        }

        public void EnsureCustomPlaybackRateFlyout()
        {
            if (SpeedSelectButton == null || PlaybackRateSlider == null)
                return;

            if (_transportRates.Count == 0)
                RebuildPlaybackRateFlyout();
        }

        public void RebuildPlaybackRateFlyout(double? currentRate = null)
        {
            if (SpeedSelectButton == null || PlaybackRateSlider == null)
                return;

            _transportRates.Clear();
            _transportRates.AddRange(PlaybackRates.All);

            int lastIndex = Math.Max(0, _transportRates.Count - 1);
            PlaybackRateSlider.Minimum = 0;
            PlaybackRateSlider.Maximum = lastIndex;
            PlaybackRateSlider.StepFrequency = 1;
            PlaybackRateSlider.SmallChange = 1;
            PlaybackRateSlider.LargeChange = 1;
            PlaybackRateSlider.TickFrequency = 1;
            PlaybackRateSlider.TickPlacement = TickPlacement.BottomRight;

            RebuildPlaybackRateTickLabels();

            if (_speedSelectFlyoutContent != null)
                _speedSelectFlyoutContent.MinWidth = Math.Max(280, _transportRates.Count * 32);

            _syncingPlaybackRateSlider = true;
            try
            {
                if (currentRate.HasValue)
                    PlaybackRateSlider.Value = IndexOfRate(PlaybackRates.SnapToNearestTransportRate(currentRate.Value));
                else if (_transportRates.Count > 0)
                    PlaybackRateSlider.Value = IndexOfRate(1);
            }
            finally
            {
                _syncingPlaybackRateSlider = false;
            }

            UpdatePlaybackRateThumbToolTip();
            LayoutPlaybackRateTickLabels();
        }

        public void SetPlaybackRateSelection(double rate)
        {
            if (SpeedSelectButton != null)
            {
                SpeedSelectButton.Content = FormatPlaybackRate(rate);
                AutomationProperties.SetName(SpeedSelectButton, $"Playback speed, {FormatPlaybackRate(rate)}");
            }

            if (PlaybackRateSlider == null || _transportRates.Count == 0)
                return;

            _syncingPlaybackRateSlider = true;
            PlaybackRateSlider.Value = IndexOfRate(rate);
            _syncingPlaybackRateSlider = false;
            UpdatePlaybackRateThumbToolTip();
        }

        public bool TryGetSelectedPlaybackRate(out double rate)
        {
            if (PlaybackRateSlider == null || _transportRates.Count == 0)
            {
                rate = 1;
                return false;
            }

            int index = (int)Math.Round(PlaybackRateSlider.Value);
            index = Math.Clamp(index, 0, _transportRates.Count - 1);
            rate = _transportRates[index];
            return true;
        }

        public bool IsSyncingPlaybackRateSlider => _syncingPlaybackRateSlider;

        private void EnsurePlaybackRateSliderChrome()
        {
            if (PlaybackRateSlider == null || _playbackRateSliderChromeHooked)
                return;

            PlaybackRateSlider.Loaded += PlaybackRateSlider_Loaded;
            PlaybackRateSlider.SizeChanged += PlaybackRateSlider_SizeChanged;
            PlaybackRateSlider.PointerPressed += PlaybackRateSlider_PointerPressed;
            PlaybackRateSlider.PointerReleased += PlaybackRateSlider_PointerReleased;
            PlaybackRateSlider.PointerCanceled += PlaybackRateSlider_PointerCanceled;
            PlaybackRateSlider.RegisterPropertyChangedCallback(
                RangeBase.ValueProperty,
                (_, __) => OnPlaybackRateSliderValueChanged());
            _playbackRateSliderChromeHooked = true;
        }

        private void PlaybackRateSlider_Loaded(object sender, RoutedEventArgs e)
        {
            EnsurePlaybackRateThumbToolTip();
            UpdatePlaybackRateThumbToolTip();
            LayoutPlaybackRateTickLabels();
        }

        private void PlaybackRateSlider_SizeChanged(object sender, SizeChangedEventArgs e) =>
            LayoutPlaybackRateTickLabels();

        private void PlaybackRateSlider_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
            OpenPlaybackRateThumbToolTip();

        private void PlaybackRateSlider_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
            ClosePlaybackRateThumbToolTip();

        private void PlaybackRateSlider_PointerCanceled(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
            ClosePlaybackRateThumbToolTip();

        private void OnPlaybackRateSliderValueChanged()
        {
            if (_syncingPlaybackRateSlider)
                return;

            UpdatePlaybackRateThumbToolTip();
        }

        private void EnsurePlaybackRateThumbToolTip()
        {
            _playbackRateThumb ??= FindDescendant<Thumb>(PlaybackRateSlider);
            if (_playbackRateThumb == null)
                return;

            _playbackRateThumbToolTip ??= new ToolTip();
            ToolTipService.SetToolTip(_playbackRateThumb, _playbackRateThumbToolTip);
            ToolTipService.SetPlacement(_playbackRateThumb, PlacementMode.Top);
        }

        private void OpenPlaybackRateThumbToolTip()
        {
            UpdatePlaybackRateThumbToolTip();
            if (_playbackRateThumbToolTip != null)
                _playbackRateThumbToolTip.IsOpen = true;
        }

        private void ClosePlaybackRateThumbToolTip()
        {
            if (_playbackRateThumbToolTip != null)
                _playbackRateThumbToolTip.IsOpen = false;
        }

        private void UpdatePlaybackRateThumbToolTip()
        {
            EnsurePlaybackRateThumbToolTip();
            if (_playbackRateThumbToolTip == null || !TryGetSelectedPlaybackRate(out double rate))
                return;

            _playbackRateThumbToolTip.Content = CreatePlaybackRateLabel(rate, 12);
        }

        private void RebuildPlaybackRateTickLabels()
        {
            if (_playbackRateTickLabelsCanvas == null)
                return;

            _playbackRateTickLabelsCanvas.Children.Clear();

            for (int i = 0; i < _transportRates.Count; i++)
            {
                double rate = _transportRates[i];
                var label = CreatePlaybackRateLabel(rate, 10);
                label.Tag = i;
                _playbackRateTickLabelsCanvas.Children.Add(label);
            }
        }

        private void LayoutPlaybackRateTickLabels()
        {
            if (_playbackRateTickLabelsCanvas == null || _transportRates.Count == 0)
                return;

            double width = _playbackRateTickLabelsCanvas.ActualWidth;
            if (width <= 0)
                return;

            double trackLength = Math.Max(0, width - SliderThumbWidth);
            double thumbInset = SliderThumbWidth / 2;
            int lastIndex = Math.Max(1, _transportRates.Count - 1);
            double maxHeight = 0;

            foreach (UIElement child in _playbackRateTickLabelsCanvas.Children)
            {
                if (child is not TextBlock label || label.Tag is not int index)
                    continue;

                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double fraction = (double)index / lastIndex;
                double centerX = thumbInset + (fraction * trackLength);
                Canvas.SetLeft(label, centerX - (label.DesiredSize.Width / 2));
                Canvas.SetTop(label, 0);
                maxHeight = Math.Max(maxHeight, label.DesiredSize.Height);
            }

            if (maxHeight > 0)
                _playbackRateTickLabelsCanvas.Height = maxHeight;
        }

        private TextBlock CreatePlaybackRateLabel(double rate, double fontSize)
        {
            bool isNormalSpeed = Math.Abs(rate - 1) < 0.001;
            return new TextBlock
            {
                Text = FormatPlaybackRate(rate),
                FontSize = fontSize,
                TextWrapping = TextWrapping.NoWrap,
                FontWeight = isNormalSpeed ? FontWeights.Bold : FontWeights.Normal,
                Opacity = isNormalSpeed ? 1 : 0.85,
            };
        }

        internal static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
                return null;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                    return match;

                var descendant = FindDescendant<T>(child);
                if (descendant != null)
                    return descendant;
            }

            return null;
        }

        private int IndexOfRate(double rate)
        {
            double snapped = PlaybackRates.SnapToNearestTransportRate(rate);
            for (int i = 0; i < _transportRates.Count; i++)
            {
                if (Math.Abs(_transportRates[i] - snapped) < 0.001)
                    return i;
            }

            for (int i = 0; i < _transportRates.Count; i++)
            {
                if (Math.Abs(_transportRates[i] - 1) < 0.001)
                    return i;
            }

            return 0;
        }

        private static string FormatPlaybackRate(double rate) => PlaybackRates.Format(rate);
    }
}
