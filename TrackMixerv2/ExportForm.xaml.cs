using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace TrackMixerv2;

public sealed partial class ExportForm : UserControl
{
    private const double DefaultSizeMB = 25;

    private const double OneLineWidth = 1100;

    private readonly MixerPage _page;
    private readonly TrimRange _trim;
    private string _clip = "";
    private string? _replaceConfirmed;
    private bool _loading;
    private bool _submitting;
    private string? _submitError;

    public event EventHandler? CloseRequested;

    public ExportForm(MixerPage page)
    {
        _page = page;
        _trim = page.MixedMediaPlayer.customMixedMediaPlayerControl.TrimRange;
        _trim.Dragged += (_, _) => ReadHandles();
        _loading = true;
        InitializeComponent();
        SelectSize(LocalSettingsStore.GetDouble(LocalSettingsStore.Keys.ExportSizeMB, DefaultSizeMB));
        _loading = false;
    }

    /// <summary>Starts over for a clip, keeping the chosen size.</summary>
    public void Load(string clip)
    {
        _loading = true;
        _clip = clip;
        _replaceConfirmed = null;
        StartBox.Text = "";
        EndBox.Text = "";
        _submitError = null;

        string folder = LocalSettingsStore.GetString(LocalSettingsStore.Keys.ExportFolder) ?? "";
        if (!Directory.Exists(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        PathBox.Text = ExportFormRules.GetDefaultOutputPath(folder, clip, path => File.Exists(path) || IsQueued(path));
        _loading = false;
        Validate();
    }

    /// <summary>Shows what is wrong next to each field and only leaves the usable buttons enabled.</summary>
    public void Validate()
    {
        // The tab can be closed while the clip is being read for an export.
        if (_loading || _page.MixedMediaPlayer == null)
            return;

        TimeSpan duration = _page.MixedMediaPlayer.Duration;
        var (start, end, trimError) = ExportFormRules.ReadTrim(StartBox.Text, EndBox.Text, duration);
        StartBox.PlaceholderText = ExportFormRules.FormatTime(TimeSpan.Zero);
        EndBox.PlaceholderText = ExportFormRules.FormatTime(duration);
        if (trimError == null)
            _trim.SetRange(start ?? TimeSpan.Zero, end ?? duration, duration);
        double seconds = ((end ?? duration) - (start ?? TimeSpan.Zero)).TotalSeconds;
        string? sizeError = ReadSize() switch
        {
            null => "Enter a size in MB.",
            0 => null,
            double size => trimError == null ? ExportFormRules.GetSizeError(size, seconds) : null,
        };
        string? pathError = ExportFormRules.GetPathError(OutputPath, _clip, _replaceConfirmed, IsQueued);

        ErrorText.Text = _submitError ?? trimError ?? sizeError ?? pathError ?? "";
        ErrorText.Visibility = ErrorText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.IsEnabled = _page.CanStartExport && !_submitting && trimError == null && sizeError == null;
        SaveButton.IsEnabled = CopyButton.IsEnabled && pathError == null;
    }

    private string OutputPath => ExportFormRules.CompleteOutputPath(PathBox.Text, _clip);

    private static bool IsQueued(string path) =>
        MainWindow.Exports.Jobs.Any(job =>
            job.IsPending
            && string.Equals(job.OutputPath, path, StringComparison.OrdinalIgnoreCase));

    /// <returns>False when the size list was not open.</returns>
        /// <summary>Null while the focus is outside the form.</summary>
        internal FocusState? FocusedState
        {
            get
            {
                if (XamlRoot == null || FocusManager.GetFocusedElement(XamlRoot) is not Control focused)
                    return null;

                for (DependencyObject? element = focused; element != null; element = VisualTreeHelper.GetParent(element))
                {
                    if (element == this)
                        return focused.FocusState;
                }

                return null;
            }
        }

    internal bool CloseSizeList()
    {
        bool open = SizeBox.IsDropDownOpen;
        SizeBox.IsDropDownOpen = false;
        return open;
    }

    // An untouched start or end stays empty, which exports from the very start or to the very end.
    private void ReadHandles()
    {
        TimeSpan duration = _page.MixedMediaPlayer.Duration;
        (TimeSpan start, TimeSpan end) = (_trim.Start, _trim.End);
        _loading = true;
        StartBox.Text = start > TimeSpan.Zero ? ExportFormRules.FormatTime(start) : "";
        EndBox.Text = end < duration ? ExportFormRules.FormatTime(end) : "";
        _loading = false;
        Validate();
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool oneLine = e.NewSize.Width >= OneLineWidth;
        TargetColumn.Width = oneLine ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(Target, oneLine ? 0 : 1);
        Grid.SetColumn(Target, oneLine ? 1 : 0);
        Grid.SetColumnSpan(Target, oneLine ? 1 : 3);
    }

    private void Field_TextChanged(object sender, TextChangedEventArgs e)
    {
        _submitError = null;
        Validate();
    }

    /// <summary>Megabytes, 0 for best quality, null when nothing usable is entered.</summary>
    private double? ReadSize()
    {
        if (SizeBox.SelectedItem is ComboBoxItem { Tag: string preset })
            return double.Parse(preset, CultureInfo.InvariantCulture);
        return DecimalInput.TryParse(CustomSizeBox.Text, out double size) && size > 0 ? size : null;
    }

    private void SelectSize(double size)
    {
        ComboBoxItem? preset = SizeBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is string tag && double.Parse(tag, CultureInfo.InvariantCulture) == size);
        CustomSizeBox.Text = preset == null ? size.ToString("0.##", CultureInfo.CurrentCulture) : "";
        SizeBox.SelectedItem = preset ?? CustomSizeItem;
    }

    private void SizeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CustomSizeBox.Visibility = ReferenceEquals(SizeBox.SelectedItem, CustomSizeItem) ? Visibility.Visible : Visibility.Collapsed;
        Validate();
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string clip = _clip;
            string extension = ExportPipeline.GetOutputExtension(clip);
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.VideosLibrary,
                SuggestedFileName = Path.GetFileNameWithoutExtension(OutputPath),
            };
            picker.FileTypeChoices.Add("Video Files", new List<string> { extension });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Instance));

            StorageFile file = await picker.PickSaveFileAsync();
            if (file == null || clip != _clip)
                return;

            _replaceConfirmed = file.Path;
            PathBox.Text = file.Path;
            Validate();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Choosing the export file failed: {ex}");
        }
    }

    private async void Copy_Click(object sender, RoutedEventArgs e) => await SubmitAsync(null);

    private async void Save_Click(object sender, RoutedEventArgs e) => await SubmitAsync(Path.GetFullPath(OutputPath));

    private async Task SubmitAsync(string? outputPath)
    {
        string clip = _clip;
        var (start, end, _) = ExportFormRules.ReadTrim(StartBox.Text, EndBox.Text, _page.MixedMediaPlayer.Duration);
        double size = ReadSize() ?? DefaultSizeMB;
        _submitting = true;
        _submitError = null;
        Validate();
        try
        {
            await MainWindow.Instance.QueueExportAsync(clip, _page.GetVolumeLevels(), start, end, size, outputPath);

            LocalSettingsStore.Set(LocalSettingsStore.Keys.ExportSizeMB, size);
            if (outputPath != null)
                LocalSettingsStore.SetString(LocalSettingsStore.Keys.ExportFolder, Path.GetDirectoryName(outputPath)!);
            if (clip == _clip)
                CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Export failed: {ex}");
            _submitError = ExportPipeline.GetFailureReason(ex.Message);
        }
        finally
        {
            _submitting = false;
            Validate();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
