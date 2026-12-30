using System.Collections.ObjectModel;
using System.ComponentModel;

namespace TrackMixerv2;

public enum ExportState
{
    Waiting,
    Running,
    Done,
    Failed
}

public sealed class ExportJob(
    string title,
    string sourcePath,
    string outputPath,
    bool clipboardOnly,
    Func<ExportJob, CancellationToken, Task> export) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; } = title;
    public string SourcePath { get; } = sourcePath;
    public string OutputPath { get; } = outputPath;
    public bool ClipboardOnly { get; } = clipboardOnly;
    public ExportState State { get; private set; }
    public double Percent { get; private set; }
    public string Error { get; private set; } = "";

    public bool IsPending => State is ExportState.Waiting or ExportState.Running;
    public bool IsRunning => State == ExportState.Running;
    public bool IsFailed => State == ExportState.Failed;
    public bool CanCopy => State == ExportState.Done;
    public bool CanShowInFolder => State == ExportState.Done && !ClipboardOnly;
    public string RemoveLabel => IsPending ? "Cancel export" : "Dismiss";

    public string Status => State switch
    {
        ExportState.Waiting => "waiting",
        ExportState.Running => $"{(int)Percent}%",
        ExportState.Done => ClipboardOnly ? "copied" : "done",
        _ => "failed",
    };

    internal CancellationTokenSource Cancellation { get; } = new();

    internal Task ExportAsync() => export(this, Cancellation.Token);

    public void ReportProgress(double percent)
    {
        // ffmpeg's last lines can arrive after the export ended.
        if (!IsRunning)
            return;

        Percent = percent;
        NotifyChanged();
    }

    internal void SetState(ExportState state, string error = "")
    {
        State = state;
        Error = error;
        NotifyChanged();
    }

    /// <summary>What screen readers call the row.</summary>
    public override string ToString() => Title;

    // An empty name means every property changed.
    private void NotifyChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
}

/// <summary>Runs one export at a time, in the order they were added. Used from the UI thread only.</summary>
public sealed class ExportQueue
{
    private bool _working;

    public ObservableCollection<ExportJob> Jobs { get; } = [];

    public ExportJob? Running => Jobs.FirstOrDefault(job => job.IsRunning);

    public int PendingCount => Jobs.Count(job => job.IsPending);

    /// <summary>A waiting or running export still needs this clip.</summary>
    public bool IsExporting(string clip) =>
        Jobs.Any(job => job.IsPending && string.Equals(job.SourcePath, clip, StringComparison.OrdinalIgnoreCase));

    /// <summary>A job was added, removed, or changed its state or progress.</summary>
    public event EventHandler? Changed;

    public void Add(ExportJob job)
    {
        job.PropertyChanged += Job_PropertyChanged;
        Jobs.Add(job);
        Changed?.Invoke(this, EventArgs.Empty);
        if (!_working)
            _ = WorkAsync();
    }

    /// <summary>Cancels a running export, which leaves the list once it has stopped; other jobs leave at once.</summary>
    public void Remove(ExportJob job)
    {
        if (job.IsRunning)
            job.Cancellation.Cancel();
        else
            Drop(job);
    }

    public void CancelAll()
    {
        // Last to first: cancelling the running one first would start the next.
        foreach (ExportJob job in Jobs.Reverse().ToList())
            Remove(job);
    }

    private async Task WorkAsync()
    {
        _working = true;
        while (Jobs.FirstOrDefault(job => job.State == ExportState.Waiting) is ExportJob job)
        {
            job.SetState(ExportState.Running);
            try
            {
                await job.ExportAsync();
                job.SetState(ExportState.Done);
            }
            catch (Exception) when (job.Cancellation.IsCancellationRequested)
            {
                Drop(job);
            }
            catch (Exception ex)
            {
                job.SetState(ExportState.Failed, ExportPipeline.GetFailureReason(ex.Message));
            }
        }
        _working = false;
    }

    private void Drop(ExportJob job)
    {
        job.PropertyChanged -= Job_PropertyChanged;
        Jobs.Remove(job);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Job_PropertyChanged(object? sender, PropertyChangedEventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
}
