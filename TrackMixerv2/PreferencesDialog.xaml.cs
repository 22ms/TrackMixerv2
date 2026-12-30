using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace TrackMixerv2;

public sealed partial class PreferencesDialog : ContentDialog
{
    private readonly List<double> _editingTransportRates = new();

    public PreferencesDialog() => InitializeComponent();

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

    /// <returns>True when the changes were saved.</returns>
    public async Task<bool> EditAsync()
    {
        DragAndDropCheckBox.IsChecked = OpensOnNewTab(LocalSettingsStore.Keys.DragAndDropOnNewTab);
        DoubleClickCheckBox.IsChecked = OpensOnNewTab(LocalSettingsStore.Keys.DoubleClickOnNewTab);
        LoadTransportRatesEditor();
        PopulateHoldSpeedRateComboBoxes();
        SelectHoldSpeedRate(SpeedBoostRateComboBox, LocalSettingsStore.GetSpeedBoostRate());
        SelectHoldSpeedRate(SpeedSlowRateComboBox, LocalSettingsStore.GetSpeedSlowRate());
        ConfigurePreferencesScrollArea();

        if (await ContentDialogPresenter.ShowAsync(this) != ContentDialogResult.Primary)
            return false;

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
        LocalSettingsStore.SetSpeedBoostRate(boostRate);
        LocalSettingsStore.SetSpeedSlowRate(slowRate);
        return true;
    }

    private static bool OpensOnNewTab(string key) =>
        !LocalSettingsStore.ContainsKey(key) || LocalSettingsStore.GetBool(key);

    private void ConfigurePreferencesScrollArea()
    {
        // Fixed scroll height keeps the dialog from jumping vertically when advanced
        // settings expand; width is left to flow naturally with WinUI's ContentDialog.
        double scrollHeight = XamlRoot.Size.Height * 0.42;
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

    private void RefreshTransportRatesList() =>
        TransportRatesList.ItemsSource = _editingTransportRates.Select(rate => new TransportRateRow(rate)).ToList();

    private void RemoveTransportRate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: double rate })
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
}
