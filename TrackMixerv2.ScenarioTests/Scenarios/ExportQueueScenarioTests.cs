using TrackMixerv2;

namespace TrackMixerv2.ScenarioTests.Scenarios;

public sealed class ExportQueueScenarioTests
{
    private readonly ExportQueue _queue = new();
    private readonly Dictionary<string, TaskCompletionSource> _running = [];

    [Fact]
    public void Exports_run_one_at_a_time_in_order()
    {
        ExportJob first = Add("first");
        ExportJob second = Add("second");
        Assert.Equal((ExportState.Running, ExportState.Waiting), (first.State, second.State));

        _running["first"].SetResult();
        Assert.Equal((ExportState.Done, ExportState.Running), (first.State, second.State));

        _running["second"].SetResult();
        Assert.Equal(ExportState.Done, second.State);
        Assert.Null(_queue.Running);
    }

    [Fact]
    public void An_export_added_after_the_queue_ran_empty_starts()
    {
        Add("first");
        _running["first"].SetResult();

        Assert.Equal(ExportState.Running, Add("second").State);
    }

    [Fact]
    public void A_clip_is_exporting_until_its_export_ends()
    {
        Add("first");
        Add("second");
        Assert.True(_queue.IsExporting("FIRST.mkv"));
        Assert.True(_queue.IsExporting("second.mkv"));
        Assert.Equal(2, _queue.PendingCount);

        _running["first"].SetResult();
        Assert.False(_queue.IsExporting("first.mkv"));
        Assert.Equal(1, _queue.PendingCount);
    }

    [Fact]
    public void Cancelling_the_running_export_starts_the_next()
    {
        ExportJob first = Add("first");
        ExportJob second = Add("second");

        _queue.Remove(first);

        Assert.Equal([second], _queue.Jobs);
        Assert.Equal(ExportState.Running, second.State);
    }

    [Fact]
    public void A_cancelled_waiting_export_never_runs()
    {
        Add("first");
        _queue.Remove(Add("second"));
        _running["first"].SetResult();

        Assert.False(_running.ContainsKey("second"));
        Assert.Single(_queue.Jobs);
    }

    [Fact]
    public void A_failed_export_keeps_its_reason_and_the_queue_goes_on()
    {
        ExportJob first = Add("first");
        ExportJob second = Add("second");

        _running["first"].SetException(new InvalidOperationException("ffmpeg version 9.1\nNo space left on device\r\n\r\n"));

        Assert.Equal((ExportState.Failed, "No space left on device"), (first.State, first.Error));
        Assert.Equal(ExportState.Running, second.State);
    }

    [Fact]
    public void Cancelling_everything_empties_the_queue()
    {
        Add("first");
        Add("second");

        _queue.CancelAll();

        Assert.Empty(_queue.Jobs);
        Assert.False(_running.ContainsKey("second"));
    }

    [Fact]
    public void Progress_that_arrives_after_the_end_is_ignored()
    {
        ExportJob job = Add("first");
        job.ReportProgress(42.7);
        Assert.Equal("42%", job.Status);

        _running["first"].SetResult();
        job.ReportProgress(50);
        Assert.Equal("done", job.Status);
    }

    private ExportJob Add(string title)
    {
        var job = new ExportJob(title, title + ".mkv", title + ".mp4", clipboardOnly: false, (_, cancellation) =>
        {
            var export = _running[title] = new TaskCompletionSource();
            cancellation.Register(() => export.TrySetCanceled());
            return export.Task;
        });
        _queue.Add(job);
        return job;
    }
}
