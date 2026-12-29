#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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

    private readonly MixerPage _page;
    private string _clip = "";
    private string? _replaceConfirmed;
    private bool _loading;
    private bool _submitting;

    public event EventHandler? CloseRequested;

    public ExportForm(MixerPage page)
    {
        _page = page;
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
        ClipTitle.Text = Helper.GetTitleFromPath(clip);
        StartBox.Text = "";
        EndBox.Text = "";
        SubmitError.Visibility = Visibility.Collapsed;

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
        double seconds = ((end ?? duration) - (start ?? TimeSpan.Zero)).TotalSeconds;
        string? sizeError = ReadSize() switch
        {
            null => "Enter a size in MB.",
            0 => null,
            double size => trimError == null ? ExportFormRules.GetSizeError(size, seconds) : null,
        };
        string? pathError = ExportFormRules.GetPathError(OutputPath, _clip, _replaceConfirmed, IsQueued);

        ShowError(TrimError, trimError);
        ShowError(SizeError, sizeError);
        ShowError(PathError, pathError);
        CopyButton.IsEnabled = !_submitting && trimError == null && sizeError == null;
        SaveButton.IsEnabled = CopyButton.IsEnabled && pathError == null;
    }

    private string OutputPath => ExportFormRules.CompleteOutputPath(PathBox.Text, _clip);

    private static bool IsQueued(string path) =>
        MainWindow.Exports.Jobs.Any(job =>
            job.State is ExportState.Waiting or ExportState.Running
            && string.Equals(job.OutputPath, path, StringComparison.OrdinalIgnoreCase));

    private static void ShowError(TextBlock block, string? error)
    {
        block.Text = error ?? "";
        block.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Field_TextChanged(object sender, TextChangedEventArgs e) => Validate();

    private void SetStart_Click(object sender, RoutedEventArgs e) =>
        StartBox.Text = ExportFormRules.FormatTime(_page.MixedMediaPlayer.Position);

    private void SetEnd_Click(object sender, RoutedEventArgs e) =>
        EndBox.Text = ExportFormRules.FormatTime(_page.MixedMediaPlayer.Position);

    private static double SizeOf(ToggleButton button) => double.Parse((string)button.Tag, CultureInfo.InvariantCulture);

    private IEnumerable<ToggleButton> SizePresets => SizeButtons.Children.Cast<ToggleButton>();

    /// <summary>Megabytes, 0 for best quality, null when nothing usable is entered.</summary>
    private double? ReadSize()
    {
        if (SizePresets.FirstOrDefault(button => button.IsChecked == true) is ToggleButton preset)
            return SizeOf(preset);
        return DecimalInput.TryParse(CustomSizeBox.Text, out double size) && size > 0 ? size : null;
    }

    private void SelectSize(double size)
    {
        ToggleButton? preset = SizePresets.FirstOrDefault(button => SizeOf(button) == size);
        foreach (ToggleButton button in SizePresets)
            button.IsChecked = button == preset;
        CustomSizeBox.Text = preset == null ? size.ToString("0.##", CultureInfo.CurrentCulture) : "";
    }

    private void Size_Click(object sender, RoutedEventArgs e)
    {
        SelectSize(SizeOf((ToggleButton)sender));
        Validate();
    }

    private void CustomSizeBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (CustomSizeBox.Text.Length > 0)
        {
            foreach (ToggleButton button in SizePresets)
                button.IsChecked = false;
        }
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
        Validate();
        ShowError(SubmitError, null);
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
            ShowError(SubmitError, ExportPipeline.GetFailureReason(ex.Message));
        }
        finally
        {
            _submitting = false;
            Validate();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
