using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Core;
using static TrackMixerv2.PlaylistHelper;

namespace TrackMixerv2
{
    public sealed partial class MixerPage : Page
    {
        Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue;
        TabViewItem? tabViewItem;
        bool initialLoaded = false;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _holdKeyTimer;
        private readonly HoldChordTracker _boostHold = new();
        private readonly HoldChordTracker _slowHold = new();
        private double? _appliedHoldRate;
        List<RangeBaseValueChangedEventHandler> VolumeSliderChangedHandlers = new List<RangeBaseValueChangedEventHandler>();
        List<RangeBaseValueChangedEventHandler> FlyoutVolumeSliderChangedHandlers = new List<RangeBaseValueChangedEventHandler>();
        List<Slider> VolumeSliders = new List<Slider>();
        List<Slider> FlyoutVolumeSliders = new List<Slider>();
        bool syncingVolumeSliders;
        private const double FlyoutVolumeTrackLabelWidth = 96;
        List<double> CachedSliderValues = new List<double>();
        private bool suppressRatingSave;
        private long ratingValueChangedToken;
        private KeybindAction? _recordingKeybindAction;
        private TextBlock? _recordingKeybindShortcutBlock;
        private Border? _recordingKeybindCell;
        private readonly KeybindHoldRecordingState _holdRecordingState = new();
        private CancellationTokenSource? _holdModifierRecordingCts;
        private bool _mixerToolsInTransport;
        private bool _isFullScreen;
        private bool _deleteConfirmed;
        private TextBlock? _deleteButtonLabel;
        private Thickness _exportButtonPadding;
        private Thickness _deleteButtonPadding;
        private HorizontalAlignment _exportHorizontalAlignment;
        private HorizontalAlignment _deleteHorizontalAlignment;
        private double _exportMinWidth;
        private double _deleteMinWidth;
        private double _ratingSliderWidth;
        private double _ratingSliderMinWidth;
        private double _ratingSliderMaxWidth;
        private double _ratingControlsMinWidth;
        bool syncingSuppressRootFolderPromptCheckBox;
        private readonly List<double> _editingTransportRates = new();
        private bool _deleteFlyoutWasPlaying;
        private const double MinimumWidthForSidePanel = 780;
        private int _playlistRefresh;
        private List<PlaylistRow> _playlistRows = [];
        private (string Clip, int Index) _followedClip;
        private bool _openedFromPlaylist;
        private ExportForm? _exportForm;
        private Border? _exportFormHost;
        private ClipState _clipState = ClipState.Loading;
        private bool _hasPrevious = true;
        private bool _hasNext = true;
        public string path;
        public MixerPage(string path)
        {
            this.InitializeComponent();
            dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            this.path = path;
            VideoTitle.Text = Helper.GetTitleFromPath(path);
            _holdKeyTimer = dispatcherQueue.CreateTimer();
            _holdKeyTimer.Interval = TimeSpan.FromMilliseconds(20);
            _holdKeyTimer.Tick += (_, _) => UpdateHoldKeys();
            MixedMediaPlayer.Loaded += MixedMediaPlayer_Loaded;
            MixedMediaPlayer.FullScreenToggleRequested += MixedMediaPlayer_FullScreenToggleRequested;
            MixedMediaPlayer.SidePanelToggleRequested += MixedMediaPlayer_SidePanelToggleRequested;
            MixedMediaPlayer.ControlBarPinToggleRequested += MixedMediaPlayer_ControlBarPinToggleRequested;
            MixedMediaPlayer.ControlBarSizeChanged += MixedMediaPlayer_ControlBarSizeChanged;
            MixedMediaPlayer.MediaOpening += MixedMediaPlayer_MediaOpening;
            MixedMediaPlayer.MediaLoaded += MixedMediaPlayer_MediaLoaded;
            MixedMediaPlayer.MediaUnavailable += MixedMediaPlayer_MediaUnavailable;
            MixedMediaPlayer.PlaybackStateChanged += MixedMediaPlayer_PlaybackStateChanged;
            MixedMediaPlayer.PlaylistConfig.PropertyChanged += PlaylistConfig_PropertyChanged;
            ratingValueChangedToken = RatingSlider.RegisterPropertyChangedCallback(RangeBase.ValueProperty, OnRatingValueChanged);
            PlaylistFilterTimeValue.ValueChanged += PlaylistFilterTimeValue_ValueChanged;
            PlaylistFilterTimeUnit.SelectionChanged += PlaylistFilterTimeUnit_SelectionChanged;
            PlaylistSort.SelectionChanged += PlaylistSort_SelectionChanged;
            PlaylistSubfolderToggle.Click += PlaylistSubfolderToggle_Click;
            PreferencesDialog.Opened += PreferencesDialog_Opened;
            PreferencesDialog.PrimaryButtonClick += PreferencesDialog_PrimaryButtonClick;
            LoadMetadata(path);
            ExportItems.ItemsSource = MainWindow.Exports.Jobs;
            MainWindow.Exports.Changed += Exports_Changed;
            UpdateExportDisplay();
            PlaylistItems.SizeChanged += (_, _) =>
            {
                FollowCurrentClip();
                dispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateCurrentClipButton);
            };
            PlaylistItems.Loaded += PlaylistItems_Loaded;
            Loaded += MixerPage_Loaded;
            SizeChanged += (_, _) =>
            {
                if (MixedMediaPlayer != null)
                    ApplySidePanelState();
            };
            Unloaded += MixerPage_Unloaded;
            KeybindRecordingCapture.PreviewKeyDown += KeybindRecordingCapture_PreviewKeyDown;
            KeybindRecordingCapture.PreviewKeyUp += KeybindRecordingCapture_PreviewKeyUp;
        }

        private void MixerPage_Loaded(object sender, RoutedEventArgs e)
        {
            KeybindApplicator.ApplyToMixerPage(this);
            RefreshKeybindList();
            ApplyControlBarPinState();
            // The list is back at the top when its tab is shown again.
            _followedClip = default;
            FollowCurrentClip();
            RefreshPlaylist();
            _holdKeyTimer.Start();
        }

        private void MixerPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _holdKeyTimer.Stop();
            ReleaseHoldKeys();
        }

        private void KeybindRecordingCapture_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (TryHandleKeybindRecordingKeyDown(e))
                e.Handled = true;
        }

        private void KeybindRecordingCapture_PreviewKeyUp(object sender, KeyRoutedEventArgs e)
        {
            if (TryHandleKeybindRecordingKeyUp(e))
                e.Handled = true;
        }

        // The step-size boxes have no Maximum, so a plain (int) cast could overflow.
        private static int ReadWholeNumber(NumberBox numberBox) =>
            (int)Math.Round(Math.Clamp(numberBox.Value, numberBox.Minimum, int.MaxValue));

        private void PreferencesDialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
        {
            NumberBoxHelper.SetValue(SkipSecondsNumberBox, LocalSettingsStore.GetSkipSeconds());
            NumberBoxHelper.SetValue(FineSkipSecondsNumberBox, LocalSettingsStore.GetFineSkipSeconds());
            NumberBoxHelper.SetValue(VolumeStepSizeNumberBox, LocalSettingsStore.GetSliderStepSize(LocalSettingsStore.Keys.VolumeSliderStepSize));
            NumberBoxHelper.SetValue(RatingStepSizeNumberBox, LocalSettingsStore.GetSliderStepSize(LocalSettingsStore.Keys.RatingSliderStepSize));
            NumberBoxHelper.SetValue(ProgressStepSizeNumberBox, LocalSettingsStore.GetSliderStepSize(LocalSettingsStore.Keys.ProgressSliderStepSize));
        }

        private void PreferencesDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            NumberBoxHelper.CommitTypedText(SkipSecondsNumberBox);
            NumberBoxHelper.CommitTypedText(FineSkipSecondsNumberBox);
            NumberBoxHelper.CommitTypedText(VolumeStepSizeNumberBox);
            NumberBoxHelper.CommitTypedText(RatingStepSizeNumberBox);
            NumberBoxHelper.CommitTypedText(ProgressStepSizeNumberBox);
        }

        private async void Preferences_Click(object sender, RoutedEventArgs e)
        {
            ShowAdvancedSettingsCheckBox.IsChecked = false;
            AdvancedPreferencesPanel.Visibility = Visibility.Collapsed;
            LoadTransportRatesEditor();
            PopulateHoldSpeedRateComboBoxes();
            SelectHoldSpeedRate(SpeedBoostRateComboBox, LocalSettingsStore.GetSpeedBoostRate());
            SelectHoldSpeedRate(SpeedSlowRateComboBox, LocalSettingsStore.GetSpeedSlowRate());
            ConfigurePreferencesScrollArea();

            var wasPlaying = PauseMediaIfPlaying();
            try
            {
                var result = await ContentDialogPresenter.ShowAsync(PreferencesDialog);

                if (result == ContentDialogResult.Primary)
                {
                    LocalSettingsStore.SetBool(LocalSettingsStore.Keys.DragAndDropOnNewTab, DragAndDropCheckBox.IsChecked ?? false);
                    LocalSettingsStore.SetBool(LocalSettingsStore.Keys.DoubleClickOnNewTab, DoubleClickCheckBox.IsChecked ?? false);
                    LocalSettingsStore.SetSkipSeconds((int)Math.Round(SkipSecondsNumberBox.Value));
                    LocalSettingsStore.SetFineSkipSeconds((int)Math.Round(FineSkipSecondsNumberBox.Value));
                    LocalSettingsStore.SetSliderStepSize(LocalSettingsStore.Keys.VolumeSliderStepSize, ReadWholeNumber(VolumeStepSizeNumberBox));
                    LocalSettingsStore.SetSliderStepSize(LocalSettingsStore.Keys.RatingSliderStepSize, ReadWholeNumber(RatingStepSizeNumberBox));
                    LocalSettingsStore.SetSliderStepSize(LocalSettingsStore.Keys.ProgressSliderStepSize, ReadWholeNumber(ProgressStepSizeNumberBox));

                    double boostRate = GetSelectedHoldSpeedRate(
                        SpeedBoostRateComboBox,
                        LocalSettingsStore.DefaultSpeedBoostRate);
                    double slowRate = GetSelectedHoldSpeedRate(
                        SpeedSlowRateComboBox,
                        LocalSettingsStore.DefaultSpeedSlowRate);

                    LocalSettingsStore.SetTransportRates(_editingTransportRates);
                    PopulateHoldSpeedRateComboBoxes();
                    LocalSettingsStore.SetSpeedBoostRate(boostRate);
                    LocalSettingsStore.SetSpeedSlowRate(slowRate);
                    SelectHoldSpeedRate(SpeedBoostRateComboBox, LocalSettingsStore.GetSpeedBoostRate());
                    SelectHoldSpeedRate(SpeedSlowRateComboBox, LocalSettingsStore.GetSpeedSlowRate());
                    ApplyTransportPlaybackRates();
                    RefreshKeybindList();
                }
            }
            finally
            {
                ResumeMediaIfWasPlaying(wasPlaying);
            }
        }

        private void ConfigurePreferencesScrollArea()
        {
            double viewportHeight = PageRootGrid.XamlRoot?.Size.Height ?? 0;
            if (viewportHeight <= 0 && MainWindow.Instance?.Content is FrameworkElement windowRoot)
                viewportHeight = windowRoot.ActualHeight;

            if (viewportHeight <= 0)
                return;

            // Fixed scroll height keeps the dialog from jumping vertically when advanced
            // settings expand; width is left to flow naturally with WinUI's ContentDialog.
            double scrollHeight = viewportHeight * 0.42;
            PreferencesScrollViewer.MaxHeight = scrollHeight;
            PreferencesScrollViewer.MinHeight = scrollHeight;
        }

        private void ShowAdvancedSettingsCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            bool showAdvanced = ShowAdvancedSettingsCheckBox.IsChecked == true;
            AdvancedPreferencesPanel.Visibility = showAdvanced
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (showAdvanced)
                RefreshTransportRatesList();
        }

        private void LoadTransportRatesEditor()
        {
            _editingTransportRates.Clear();
            _editingTransportRates.AddRange(PlaybackRates.All);
            RefreshTransportRatesList();
            TransportRateAddBox.Text = string.Empty;
        }

        private void RefreshTransportRatesList()
        {
            TransportRatesPanel.Children.Clear();

            if (_editingTransportRates.Count == 0)
                return;

            double panelWidth = PreferencesContentPanel.ActualWidth;
            if (panelWidth <= 0)
                panelWidth = TransportRatesPanel.ActualWidth;
            if (panelWidth <= 0)
                panelWidth = 360;

            const double chipWidth = 78;
            int columns = Math.Clamp((int)Math.Floor(panelWidth / chipWidth), 3, 6);
            int rows = (int)Math.Ceiling(_editingTransportRates.Count / (double)columns);

            var grid = new Grid
            {
                ColumnSpacing = 6,
                RowSpacing = 6,
            };
            for (int column = 0; column < columns; column++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int row = 0; row < rows; row++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int index = 0; index < _editingTransportRates.Count; index++)
            {
                var chip = CreateTransportRateChip(_editingTransportRates[index]);
                Grid.SetRow(chip, index / columns);
                Grid.SetColumn(chip, index % columns);
                grid.Children.Add(chip);
            }

            TransportRatesPanel.Children.Add(grid);
        }

        private Border CreateTransportRateChip(double rate)
        {
            bool isRequired = Math.Abs(rate - 1) < 0.001;

            var chipGrid = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
            };
            chipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            chipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            chipGrid.Children.Add(new TextBlock
            {
                Text = PlaybackRates.Format(rate),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = isRequired
                    ? Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
                    : Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush,
            });

            if (!isRequired)
            {
                var removeButton = new Button
                {
                    Content = "×",
                    Tag = rate,
                    Padding = new Thickness(4, 0, 0, 0),
                    MinWidth = 22,
                    MinHeight = 22,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                removeButton.Click += RemoveTransportRate_Click;
                Grid.SetColumn(removeButton, 1);
                chipGrid.Children.Add(removeButton);
            }

            return new Border
            {
                Padding = new Thickness(8, 4, 6, 4),
                CornerRadius = new CornerRadius(4),
                Background = isRequired
                    ? Application.Current.Resources["ControlFillColorDefaultBrush"] as Brush
                    : Application.Current.Resources["ControlFillColorSecondaryBrush"] as Brush,
                Opacity = isRequired ? 0.9 : 1,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = chipGrid,
            };
        }

        private void RemoveTransportRate_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: double rate })
                return;

            if (Math.Abs(rate - 1) < 0.001)
                return;

            _editingTransportRates.RemoveAll(item => Math.Abs(item - rate) < 0.001);
            RefreshTransportRatesEditorUi();
        }

        private void TransportRateAddBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            if (!DecimalInput.TryParse(args.QueryText, out double rate) || !PlaybackRates.IsValidTransportRate(rate))
                return;

            rate = Math.Round(rate, 2);
            if (_editingTransportRates.Any(item => Math.Abs(item - rate) < 0.001))
                return;

            _editingTransportRates.Add(rate);
            _editingTransportRates.Sort();
            RefreshTransportRatesEditorUi();
            sender.Text = string.Empty;
        }

        private void ResetTransportRates_Click(object sender, RoutedEventArgs e)
        {
            _editingTransportRates.Clear();
            _editingTransportRates.AddRange(PlaybackRates.Defaults);
            RefreshTransportRatesEditorUi();
        }

        private void RefreshTransportRatesEditorUi()
        {
            RefreshTransportRatesList();
            RefreshHoldSpeedRateComboBoxesFromEditing();
        }

        private void RefreshHoldSpeedRateComboBoxesFromEditing()
        {
            double selectedBoost = GetSelectedHoldSpeedRate(
                SpeedBoostRateComboBox,
                LocalSettingsStore.DefaultSpeedBoostRate);
            double selectedSlow = GetSelectedHoldSpeedRate(
                SpeedSlowRateComboBox,
                LocalSettingsStore.DefaultSpeedSlowRate);

            PopulateHoldSpeedRateComboBoxes(_editingTransportRates);

            SelectHoldSpeedRate(
                SpeedBoostRateComboBox,
                PlaybackRates.SnapBoostFromRates(selectedBoost, _editingTransportRates));
            SelectHoldSpeedRate(
                SpeedSlowRateComboBox,
                PlaybackRates.SnapSlowFromRates(selectedSlow, _editingTransportRates));
        }

        private void ApplyTransportPlaybackRates()
        {
            MixedMediaPlayer.customMixedMediaPlayerControl?.RebuildPlaybackRateFlyout(MixedMediaPlayer.PlaybackRate);
        }

        private void PopulateHoldSpeedRateComboBoxes(IEnumerable<double>? transportRates = null)
        {
            IEnumerable<double> rates = transportRates ?? PlaybackRates.All;

            SpeedBoostRateComboBox.Items.Clear();
            foreach (double rate in PlaybackRates.GetBoostRatesFrom(rates))
                SpeedBoostRateComboBox.Items.Add(CreateHoldSpeedRateComboBoxItem(rate));

            SpeedSlowRateComboBox.Items.Clear();
            foreach (double rate in PlaybackRates.GetSlowRatesFrom(rates))
                SpeedSlowRateComboBox.Items.Add(CreateHoldSpeedRateComboBoxItem(rate));
        }

        private static ComboBoxItem CreateHoldSpeedRateComboBoxItem(double rate) =>
            new()
            {
                Content = PlaybackRates.Format(rate),
                Tag = rate,
            };

        private static void SelectHoldSpeedRate(ComboBox comboBox, double rate)
        {
            for (int i = 0; i < comboBox.Items.Count; i++)
            {
                if (comboBox.Items[i] is ComboBoxItem { Tag: double itemRate }
                    && Math.Abs(itemRate - rate) < 0.001)
                {
                    comboBox.SelectedIndex = i;
                    return;
                }
            }

            comboBox.SelectedIndex = comboBox.Items.Count > 0 ? 0 : -1;
        }

        private static double GetSelectedHoldSpeedRate(ComboBox comboBox, double fallback)
        {
            if (comboBox.SelectedItem is ComboBoxItem { Tag: double rate })
                return rate;

            return fallback;
        }

        private void MixedMediaPlayer_FullScreenToggleRequested(object? sender, EventArgs e)
        {
            MainWindow.Instance?.TogglePlayerFullScreen(MixedMediaPlayer);
        }

        private void MixedMediaPlayer_SidePanelToggleRequested(object? sender, EventArgs e) =>
            ToggleLayoutSetting(LocalSettingsStore.Keys.SidePanelCollapsed);

        private void MixedMediaPlayer_ControlBarPinToggleRequested(object? sender, EventArgs e)
        {
            ToggleLayoutSetting(LocalSettingsStore.Keys.ControlBarUnpinned);
            ApplyControlBarPinState();
        }

        private void MixedMediaPlayer_ControlBarSizeChanged(object? sender, EventArgs e) => ApplySidePanelState();

        private void ToggleLayoutSetting(string key)
        {
            LocalSettingsStore.SetBool(key, !LocalSettingsStore.GetBool(key));
            ApplySidePanelState();
        }

        private void ApplyControlBarPinState()
        {
            MixedMediaPlayer.SetControlBarPinned(!LocalSettingsStore.GetBool(LocalSettingsStore.Keys.ControlBarUnpinned));
            ApplySidePanelState();
        }

        public void SetFullScreen(bool isFullScreen)
        {
            _isFullScreen = isFullScreen;
            ApplySidePanelState();
        }

        // Other tabs pick up a changed setting when they are shown, through MixerPage_Loaded.
        private void ApplySidePanelState()
        {
            bool fits = ActualWidth == 0 || ActualWidth >= MinimumWidthForSidePanel;
            bool collapsed = !fits || LocalSettingsStore.GetBool(LocalSettingsStore.Keys.SidePanelCollapsed);
            if (collapsed)
                CancelKeybindRecording();
            SidePanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            MixedMediaPlayer.SetSidePanelWidth(collapsed ? 0 : SidePanel.Width, fits);
            SetTransportToolsVisible(_isFullScreen || collapsed);
            HostExportForm();
        }

        private void SetTransportToolsVisible(bool visible)
        {
            var control = MixedMediaPlayer?.customMixedMediaPlayerControl;
            if (control?.FullscreenMixerToolsHost == null)
                return;

            if (visible && !_mixerToolsInTransport)
                MoveMixerToolsToTransport(control);
            else if (!visible && _mixerToolsInTransport)
                RestoreMixerToolsToSidePanel();
        }

        private void MoveMixerToolsToTransport(MixedMediaPlayerControl control)
        {
            _deleteButtonLabel ??= GetButtonLabel(DeleteVideoButton);

            ExportDeleteRow.Children.Remove(ExportButton);
            ExportDeleteRow.Children.Remove(DeleteVideoButton);
            MixerToolsGrid.Children.Remove(RatingControlsGrid);

            control.FullscreenMixerToolsLeadingHost.Children.Add(ExportButton);
            control.FullscreenMixerToolsLeadingHost.Children.Add(DeleteVideoButton);
            control.FullscreenMixerToolsTrailingHost.Children.Add(RatingControlsGrid);

            control.FullscreenMixerToolsHost.Visibility = Visibility.Visible;
            ApplyFullscreenCompactStyles();
            _mixerToolsInTransport = true;
            UpdateExportDisplay();
        }

        private void RestoreMixerToolsToSidePanel()
        {
            var control = MixedMediaPlayer?.customMixedMediaPlayerControl;
            if (control == null)
                return;

            control.FullscreenMixerToolsLeadingHost.Children.Remove(ExportButton);
            control.FullscreenMixerToolsLeadingHost.Children.Remove(DeleteVideoButton);
            control.FullscreenMixerToolsTrailingHost.Children.Remove(RatingControlsGrid);

            ExportDeleteRow.Children.Add(ExportButton);
            Grid.SetColumn(ExportButton, 0);
            ExportDeleteRow.Children.Add(DeleteVideoButton);
            Grid.SetColumn(DeleteVideoButton, 1);

            MixerToolsGrid.Children.Add(RatingControlsGrid);

            control.FullscreenMixerToolsHost.Visibility = Visibility.Collapsed;
            RestoreFullscreenCompactStyles();
            _mixerToolsInTransport = false;
            UpdateExportDisplay();
        }

        private static TextBlock? GetButtonLabel(Button button)
        {
            if (button.Content is StackPanel stackPanel
                && stackPanel.Children.Count > 1
                && stackPanel.Children[1] is TextBlock label)
            {
                return label;
            }

            return null;
        }

        private void ApplyFullscreenCompactStyles()
        {
            _exportButtonPadding = ExportButton.Padding;
            _exportHorizontalAlignment = ExportButton.HorizontalAlignment;
            _exportMinWidth = ExportButton.MinWidth;
            ExportButton.Padding = new Thickness(8);
            ExportButton.HorizontalAlignment = HorizontalAlignment.Center;
            ExportButton.VerticalAlignment = VerticalAlignment.Center;
            ExportButton.MinWidth = 36;
            ExportButton.MinHeight = 36;
            ExportButtonLabel.Visibility = Visibility.Collapsed;

            _deleteButtonPadding = DeleteVideoButton.Padding;
            _deleteHorizontalAlignment = DeleteVideoButton.HorizontalAlignment;
            _deleteMinWidth = DeleteVideoButton.MinWidth;
            DeleteVideoButton.Padding = new Thickness(8);
            DeleteVideoButton.HorizontalAlignment = HorizontalAlignment.Center;
            DeleteVideoButton.VerticalAlignment = VerticalAlignment.Center;
            DeleteVideoButton.MinWidth = 36;
            DeleteVideoButton.MinHeight = 36;
            if (_deleteButtonLabel != null)
                _deleteButtonLabel.Visibility = Visibility.Collapsed;

            _ratingSliderWidth = RatingSlider.Width;
            _ratingSliderMinWidth = RatingSlider.MinWidth;
            _ratingSliderMaxWidth = RatingSlider.MaxWidth;
            _ratingControlsMinWidth = RatingControlsGrid.MinWidth;
            RatingSlider.Width = 112;
            RatingSlider.MinWidth = 96;
            RatingSlider.MaxWidth = 128;
            RatingControlsGrid.MinWidth = 140;
        }

        private void RestoreFullscreenCompactStyles()
        {
            ExportButton.Padding = _exportButtonPadding;
            ExportButton.HorizontalAlignment = _exportHorizontalAlignment;
            ExportButton.MinWidth = _exportMinWidth;
            ExportButton.MinHeight = 0;
            ExportButton.VerticalAlignment = VerticalAlignment.Stretch;
            ExportButtonLabel.Visibility = Visibility.Visible;

            DeleteVideoButton.Padding = _deleteButtonPadding;
            DeleteVideoButton.HorizontalAlignment = _deleteHorizontalAlignment;
            DeleteVideoButton.MinWidth = _deleteMinWidth;
            DeleteVideoButton.MinHeight = 0;
            DeleteVideoButton.VerticalAlignment = VerticalAlignment.Stretch;
            if (_deleteButtonLabel != null)
                _deleteButtonLabel.Visibility = Visibility.Visible;

            RatingSlider.Width = _ratingSliderWidth;
            RatingSlider.MinWidth = _ratingSliderMinWidth;
            RatingSlider.MaxWidth = _ratingSliderMaxWidth;
            RatingControlsGrid.MinWidth = _ratingControlsMinWidth;

        }

        private async void OpenLink_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem item && item.Tag is string url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var options = new LauncherOptions {};
                await Launcher.LaunchUriAsync(uri, options);
            }
        }
        private void DeleteConfirmationFlyout_Opened(object sender, object e)
        {
            _deleteFlyoutWasPlaying = PauseMediaIfPlaying();
        }

        // Polled on the UI thread: key state is per input thread, and only the visible tab may
        // react, so background tabs never change their speed.
        private void UpdateHoldKeys()
        {
            var player = MixedMediaPlayer;
            if (player == null)
                return;

            bool allowed = MainWindow.MainWindowActivated
                && !KeybindRecordingGate.IsRecording
                && MainWindow.Instance?.ActiveMixerPage == this
                && !IsTextEntryFocused();
            TimeSpan now = TimeSpan.FromMilliseconds(Environment.TickCount64);
            bool boost = UpdateHold(_boostHold, KeybindAction.SpeedBoost, allowed, now);
            bool slow = UpdateHold(_slowHold, KeybindAction.SpeedSlow, allowed, now);
            double? rate = boost
                ? LocalSettingsStore.GetSpeedBoostRate()
                : slow ? LocalSettingsStore.GetSpeedSlowRate() : null;
            if (rate == _appliedHoldRate)
                return;

            _appliedHoldRate = rate;
            if (rate is double holdRate)
                player.BeginTemporaryRate(holdRate);
            else
                player.EndTemporaryRate();
        }

        private static bool UpdateHold(HoldChordTracker tracker, KeybindAction action, bool allowed, TimeSpan now)
        {
            KeybindChord chord = KeybindStore.Get(action);
            return tracker.Update(allowed && IsHoldChordActive(chord), KeybindHoldRules.IsModifierOnlyChord(chord), now);
        }

        private void ReleaseHoldKeys()
        {
            _boostHold.Reset();
            _slowHold.Reset();
            if (_appliedHoldRate == null)
                return;

            _appliedHoldRate = null;
            MixedMediaPlayer?.EndTemporaryRate();
        }

        /// <summary>Called for every non-modifier key press so Ctrl+key chords cancel a Ctrl-only hold.</summary>
        internal void NotifyNonModifierKeyDown()
        {
            _boostHold.NotifyOtherKeyPressed();
            _slowHold.NotifyOtherKeyPressed();
        }

        private bool IsTextEntryFocused() =>
            XamlRoot != null
            && FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused
            && KeybindFocusPolicy.Classify(focused) == FocusedControlKind.TextEntry;

        private async void DeleteVideoConfirmation_Click(object sender, RoutedEventArgs e)
        {
            // An export of this clip can start from another tab while the question is open.
            _deleteConfirmed = Available.Delete;
            DeleteConfirmationFlyout.Hide();
            if (!_deleteConfirmed)
                return;

            string deletedPath = path;
            if (string.IsNullOrWhiteSpace(deletedPath))
                return;

            SetClipState(ClipState.Deleting);
            foreach (Slider slider in VolumeSliders.Concat(FlyoutVolumeSliders))
                slider.IsEnabled = false;
            DetachVolumeControls();
            try
            {
                var config = MixedMediaPlayer.PlaylistConfig;
                Direction primary = MixedMediaPlayer.AutoplayMode == AutoplayMode.Backward
                    ? Direction.Previous
                    : Direction.Next;
                string? targetPath = await ResolveDeleteTargetAsync(config, deletedPath, primary);

                // The players hold the file open; release it before handing it to the shell.
                MixedMediaPlayer.CloseMedia();
                await WaitUntilUnlockedAsync(deletedPath);

                if (File.Exists(deletedPath) && !RecycleBin.TrySend(deletedPath))
                {
                    // Cancelled or failed: keep the clip and its rating.
                    FinishDelete(deletedPath);
                    return;
                }

                PlaylistIndexCache.NotifyMediaDeleted(deletedPath, config.SubfolderOnly);
                TrackMetadataStore.RemoveEntry(AppState.TRACK_METADATA, deletedPath);
                await TrackMetadataStore.PersistAsync(AppState.TRACK_METADATA, AppState.TrackMetadataJson);

                FinishDelete(targetPath);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Deleting '{deletedPath}' failed: {ex}");
                FinishDelete(deletedPath);
            }
        }

        private void FinishDelete(string? nextClip)
        {
            // The tab was closed, or a clip was dropped on it in the meantime.
            if (MixedMediaPlayer == null || _clipState != ClipState.Deleting)
                return;

            if (File.Exists(nextClip))
                OpenNewMedia(nextClip);
            else
                ShowNoClip();
        }

        private void ShowNoClip()
        {
            SetClipState(ClipState.None);
            ClearVolumeRows();
            LoadMetadata();
            CloseExportForm();
            RefreshPlaylist();
        }

        private ControlAvailability Available =>
            ControlAvailability.For(_clipState, MainWindow.Exports.IsExporting(path), _hasPrevious, _hasNext);

        internal bool CanStartExport => Available.StartExport;

        private void SetClipState(ClipState state)
        {
            _clipState = state;
            UpdateControls();
            if (IsExportFormOpen)
                _exportForm!.Validate();
        }

        private void UpdateControls()
        {
            ControlAvailability available = Available;
            MixedMediaPlayer.SetAvailability(available);
            ExportButton.IsEnabled = available.Clip;
            ExportFlyout.IsEnabled = available.Clip;
            RatingSlider.IsEnabled = available.Clip;
            DeleteVideoButton.IsEnabled = available.Delete;
            OpenFileFlyout.IsEnabled = available.Open;
            PlaylistItems.IsEnabled = available.Open;
        }

        private static async Task WaitUntilUnlockedAsync(string filePath)
        {
            for (int attempt = 0; attempt < 20 && File.Exists(filePath); attempt++)
            {
                try
                {
                    using (new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.None))
                        return;
                }
                catch (IOException)
                {
                    await Task.Delay(100);
                }
                catch (UnauthorizedAccessException)
                {
                    return;
                }
            }
        }
        private void DeleteConfirmationFlyout_Closed(object sender, object e)
        {
            if (_deleteConfirmed)
            {
                _deleteConfirmed = false;
                return;
            }

            ResumeMediaIfWasPlaying(_deleteFlyoutWasPlaying);
        }

        private void CancelDelete_Click(object sender, RoutedEventArgs e)
        {
            DeleteConfirmationFlyout.Hide();
        }
        private void PlaylistSubfolderToggle_Click(object sender, RoutedEventArgs e)
        {
            MixedMediaPlayer.PlaylistConfig.SubfolderOnly = PlaylistSubfolderToggle.IsChecked.GetValueOrDefault();
            PrewarmPlaylistIndex(MixedMediaPlayer.PlaylistConfig, path);
            RefreshPlaylist();
        }

        private void PlaylistConfig_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => RefreshPlaylist();

        /// <summary>Clips recorded while another app was in front make next available again.</summary>
        internal void LookForNewClips()
        {
            if (!_hasNext)
                RefreshPlaylist();
        }

        private async void RefreshPlaylist()
        {
            int refresh = ++_playlistRefresh;
            // Dragging the rating slider or skipping quickly asks for many refreshes in a row.
            await Task.Delay(150);
            if (refresh != _playlistRefresh)
                return;

            PlaylistConfig config = MixedMediaPlayer.PlaylistConfig;
            string current = path;
            IReadOnlyList<string> clips = [];
            var neighbors = (Previous: true, Next: true);
            try
            {
                (neighbors, clips) = await Task.Run(() =>
                    (GetNeighbors(config, current), GetClips(config, current)));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Loading the playlist failed: {ex}");
            }
            if (refresh != _playlistRefresh)
                return;

            (_hasPrevious, _hasNext) = neighbors;
            UpdateControls();

            if (!clips.SequenceEqual(_playlistRows.Select(row => row.Path)))
            {
                // Clips that stay in the list keep their image.
                var known = _playlistRows.ToDictionary(row => row.Path, StringComparer.OrdinalIgnoreCase);
                _playlistRows = clips.Select(clip => known.GetValueOrDefault(clip) ?? new PlaylistRow(clip)).ToList();
                PlaylistItems.ItemsSource = _playlistRows;
            }
            MarkCurrentClip();
            FollowCurrentClip();
            // After the scrolling above took effect.
            dispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateCurrentClipButton);
            PlaylistEmptyText.Text = clips.Count > 0 ? "" : DescribeEmptyPlaylist();
            PlaylistEmptyText.Visibility = clips.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private int CurrentRowIndex => _playlistRows.FindIndex(row => IsCurrentClip(row.Path));

        private void MarkCurrentClip() => PlaylistItems.SelectedIndex = CurrentRowIndex;

        private void PlaylistItems_Loaded(object sender, RoutedEventArgs e)
        {
            PlaylistItems.Loaded -= PlaylistItems_Loaded;
            if (MixedMediaPlayerControl.FindDescendant<ScrollViewer>(PlaylistItems) is ScrollViewer scroller)
                scroller.ViewChanged += (_, _) => UpdateCurrentClipButton();
        }

        /// <summary>Scrolls only when the clip or its place in the list changed, so the list can be browsed meanwhile.</summary>
        private void FollowCurrentClip()
        {
            // Nothing scrolls while the panel is hidden; SizeChanged comes back here.
            if (PlaylistItems.ActualHeight == 0 || _playlistRows.Count == 0)
                return;

            var followed = (path, CurrentRowIndex);
            if (followed == _followedClip)
                return;

            _followedClip = followed;
            PlaylistItems.UpdateLayout();
            // Moving the list under the mouse would make a double-click open another clip.
            if (!_openedFromPlaylist || !IsRowInView(_followedClip.Index))
                ScrollToRow(_followedClip.Index);
            _openedFromPlaylist = false;
        }

        private bool IsRowInView(int index) =>
            PlaylistItems.ItemsPanelRoot is ItemsStackPanel panel && index >= panel.FirstVisibleIndex && index <= panel.LastVisibleIndex;

        /// <summary>Leaves the row before it visible too.</summary>
        private void ScrollToRow(int index) =>
            PlaylistItems.ScrollIntoView(_playlistRows[Math.Max(0, index - 1)], ScrollIntoViewAlignment.Leading);

        private void UpdateCurrentClipButton()
        {
            int index = CurrentRowIndex;
            // Before the first layout no row counts as visible.
            bool hasLayout = PlaylistItems.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: >= 0 };
            CurrentClipButton.Visibility = hasLayout && index >= 0 && !IsRowInView(index) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CurrentClipButton_Click(object sender, RoutedEventArgs e) => ScrollToRow(CurrentRowIndex);

        private string DescribeEmptyPlaylist()
        {
            PlaylistConfig config = MixedMediaPlayer.PlaylistConfig;
            if (!config.SubfolderOnly && AppState.ROOT_FOLDERS is not { Count: > 0 })
                return "Add a root folder in the File menu to see your clips here.";

            return config.PlaylistMode == PlaylistMode.Rating
                ? $"No rated clips from the last {PlaylistFilterTimeValue.Value} {PlaylistFilterTimeUnit.SelectedItem}."
                : "No clips found.";
        }

        private bool IsCurrentClip(string clip) => string.Equals(clip, path, StringComparison.OrdinalIgnoreCase);

        private void PlaylistItems_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is PlaylistRow row && !IsCurrentClip(row.Path))
            {
                _openedFromPlaylist = true;
                OpenNewMedia(row.Path);
            }
        }

        private void PlaylistFilterTimeUnit_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyPlaylistTime();

        private void PlaylistFilterTimeValue_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => ApplyPlaylistTime();

        private void ApplyPlaylistTime()
        {
            // An emptied NumberBox has no number.
            if (double.IsNaN(PlaylistFilterTimeValue.Value))
                return;

            MixedMediaPlayer.PlaylistConfig.TimeSpan = TimeSpanFromUnitValue((TimeUnit)PlaylistFilterTimeUnit.SelectedIndex, PlaylistFilterTimeValue.Value);
        }

        private void PlaylistSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool rating = PlaylistSort.SelectedIndex == 1;
            PlaylistFilterTime.Visibility = rating ? Visibility.Visible : Visibility.Collapsed;
            MixedMediaPlayer.PlaylistConfig.PlaylistMode = rating ? PlaylistMode.Rating : PlaylistMode.Chrono;
            if (rating)
                ApplyPlaylistTime();
        }

        public void OpenNewMedia(string path) => MixedMediaPlayer.OpenMedia(path);

        // Loaded fires again whenever the player is re-parented (fullscreen) or the tab is
        // re-shown, so the first-open work is guarded.
        private void MixedMediaPlayer_Loaded(object sender, RoutedEventArgs e)
        {
            if (initialLoaded)
                return;
            initialLoaded = true;

            dispatcherQueue.TryEnqueue(() =>
            {
                tabViewItem ??= Parent as TabViewItem;
                MixedMediaPlayer.OpenMedia(path);

                if (LocalSettingsStore.ContainsKey(LocalSettingsStore.Keys.DragAndDropOnNewTab))
                    DragAndDropCheckBox.IsChecked = LocalSettingsStore.GetBool(LocalSettingsStore.Keys.DragAndDropOnNewTab);
                else
                    DragAndDropCheckBox.IsChecked = true;

                if (LocalSettingsStore.ContainsKey(LocalSettingsStore.Keys.DoubleClickOnNewTab))
                    DoubleClickCheckBox.IsChecked = LocalSettingsStore.GetBool(LocalSettingsStore.Keys.DoubleClickOnNewTab);
                else
                    DoubleClickCheckBox.IsChecked = true;
            });
        }

        private void MixedMediaPlayer_PlaybackStateChanged(object? sender, EventArgs e)
        {
            if (tabViewItem == null)
                return;

            tabViewItem.IconSource = new SymbolIconSource
            {
                Symbol = MixedMediaPlayer?.IsPlaying == true ? Symbol.Volume : Symbol.SlideShow,
            };
        }

        // Every open (next/previous, autoplay, delete, drop, rating playlist) comes through
        // here first, so path, title and rating can never point at the previous clip.
        private void MixedMediaPlayer_MediaOpening(object? sender, string openingPath)
        {
            path = openingPath;
            SetClipState(ClipState.Loading);
            LoadMetadata(openingPath);
            DetachVolumeControls();
            VideoTitle.Text = Helper.GetTitleFromPath(openingPath);
            MarkCurrentClip();
            RefreshPlaylist();
            if (IsExportFormOpen)
                _exportForm!.Load(openingPath);
            tabViewItem ??= Parent as TabViewItem;
            if (tabViewItem != null)
                tabViewItem.Header = VideoTitle.Text;
            MainWindow.Instance?.OnMediaChanged();
        }

        // Runs before playback starts, so every track begins at its saved volume.
        private void MixedMediaPlayer_MediaLoaded(object? sender, MixedMediaPlayer.MediaLoadedEventArgs args)
        {
            ClearVolumeRows();
            // The length is known from here on.
            SetClipState(ClipState.Ready);

            var flyoutContent = MixedMediaPlayer.customMixedMediaPlayerControl?.TrackVolumeFlyoutContent;

            for (int i = 0; i < args.TrackNames.Count; i++)
            {
                int trackIndex = i;
                string trackNameText = args.TrackNames[i];
                double savedValue = GetSavedSliderValue(trackIndex);

                Slider panelSlider = CreateVolumeSlider(trackIndex, new Thickness(0, 6, 0, 6), $"VolumeSlider_{trackIndex}", $"{trackNameText} volume");
                panelSlider.Value = VolumeScale.ToPosition(savedValue);
                MixedMediaPlayer.SetVolume(trackIndex, savedValue);
                Slider? flyoutSlider = null;

                var panelSliderChangedHandler = new RangeBaseValueChangedEventHandler((_, a) =>
                {
                    if (syncingVolumeSliders)
                        return;

                    OnTrackVolumeChanged(trackIndex, VolumeScale.ToVolume(a.NewValue));
                    SyncVolumeSlider(flyoutSlider, a.NewValue);
                });
                panelSlider.ValueChanged += panelSliderChangedHandler;
                VolumeSliderChangedHandlers.Add(panelSliderChangedHandler);
                VolumeSliders.Add(panelSlider);

                AddVolumeTrackToGrid(VolumeControlGrid, i, trackNameText, panelSlider);

                if (flyoutContent == null)
                    continue;

                flyoutSlider = CreateVolumeSlider(trackIndex, new Thickness(0), $"VolumeFlyoutSlider_{trackIndex}", $"{trackNameText} volume");
                flyoutSlider.Value = VolumeScale.ToPosition(savedValue);
                var flyoutSliderChangedHandler = new RangeBaseValueChangedEventHandler((_, a) =>
                {
                    if (syncingVolumeSliders)
                        return;

                    OnTrackVolumeChanged(trackIndex, VolumeScale.ToVolume(a.NewValue));
                    SyncVolumeSlider(panelSlider, a.NewValue);
                });
                flyoutSlider.ValueChanged += flyoutSliderChangedHandler;
                FlyoutVolumeSliderChangedHandlers.Add(flyoutSliderChangedHandler);
                FlyoutVolumeSliders.Add(flyoutSlider);
                flyoutContent.Children.Add(CreateVolumeRow(trackNameText, flyoutSlider, FlyoutVolumeTrackLabelWidth));
            }
        }

        private void OnTrackVolumeChanged(int trackIndex, double value)
        {
            CachedSliderValues[trackIndex] = value;
            MixedMediaPlayer.SetVolume(trackIndex, value);
            _ = SaveMetadata();
        }

        // The old rows stay on screen without effect until the next clip's rows replace them;
        // removing them right away made the panel collapse and grow back on every open.
        private void DetachVolumeControls()
        {
            VolumeControlGrid.IsHitTestVisible = false;
            if (MixedMediaPlayer.customMixedMediaPlayerControl?.TrackVolumeFlyoutContent is { } flyoutContent)
                flyoutContent.IsHitTestVisible = false;
            for (int i = 0; i < VolumeSliders.Count && i < VolumeSliderChangedHandlers.Count; i++)
                VolumeSliders[i].ValueChanged -= VolumeSliderChangedHandlers[i];
            for (int i = 0; i < FlyoutVolumeSliders.Count && i < FlyoutVolumeSliderChangedHandlers.Count; i++)
                FlyoutVolumeSliders[i].ValueChanged -= FlyoutVolumeSliderChangedHandlers[i];

            VolumeSliders.Clear();
            VolumeSliderChangedHandlers.Clear();
            FlyoutVolumeSliders.Clear();
            FlyoutVolumeSliderChangedHandlers.Clear();
        }

        private void ClearVolumeRows()
        {
            VolumeControlGrid.Children.Clear();
            VolumeControlGrid.RowDefinitions.Clear();
            VolumeControlGrid.IsHitTestVisible = true;
            if (MixedMediaPlayer.customMixedMediaPlayerControl?.TrackVolumeFlyoutContent is { } flyoutContent)
            {
                flyoutContent.Children.Clear();
                flyoutContent.IsHitTestVisible = true;
            }
        }

        private void MixedMediaPlayer_MediaUnavailable(object? sender, EventArgs e)
        {
            if (MixedMediaPlayer.CurrentVideo == null)
            {
                ShowNoClip();
                return;
            }

            ClearVolumeRows();
            SetClipState(ClipState.Unplayable);
        }

        private static Slider CreateVolumeSlider(int trackIndex, Thickness margin, string automationId, string accessibleName)
        {
            var volumeSlider = new Slider
            {
                IsTabStop = false,
                UseSystemFocusVisuals = false,
                Margin = margin,
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Maximum = VolumeScale.MaxPosition,
                Minimum = 0,
            };
            volumeSlider.Loaded += AddFullVolumeGap;
            volumeSlider.ValueChanged += (_, args) => ApplyBoostColor(volumeSlider, VolumeScale.ToVolume(args.NewValue));
            SliderWheelBehavior.SetStepSetting(volumeSlider, SliderStepSetting.Volume);
            AutomationProperties.SetAutomationId(volumeSlider, automationId);
            AutomationProperties.SetName(volumeSlider, accessibleName);
            return volumeSlider;
        }

        // Inline slider ticks render only 1 px wide, so the gap at 100% is a rectangle behind the thumb.
        private static void AddFullVolumeGap(object sender, RoutedEventArgs e)
        {
            var slider = (Slider)sender;
            if (VisualTreeHelper.GetChildrenCount(slider) == 0
                || (VisualTreeHelper.GetChild(slider, 0) as FrameworkElement)?.FindName("HorizontalThumb") is not Thumb thumb
                || thumb.Parent is not Grid track)
                return;

            slider.Loaded -= AddFullVolumeGap;
            const double width = 3;
            var gap = new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                Width = width,
                Height = 4,
                Fill = Application.Current.Resources["SolidBackgroundFillColorTertiaryBrush"] as Brush,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            Grid.SetRowSpan(gap, 3);
            Grid.SetColumnSpan(gap, 3);
            track.Children.Insert(track.Children.IndexOf(thumb), gap);

            void Place()
            {
                double center = thumb.ActualWidth / 2
                    + (track.ActualWidth - thumb.ActualWidth) * VolumeScale.ToPosition(100) / VolumeScale.MaxPosition;
                gap.Margin = new Thickness(Math.Max(0, center - width / 2), 0, 0, 0);
            }

            track.SizeChanged += (_, _) => Place();
            Place();
        }

        // Above 100% the track is amplified; the fill switches to the caution color so it
        // is obvious at a glance which tracks are boosted.
        private static void ApplyBoostColor(Slider slider, double volume)
        {
            if (volume > 100 && Application.Current.Resources["SystemFillColorCautionBrush"] is Brush caution)
                slider.Foreground = caution;
            else
                slider.ClearValue(Control.ForegroundProperty);
        }

        private static TextBlock CreateVolumeReadout(Slider volumeSlider)
        {
            var readout = new TextBlock
            {
                FontSize = 11,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
                MinWidth = 32,
            };

            void Update(double position)
            {
                double volume = VolumeScale.ToVolume(position);
                readout.Text = VolumeScale.Format(volume);
                if (volume > 100 && Application.Current.Resources["SystemFillColorCautionBrush"] is Brush caution)
                    readout.Foreground = caution;
                else
                    readout.ClearValue(TextBlock.ForegroundProperty);
            }

            Update(volumeSlider.Value);
            volumeSlider.ValueChanged += (_, args) => Update(args.NewValue);
            return readout;
        }

        private static void AddVolumeTrackToGrid(Grid grid, int row, string trackNameText, Slider volumeSlider)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var trackName = new TextBlock
            {
                Text = trackNameText,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(trackName, trackNameText);

            Grid.SetRow(trackName, row);
            Grid.SetColumn(trackName, 0);
            Grid.SetRow(volumeSlider, row);
            Grid.SetColumn(volumeSlider, 1);
            TextBlock readout = CreateVolumeReadout(volumeSlider);
            Grid.SetRow(readout, row);
            Grid.SetColumn(readout, 2);
            grid.Children.Add(trackName);
            grid.Children.Add(volumeSlider);
            grid.Children.Add(readout);
        }

        private static Grid CreateVolumeRow(string trackNameText, Slider volumeSlider, double labelWidth)
        {
            var trackName = new TextBlock
            {
                Text = trackNameText,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(trackName, trackNameText);

            var row = new Grid
            {
                ColumnSpacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock readout = CreateVolumeReadout(volumeSlider);
            Grid.SetColumn(trackName, 0);
            Grid.SetColumn(volumeSlider, 1);
            Grid.SetColumn(readout, 2);
            row.Children.Add(trackName);
            row.Children.Add(volumeSlider);
            row.Children.Add(readout);
            return row;
        }

        private void SyncVolumeSlider(Slider? targetSlider, double value)
        {
            if (targetSlider == null)
                return;

            syncingVolumeSliders = true;
            targetSlider.Value = value;
            syncingVolumeSliders = false;
        }

        // Not from the sliders: a clip that can't be played has none, but can still be exported.
        public double[] GetVolumeLevels() => CachedSliderValues.ToArray();

        public string GetCurrentPath()
        {
            return path;
        }

        public void Dispose()
        {
            if (_mixerToolsInTransport)
                RestoreMixerToolsToSidePanel();

            _holdKeyTimer.Stop();
            _holdModifierRecordingCts?.Cancel();
            _holdModifierRecordingCts?.Dispose();
            _holdModifierRecordingCts = null;

            RatingSlider.UnregisterPropertyChangedCallback(RangeBase.ValueProperty, ratingValueChangedToken);
            PlaylistFilterTimeValue.ValueChanged -= PlaylistFilterTimeValue_ValueChanged;
            PlaylistFilterTimeUnit.SelectionChanged -= PlaylistFilterTimeUnit_SelectionChanged;
            PlaylistSort.SelectionChanged -= PlaylistSort_SelectionChanged;
            KeybindRecordingCapture.PreviewKeyDown -= KeybindRecordingCapture_PreviewKeyDown;
            KeybindRecordingCapture.PreviewKeyUp -= KeybindRecordingCapture_PreviewKeyUp;
            CancelKeybindRecording();
            KeybindApplicator.RemoveMixerPage(this);
            Loaded -= MixerPage_Loaded;
            Unloaded -= MixerPage_Unloaded;
            MixedMediaPlayer.Loaded -= MixedMediaPlayer_Loaded;
            MixedMediaPlayer.FullScreenToggleRequested -= MixedMediaPlayer_FullScreenToggleRequested;
            MixedMediaPlayer.SidePanelToggleRequested -= MixedMediaPlayer_SidePanelToggleRequested;
            MixedMediaPlayer.ControlBarPinToggleRequested -= MixedMediaPlayer_ControlBarPinToggleRequested;
            MixedMediaPlayer.ControlBarSizeChanged -= MixedMediaPlayer_ControlBarSizeChanged;
            MixedMediaPlayer.MediaOpening -= MixedMediaPlayer_MediaOpening;
            MixedMediaPlayer.MediaLoaded -= MixedMediaPlayer_MediaLoaded;
            MixedMediaPlayer.MediaUnavailable -= MixedMediaPlayer_MediaUnavailable;
            MixedMediaPlayer.PlaybackStateChanged -= MixedMediaPlayer_PlaybackStateChanged;
            MixedMediaPlayer.PlaylistConfig.PropertyChanged -= PlaylistConfig_PropertyChanged;
            _playlistRefresh++;
            MainWindow.Exports.Changed -= Exports_Changed;
            ExportItems.ItemsSource = null;
            for (int i = 0; i < VolumeSliders.Count && i < VolumeSliderChangedHandlers.Count; i++)
                VolumeSliders[i].ValueChanged -= VolumeSliderChangedHandlers[i];
            for (int i = 0; i < FlyoutVolumeSliders.Count && i < FlyoutVolumeSliderChangedHandlers.Count; i++)
                FlyoutVolumeSliders[i].ValueChanged -= FlyoutVolumeSliderChangedHandlers[i];
            VolumeSliderChangedHandlers.Clear();
            FlyoutVolumeSliderChangedHandlers.Clear();
            MixedMediaPlayer.Dispose();
            MixedMediaPlayer = null;
        }
        private void OnRatingValueChanged(DependencyObject sender, DependencyProperty dp)
        {
            if (suppressRatingSave)
                return;

            _ = SaveMetadata();
        }

        private void LoadMetadata(string? path = null)
        {
            if (path == null)
                path = this.path;

            suppressRatingSave = true;
            if (TrackMetadataStore.TryGetOrRelink(AppState.TRACK_METADATA, path, out TrackMetadata? metadata, out bool relinked) && metadata != null)
            {
                // A copy: the slider handlers edit this list, which must not touch the saved
                // entry (or another clip's) until SaveMetadata stores it.
                CachedSliderValues = new List<double>(metadata.Sliders);
                RatingSlider.Value = metadata.Rating;
                if (relinked)
                    _ = PersistMetadataAsync();
            }
            else
            {
                CachedSliderValues = new List<double>();
                RatingSlider.Value = 0;
            }
            suppressRatingSave = false;
        }

        private async Task PersistMetadataAsync()
        {
            try
            {
                await TrackMetadataStore.PersistAsync(AppState.TRACK_METADATA, AppState.TrackMetadataJson);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"Saving track metadata failed: {ex.Message}");
            }
        }

        private async Task SaveMetadata(string? path = null, double rating = -1)
        {
            if (rating < 0)
                rating = RatingSlider.Value;
            if (path == null)
                path = this.path;

            TrackMetadataStore.UpdateEntry(AppState.TRACK_METADATA, path, rating, CachedSliderValues);
            if (MixedMediaPlayer.PlaylistConfig.PlaylistMode == PlaylistMode.Rating)
                RefreshPlaylist();
            try
            {
                await TrackMetadataStore.PersistAsync(AppState.TRACK_METADATA, AppState.TrackMetadataJson);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The in-memory entry is kept and goes out with the next save.
                Trace.WriteLine($"Saving track metadata failed: {ex.Message}");
            }
        }
        public void PlayMedia() => MixedMediaPlayer.Play();

        public void PauseMedia() => MixedMediaPlayer.Pause();

        public bool IsMediaPlaying() => MixedMediaPlayer.IsPlaying;

        public bool PauseMediaIfPlaying()
        {
            if (!IsMediaPlaying())
                return false;

            PauseMedia();
            return true;
        }

        public void ResumeMediaIfWasPlaying(bool wasPlaying)
        {
            if (wasPlaying)
                PlayMedia();
        }

        private double GetSavedSliderValue(int index)
        {
            if (index < CachedSliderValues.Count)
                return CachedSliderValues[index];

            CachedSliderValues.AddRange(Enumerable.Repeat(100.0, index - CachedSliderValues.Count + 1));
            return 100;
        }
        private long _lastPlayPauseKeybindTick = 0;

        internal void PlayPauseFromKeybind(KeyboardAccelerator? sender, KeyboardAcceleratorInvokedEventArgs? args)
        {
            // De-bounce: the window-level and page-level keybind handlers can both reach
            // this method for the same physical key press (e.g. Space on a TabViewItem whose
            // consumed event we override at the window level). Ignore calls within 50 ms of
            // the previous one so the state does not double-toggle.
            long now = Environment.TickCount64;
            long last = System.Threading.Interlocked.Read(ref _lastPlayPauseKeybindTick);
            if (now - last < 50)
            {
                args?.Handled = true;
                return;
            }
            System.Threading.Interlocked.Exchange(ref _lastPlayPauseKeybindTick, now);

            MixedMediaPlayer.TogglePlayPause();
            args?.Handled = true;
        }

        internal void FastForwardFromKeybind(KeyboardAccelerator? sender, KeyboardAcceleratorInvokedEventArgs? args)
        {
            MixedMediaPlayer.FastForward(GetSkipOffsetMillis());
            args?.Handled = true;
        }

        internal void RewindFromKeybind(KeyboardAccelerator? sender, KeyboardAcceleratorInvokedEventArgs? args)
        {
            MixedMediaPlayer.Rewind(GetSkipOffsetMillis());
            args?.Handled = true;
        }

        private static int GetSkipOffsetMillis() =>
            LocalSettingsStore.GetSkipSeconds() * 1000;

        /// <summary>Negative seconds rewind.</summary>
        internal void SkipFromKeybind(int seconds)
        {
            if (seconds < 0)
                MixedMediaPlayer.Rewind(-seconds * 1000);
            else
                MixedMediaPlayer.FastForward(seconds * 1000);
        }

        private async void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            if (MainWindow.Instance != null)
                await MainWindow.Instance.ToggleExportFormAsync();
        }

        internal bool IsExportFormOpen { get; private set; }

        internal void OpenExportForm()
        {
            if (_exportForm == null)
            {
                _exportForm = new ExportForm(this);
                _exportForm.CloseRequested += (_, _) => CloseExportForm();
            }

            IsExportFormOpen = true;
            MixedMediaPlayer.HoldAutoplay = true;
            _exportForm.Load(path);
            HostExportForm();
            SidePanelScroller.UpdateLayout();
            _exportForm.StartBringIntoView();
        }

        internal void CloseExportForm()
        {
            if (MixedMediaPlayer == null)
                return;

            IsExportFormOpen = false;
            MixedMediaPlayer.HoldAutoplay = false;
            HostExportForm();
        }

        // In the side panel, or over the video while the panel is hidden.
        private void HostExportForm()
        {
            Border? host = !IsExportFormOpen ? null
                : _mixerToolsInTransport ? MixedMediaPlayer.ExportFormHost
                : ExportFormCard;
            if (host == _exportFormHost)
                return;

            if (_exportFormHost != null)
            {
                _exportFormHost.Child = null;
                _exportFormHost.Visibility = Visibility.Collapsed;
            }
            if (host != null)
            {
                host.Child = _exportForm;
                host.Visibility = Visibility.Visible;
            }
            _exportFormHost = host;
        }

        private void Exports_Changed(object? sender, EventArgs e) => UpdateExportDisplay();

        private void UpdateExportDisplay()
        {
            UpdateControls();
            ExportCard.Visibility = MainWindow.Exports.Jobs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            // The card is hidden along with the side panel, so the small button takes over.
            ExportJob? running = _mixerToolsInTransport ? MainWindow.Exports.Running : null;
            ExportProgressBar.Visibility = running != null ? Visibility.Visible : Visibility.Collapsed;
            ExportProgressBar.Value = running?.Percent ?? 0;
        }

        private void RemoveExport_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ExportJob job })
                MainWindow.Exports.Remove(job);
        }

        private async void CopyExport_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: ExportJob job })
                return;

            try
            {
                await MainWindow.CopyFileToClipboardAsync(job.OutputPath);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Copying '{job.OutputPath}' failed: {ex}");
            }
        }

        private void ShowExportInFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ExportJob job })
                Process.Start("explorer.exe", $"/select,\"{job.OutputPath}\"");
        }

        internal bool TryHandleKeybindRecordingKeyDown(KeyRoutedEventArgs args)
        {
            if (_recordingKeybindAction == null)
                return false;

            if (args.Key == VirtualKey.Escape)
            {
                CancelKeybindRecording();
                return true;
            }

            KeybindAction action = _recordingKeybindAction.Value;
            bool isModifierKey = KeybindChordCapture.IsModifierKey(args.Key);

            if (isModifierKey)
            {
                if (!KeybindHoldRules.IsHoldAction(action))
                    return true;

                _holdRecordingState.OnKeyDown((int)args.Key);
                BeginHoldModifierOnlyRecording(action, (int)args.Key);
                return true;
            }

            _holdRecordingState.OnKeyDown((int)args.Key);
            return TryFinalizeKeybindRecording(action, KeybindChordCapture.CreateChord(args.Key));
        }

        internal bool TryHandleKeybindRecordingKeyUp(KeyRoutedEventArgs args)
        {
            if (_recordingKeybindAction == null)
                return false;

            KeybindAction action = _recordingKeybindAction.Value;
            if (!KeybindHoldRules.IsHoldAction(action))
                return false;

            KeybindChord? chord = _holdRecordingState.TryFinalizeModifierOnlyOnKeyUp((int)args.Key);
            if (chord == null)
                return false;

            return TryFinalizeKeybindRecording(action, chord);
        }

        private void BeginHoldModifierOnlyRecording(KeybindAction action, int modifierKey)
        {
            _holdModifierRecordingCts?.Cancel();
            _holdModifierRecordingCts?.Dispose();
            _holdModifierRecordingCts = new CancellationTokenSource();
            CancellationToken token = _holdModifierRecordingCts.Token;
            _ = MonitorHoldModifierOnlyReleaseAsync(action, modifierKey, token);
        }

        private async Task MonitorHoldModifierOnlyReleaseAsync(
            KeybindAction action,
            int modifierKey,
            CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(20, cancellationToken);

                while (!cancellationToken.IsCancellationRequested
                       && _recordingKeybindAction == action
                       && !_holdRecordingState.NonModifierPressed
                       && IsHoldModifierPhysicallyDown(modifierKey))
                {
                    await Task.Delay(10, cancellationToken);
                }

                if (cancellationToken.IsCancellationRequested
                    || _recordingKeybindAction != action
                    || _holdRecordingState.NonModifierPressed)
                    return;

                dispatcherQueue.TryEnqueue(() =>
                {
                    if (_recordingKeybindAction != action || _holdRecordingState.NonModifierPressed)
                        return;

                    if (_holdRecordingState.ModifierCandidateKey == null)
                        return;

                    TryFinalizeKeybindRecording(
                        action,
                        KeybindHoldRules.CreateModifierOnlyChord(_holdRecordingState.ModifierCandidateKey.Value));
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        private static bool IsHoldModifierPhysicallyDown(int virtualKey) =>
            KeybindHoldRules.IsChordActive(
                KeybindHoldRules.CreateModifierOnlyChord(virtualKey),
                key => IsKeyDown((VirtualKey)key),
                () => 0);

        private bool TryFinalizeKeybindRecording(KeybindAction action, KeybindChord chord)
        {
            if (!KeybindStore.TrySet(action, chord, out string? validationError))
            {
                CancelKeybindRecording();
                _ = ShowKeybindRebindBlockedDialogAsync(validationError ?? "That shortcut can't be used.");
                return true;
            }

            if (_recordingKeybindShortcutBlock != null)
                _recordingKeybindShortcutBlock.Text = KeybindFormatter.Format(chord);
            ClearKeybindRecordingState();
            return true;
        }

        private static bool IsHoldChordActive(KeybindChord chord) =>
            KeybindHoldRules.IsChordActive(
                chord,
                key => IsKeyDown((VirtualKey)key),
                KeybindChordCapture.GetCurrentModifiers);

        private async Task ShowKeybindRebindBlockedDialogAsync(string message)
        {
            var dialog = new ContentDialog
            {
                Title = "Shortcut not allowed",
                Content = message,
                CloseButtonText = "OK",
                XamlRoot = PageRootGrid.XamlRoot,
            };

            await ContentDialogPresenter.ShowAsync(dialog);
        }

        private void RefreshKeybindList()
        {
            const int columns = 2;
            var items = KeybindStore.DisplayOrder;
            int rows = (items.Count + columns - 1) / columns;

            ClearKeybindRecordingState();
            KeybindListGrid.Children.Clear();
            KeybindListGrid.RowDefinitions.Clear();
            KeybindListGrid.ColumnDefinitions.Clear();

            for (int r = 0; r < rows; r++)
                KeybindListGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            for (int c = 0; c < columns; c++)
                KeybindListGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var dividerBrush = Application.Current.Resources["DividerStrokeColorDefaultBrush"] as Microsoft.UI.Xaml.Media.Brush;
            // ControlFillColorSecondary is near white in the light theme, so the badge vanished there.
            var badgeBrush = Application.Current.Resources["ControlAltFillColorQuarternaryBrush"] as Microsoft.UI.Xaml.Media.Brush;
            for (int i = 0; i < items.Count; i++)
            {
                (KeybindAction action, _) = items[i];
                int row = i / columns;
                int column = i % columns;

                var labelBlock = new TextBlock
                {
                    Text = KeybindStore.GetActionLabel(action),
                    FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                };

                var shortcutBlock = new TextBlock
                {
                    Text = KeybindFormatter.Format(KeybindStore.Get(action)),
                    FontSize = 11,
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                AutomationProperties.SetAutomationId(shortcutBlock, $"KeybindShortcut_{action}");

                var shortcutBadge = new Border
                {
                    Background = badgeBrush,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2, 6, 2),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = shortcutBlock,
                };

                var cellContent = new StackPanel
                {
                    Spacing = 4,
                    Orientation = Orientation.Vertical,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                };
                cellContent.Children.Add(labelBlock);
                cellContent.Children.Add(shortcutBadge);

                bool isLastRow = row == rows - 1;
                var cell = new Border
                {
                    Padding = new Thickness(10, 8, 10, 8),
                    BorderBrush = dividerBrush,
                    BorderThickness = new Thickness(column == 0 ? 0 : 1, row == 0 ? 0 : 1, 1, isLastRow ? 0 : 1),
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Tag = action,
                    Child = cellContent,
                };
                AutomationProperties.SetAutomationId(cell, $"KeybindCell_{action}");
                ToolTipService.SetToolTip(cell, "Click to change shortcut");
                cell.PointerPressed += KeybindCell_PointerPressed;
                cell.PointerEntered += KeybindCell_PointerEntered;
                cell.PointerExited += KeybindCell_PointerExited;

                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column);
                KeybindListGrid.Children.Add(cell);
            }
        }

        private void KeybindCell_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (sender is not Border cell || ReferenceEquals(cell, _recordingKeybindCell))
                return;

            cell.Background = Application.Current.Resources["ControlFillColorSecondaryBrush"] as Brush;
        }

        private void KeybindCell_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (sender is not Border cell || ReferenceEquals(cell, _recordingKeybindCell))
                return;

            cell.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }

        private void KeybindCell_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (sender is not Border clickedCell || clickedCell.Tag is not KeybindAction action)
                return;

            e.Handled = true;

            if (ReferenceEquals(clickedCell, _recordingKeybindCell))
            {
                CancelKeybindRecording();
                return;
            }

            CancelKeybindRecording();
            _recordingKeybindAction = action;
            _recordingKeybindCell = clickedCell;
            _holdRecordingState.Reset();
            KeybindRecordingGate.Set(true);
            _recordingKeybindShortcutBlock = GetKeybindShortcutBlock(clickedCell);
            if (_recordingKeybindShortcutBlock != null)
                _recordingKeybindShortcutBlock.Text = "Press keys…";
            clickedCell.Background = Application.Current.Resources["AccentFillColorDefaultBrush"] as Brush;
            KeybindRecordingCapture.IsHitTestVisible = true;
            KeybindRecordingCapture.Focus(FocusState.Programmatic);
        }

        private static TextBlock? GetKeybindShortcutBlock(Border cell)
        {
            if (cell.Child is not StackPanel stack || stack.Children.Count < 2)
                return null;
            if (stack.Children[1] is Border badge && badge.Child is TextBlock text)
                return text;
            return null;
        }

        private void CancelKeybindRecording()
        {
            if (_recordingKeybindAction == null)
                return;

            if (_recordingKeybindShortcutBlock != null)
                _recordingKeybindShortcutBlock.Text = KeybindFormatter.Format(KeybindStore.Get(_recordingKeybindAction.Value));
            ClearKeybindRecordingState();
        }

        private void ClearKeybindRecordingState()
        {
            KeybindRecordingGate.Set(false);
            if (_recordingKeybindCell != null)
                _recordingKeybindCell.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            KeybindRecordingCapture.IsHitTestVisible = false;
            KeybindRecordingCapture.Text = string.Empty;
            _recordingKeybindAction = null;
            _recordingKeybindShortcutBlock = null;
            _recordingKeybindCell = null;
            _holdRecordingState.Reset();
            _holdModifierRecordingCts?.Cancel();
            _holdModifierRecordingCts?.Dispose();
            _holdModifierRecordingCts = null;
        }
        static bool IsKeyDown(VirtualKey key)
        {
            return InputKeyboardSource
                .GetKeyStateForCurrentThread(key)
                .HasFlag(CoreVirtualKeyStates.Down);
        }

        public async Task<bool> ShowRootFolderManagerAsync()
        {
            var wasPlaying = PauseMediaIfPlaying();
            try
            {
                RefreshRootFoldersDialog();
                await ContentDialogPresenter.ShowAsync(RootFoldersDialog);
                return RootFolderStore.Folders.Count > 0;
            }
            finally
            {
                RefreshPlaylist();
                ResumeMediaIfWasPlaying(wasPlaying);
            }
        }

        void RefreshRootFoldersDialog()
        {
            RootFolderStore.EnsureLoaded();
            RootFolderEnvVarInfoText.Text =
                "Stored in local_settings.json (existing TRACKMIXER_ROOT_FOLDERS entries are imported automatically).";
            var folders = RootFolderStore.Folders.ToList();
            RootFolderList.ItemsSource = folders;
            bool hasFolders = folders.Count > 0;
            RootFolderList.Visibility = hasFolders ? Visibility.Visible : Visibility.Collapsed;
            RootFolderEmptyText.Visibility = hasFolders ? Visibility.Collapsed : Visibility.Visible;
            syncingSuppressRootFolderPromptCheckBox = true;
            SuppressRootFolderPromptCheckBox.IsChecked = MainWindow.RootFolderPromptSuppressed;
            syncingSuppressRootFolderPromptCheckBox = false;
        }

        private async void AddRootFolderButton_Click(object sender, RoutedEventArgs e)
        {
            if (MainWindow.Instance == null)
                return;

            string? folder = await MainWindow.Instance.PickRootFolderAsync();
            if (folder != null)
            {
                RootFolderStore.Add(folder);
                PrewarmPlaylistIndex(MixedMediaPlayer.PlaylistConfig, path);
            }
            RefreshRootFoldersDialog();
        }

        private void RemoveRootFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string folder })
            {
                RootFolderStore.Remove(folder);
                RefreshRootFoldersDialog();
            }
        }

        private void SuppressRootFolderPromptCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (syncingSuppressRootFolderPromptCheckBox)
                return;

            if (SuppressRootFolderPromptCheckBox.IsChecked is bool suppressed)
                MainWindow.RootFolderPromptSuppressed = suppressed;
        }
    }
}
