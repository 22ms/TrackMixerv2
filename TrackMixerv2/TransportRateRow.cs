using System;

namespace TrackMixerv2;

public sealed record TransportRateRow(double Rate)
{
    public string Label => PlaybackRates.Format(Rate);

    /// <summary>Normal speed always stays available.</summary>
    public bool CanRemove => Math.Abs(Rate - 1) >= 0.001;

    /// <summary>What screen readers call the row.</summary>
    public override string ToString() => Label;
}
