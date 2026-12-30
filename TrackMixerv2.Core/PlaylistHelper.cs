using System.ComponentModel;

namespace TrackMixerv2;

public class PlaylistHelper
{
    public static Func<Task<bool>>? EnsureRootFolderAsync { get; set; }

    public class PlaylistConfig : INotifyPropertyChanged
    {
        private PlaylistMode _playlistMode;
        public PlaylistMode PlaylistMode
        {
            get { return _playlistMode; }
            set
            {
                if (_playlistMode != value)
                {
                    _playlistMode = value;
                    OnPropertyChanged("PlaylistMode");
                }
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private TimeSpan _timeSpan;
        public TimeSpan TimeSpan
        {
            get { return _timeSpan; }
            set
            {
                if (_timeSpan != value)
                {
                    _timeSpan = value;
                    OnPropertyChanged("TimeSpan");
                }
            }
        }

        public bool SubfolderOnly;

        public PlaylistConfig()
        {
            TimeSpan = TimeSpan.FromDays(30);
            PlaylistMode = PlaylistMode.Chrono;
            SubfolderOnly = false;
        }

        public PlaylistConfig(PlaylistMode playlistMode, TimeSpan timeSpan, bool subfolderOnly)
        {
            TimeSpan = timeSpan;
            PlaylistMode = playlistMode;
            SubfolderOnly = subfolderOnly;
        }
    }

    public enum TimeUnit
    {
        Day,
        Week,
        Month,
        Year
    }
    public enum PlaylistMode
    {
        Chrono,
        Rating
    }

    public enum AutoplayMode
    {
        Off,
        Forward,
        Backward,
    }

    public enum Direction
    {
        Next,
        Previous
    }

    public static async Task<string?> GetTrack(PlaylistConfig playlistConfig, string? currentFile, Direction direction)
    {
        if (AppState.ROOT_FOLDERS == null || AppState.ROOT_FOLDERS.Count == 0)
        {
            if (AppState.RootFolderPromptSuppressed)
                return null;

            if (EnsureRootFolderAsync == null)
                return null;

            bool success = await EnsureRootFolderAsync();
            if (!success) return null;
        }

        return FindTrack(playlistConfig, currentFile, direction);
    }

    private static string? FindTrack(PlaylistConfig playlistConfig, string? currentFile, Direction direction)
    {
        if (currentFile == null || playlistConfig == null) return null;

        IReadOnlyList<string> scope = ResolveScopeFolders(playlistConfig, currentFile);
        if (scope.Count == 0) return null;

        PlaylistIndex playlist;
        switch (playlistConfig.PlaylistMode)
        {
            case PlaylistMode.Chrono:
                playlist = PlaylistIndexCache.GetChronoOrRebuild(scope, currentFile);
                break;
            case PlaylistMode.Rating:
                playlist = PlaylistIndexCache.GetRating(scope, playlistConfig.TimeSpan);
                break;
            default:
                return null;
        }

        if (!playlist.TryGetIndex(currentFile, out int currentIndex))
            currentIndex = -1;

        if (playlistConfig.PlaylistMode == PlaylistMode.Chrono &&
            direction == Direction.Next &&
            (currentIndex == -1 || currentIndex == playlist.OrderedPaths.Count - 1))
        {
            PlaylistIndexCache.InvalidateChrono(scope);
            playlist = PlaylistIndexCache.GetChrono(scope);
            if (!playlist.TryGetIndex(currentFile, out currentIndex))
                currentIndex = -1;
        }

        if (direction == Direction.Next)
        {
            if (currentIndex >= playlist.OrderedPaths.Count - 1)
                return null;

            return PlaylistNavigation.FindExistingPathForward(playlist, currentIndex + 1);
        }

        if (currentIndex <= 0)
            return null;

        return PlaylistNavigation.FindExistingPathBackward(playlist, currentIndex - 1);
    }

    /// <summary>
    /// Whether <see cref="GetTrack"/> leads anywhere. At the newest clip this looks for files
    /// added since the last scan, so keep it off the UI thread.
    /// </summary>
    public static (bool Previous, bool Next) GetNeighbors(PlaylistConfig playlistConfig, string currentFile)
    {
        // Without a root folder, previous and next ask for one.
        if (AppState.ROOT_FOLDERS is not { Count: > 0 })
            return (!AppState.RootFolderPromptSuppressed, !AppState.RootFolderPromptSuppressed);

        bool next = FindTrack(playlistConfig, currentFile, Direction.Next) != null;
        return (FindTrack(playlistConfig, currentFile, Direction.Previous) != null, next);
    }

    public static TimeSpan TimeSpanFromUnitValue(TimeUnit unit, double value)
    {
        return unit switch
        {
            TimeUnit.Day => TimeSpan.FromDays(value),
            TimeUnit.Week => TimeSpan.FromDays(value * 7),
            TimeUnit.Month => TimeSpan.FromDays(value * 30),
            TimeUnit.Year => TimeSpan.FromDays(value * 365),
            _ => TimeSpan.FromDays(value * 30),
        };
    }

    private static IReadOnlyList<string> ResolveScopeFolders(PlaylistConfig playlistConfig, string currentFile)
    {
        if (playlistConfig.SubfolderOnly)
        {
            string? dir = Path.GetDirectoryName(currentFile);
            return string.IsNullOrWhiteSpace(dir) ? [] : [dir];
        }

        return AppState.ROOT_FOLDERS ?? (IReadOnlyList<string>)[];
    }

    public static void PrewarmPlaylistIndex(PlaylistConfig? playlistConfig, string? currentFile)
    {
        if (playlistConfig == null || string.IsNullOrWhiteSpace(currentFile))
            return;

        Task.Run(() => WarmPlaylistIndex(playlistConfig, currentFile));
    }

    static void WarmPlaylistIndex(PlaylistConfig playlistConfig, string currentFile)
    {
        IReadOnlyList<string> scope = ResolveScopeFolders(playlistConfig, currentFile);
        if (scope.Count > 0)
            GetPlaylist(playlistConfig, scope, currentFile);
    }

    static PlaylistIndex GetPlaylist(PlaylistConfig playlistConfig, IReadOnlyList<string> scope, string currentFile) =>
        playlistConfig.PlaylistMode == PlaylistMode.Rating
            ? PlaylistIndexCache.GetRating(scope, playlistConfig.TimeSpan)
            : PlaylistIndexCache.GetChronoOrRebuild(scope, currentFile);

    /// <summary>Every existing clip in playlist order. Scans the disk, so keep it off the UI thread.</summary>
    public static IReadOnlyList<string> GetClips(PlaylistConfig playlistConfig, string currentFile)
    {
        IReadOnlyList<string> scope = ResolveScopeFolders(playlistConfig, currentFile);
        return scope.Count == 0
            ? []
            : GetPlaylist(playlistConfig, scope, currentFile).OrderedPaths.Where(File.Exists).ToList();
    }

    /// <summary>
    /// The clip to show after deleting <paramref name="deletedPath"/>: its neighbour in the
    /// autoplay direction, else the other one. Call before the file is gone from disk.
    /// </summary>
    public static async Task<string?> ResolveDeleteTargetAsync(PlaylistConfig config, string deletedPath, Direction primary)
    {
        string? target = await GetTrack(config, deletedPath, primary);
        if (target != null)
            return target;

        Direction fallback = primary == Direction.Next ? Direction.Previous : Direction.Next;
        return await GetTrack(config, deletedPath, fallback);
    }
}
