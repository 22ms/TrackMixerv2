using System.ComponentModel;

namespace TrackMixerv2;

public sealed class KeybindRow(KeybindAction action) : INotifyPropertyChanged
{
    private bool _isRecording;

    public event PropertyChangedEventHandler? PropertyChanged;

    public KeybindAction Action { get; } = action;
    public string Label { get; } = KeybindStore.GetActionLabel(action);
    public string AutomationId => $"KeybindShortcut_{Action}";
    public string Shortcut => _isRecording ? "Press keys…" : KeybindFormatter.Format(KeybindStore.Get(Action));

    public bool IsRecording
    {
        get => _isRecording;
        set
        {
            if (_isRecording == value)
                return;

            _isRecording = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Shortcut)));
        }
    }

    /// <summary>What screen readers call the row.</summary>
    public override string ToString() => $"{Label}, {Shortcut}";
}
