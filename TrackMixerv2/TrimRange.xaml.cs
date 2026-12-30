using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using System;

namespace TrackMixerv2;

/// <summary>Two handles over the timeline that pick the part of the clip to export.</summary>
public sealed partial class TrimRange : UserControl
{
    private Thumb? _sliderThumb;
    private TimeSpan _start, _end, _duration;
    private double _dragX;

    public event EventHandler? DragStarted;
    /// <summary>The time under the dragged handle, which is either the new start or the new end.</summary>
    public event EventHandler<TimeSpan>? Dragged;
    public event EventHandler<TimeSpan>? DragCompleted;

    public TrimRange() => InitializeComponent();

    /// <summary>The timeline below, whose track the handles line up with.</summary>
    public Slider? Timeline { get; set; }

    public TimeSpan Start => _start;
    public TimeSpan End => _end;

    public void SetRange(TimeSpan start, TimeSpan end, TimeSpan duration)
    {
        (_start, _end, _duration) = (start, end, duration);
        Place();
    }

    // The middle of the slider's thumb marks the time, so the track ends half a thumb before the slider does.
    private double Inset
    {
        get
        {
            if (Timeline != null)
                _sliderThumb ??= MixedMediaPlayerControl.FindDescendant<Thumb>(Timeline);
            return (_sliderThumb?.ActualWidth ?? 0) / 2;
        }
    }

    private double TrackWidth => Math.Max(1, Root.ActualWidth - Inset * 2);

    private double ToX(TimeSpan time) => Inset + TrackWidth * (time / _duration);

    private void Place()
    {
        bool known = _duration > TimeSpan.Zero && Root.ActualWidth > 0;
        Root.Visibility = _duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
        if (!known)
            return;

        double start = ToX(_start), end = ToX(_end);
        // Outside the range, so the handles never cover each other or the picked time.
        Canvas.SetLeft(StartHandle, start - StartHandle.Width);
        Canvas.SetLeft(EndHandle, end);
        Canvas.SetLeft(Range, start);
        Range.Width = Math.Max(0, end - start);
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e) => Place();

    private void Handle_DragStarted(object sender, DragStartedEventArgs e)
    {
        _dragX = ToX(ReferenceEquals(sender, StartHandle) ? _start : _end);
        DragStarted?.Invoke(this, EventArgs.Empty);
    }

    private void Handle_DragDelta(object sender, DragDeltaEventArgs e)
    {
        _dragX += e.HorizontalChange;
        TimeSpan time = _duration * ((_dragX - Inset) / TrackWidth);
        if (ReferenceEquals(sender, StartHandle))
            _start = time = ExportFormRules.LimitStart(time, _end);
        else
            _end = time = ExportFormRules.LimitEnd(time, _start, _duration);
        Place();
        Dragged?.Invoke(this, time);
    }

    private void Handle_DragCompleted(object sender, DragCompletedEventArgs e) =>
        DragCompleted?.Invoke(this, ReferenceEquals(sender, StartHandle) ? _start : _end);
}
