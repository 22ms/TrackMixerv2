#nullable enable
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace TrackMixerv2;

public sealed class PlaylistRow(string path) : INotifyPropertyChanged
{
    // Windows needs a moment for each new thumbnail. The rows asked for last are the ones in
    // view, so they go first and not after everything that was scrolled past.
    private const int MaxLoads = 4;
    private static readonly Stack<PlaylistRow> Waiting = new();
    private static int _loads;

    private BitmapImage? _thumbnail;
    private bool _isCurrent;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; } = path;
    public string Title { get; } = Helper.GetTitleFromPath(path);

    /// <summary>Loaded on first use, which is when the row scrolls into view.</summary>
    public BitmapImage Thumbnail
    {
        get
        {
            if (_thumbnail == null)
            {
                _thumbnail = new BitmapImage();
                Waiting.Push(this);
                if (_loads < MaxLoads)
                    _ = LoadWaitingAsync();
            }
            return _thumbnail;
        }
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value)
                return;

            _isCurrent = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
        }
    }

    private static async Task LoadWaitingAsync()
    {
        _loads++;
        // Lets the list ask for all its rows before the first one is picked.
        await Task.Yield();
        while (Waiting.TryPop(out PlaylistRow? row))
            await row.LoadAsync();
        _loads--;
    }

    private async Task LoadAsync()
    {
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(Path);
            using StorageItemThumbnail thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 160, ThumbnailOptions.ResizeThumbnail);
            // Without a frame Windows returns the icon of the file type.
            if (thumbnail?.Type == ThumbnailType.Image)
                await _thumbnail!.SetSourceAsync(thumbnail);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Loading the thumbnail of '{Path}' failed: {ex.Message}");
        }
    }
}
