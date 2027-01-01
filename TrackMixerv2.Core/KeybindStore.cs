using System.Text.Json;

namespace TrackMixerv2;

public enum KeybindAction
{
    PlayPause,
    Rewind,
    FastForward,
    SpeedBoost,
    SpeedSlow,
    NewTab,
    CloseTab,
    NextTab,
    PreviousTab,
    ToggleFullscreen,
    FineRewind,
    FineForward,
}

public sealed class KeybindChord
{
    public int Key { get; set; }
    public int Modifiers { get; set; }

    public KeybindChord()
    {
    }

    public KeybindChord(int key, int modifiers = 0)
    {
        Key = key;
        Modifiers = modifiers;
    }
}

public static class KeybindStore
{
  public static class Keys
  {
    public const string KeybindsJson = "KeybindsJson";
  }

  private static readonly object Lock = new();
  private static Dictionary<KeybindAction, KeybindChord>? cache;

  public static IReadOnlyDictionary<KeybindAction, KeybindChord> Defaults { get; } =
      new Dictionary<KeybindAction, KeybindChord>
      {
          [KeybindAction.PlayPause] = new(0x20), // Space
          [KeybindAction.Rewind] = new(0x25), // Left
          [KeybindAction.FastForward] = new(0x27), // Right
          [KeybindAction.FineRewind] = new(0x25, 1), // Left + Shift
          [KeybindAction.FineForward] = new(0x27, 1), // Right + Shift
          [KeybindAction.SpeedBoost] = new(0xA0), // LeftShift
          [KeybindAction.SpeedSlow] = new(0xA2), // LeftControl
          [KeybindAction.NewTab] = new(0x54, 2), // T + Control
          [KeybindAction.CloseTab] = new(0x57, 2), // W + Control
          [KeybindAction.NextTab] = new(0x21, 2), // PageUp + Control
          [KeybindAction.PreviousTab] = new(0x22, 2), // PageDown + Control
          [KeybindAction.ToggleFullscreen] = new(0x7A), // F11
      };

  public static IReadOnlyList<(KeybindAction Action, string Label)> DisplayOrder { get; } =
  [
      (KeybindAction.PlayPause, "Play / pause"),
      (KeybindAction.Rewind, "Rewind"),
      (KeybindAction.FastForward, "Forward"),
      (KeybindAction.FineRewind, "Fine rewind"),
      (KeybindAction.FineForward, "Fine forward"),
      (KeybindAction.SpeedBoost, "Speed boost (hold)"),
      (KeybindAction.SpeedSlow, "Slow motion (hold)"),
      (KeybindAction.NewTab, "New tab"),
      (KeybindAction.CloseTab, "Close tab"),
      (KeybindAction.NextTab, "Next tab"),
      (KeybindAction.PreviousTab, "Previous tab"),
      (KeybindAction.ToggleFullscreen, "Toggle fullscreen"),
  ];

  public static KeybindChord Get(KeybindAction action)
  {
    lock (Lock)
      return GetOrLoadCacheLocked()[action];
  }

  public static string GetActionLabel(KeybindAction action)
  {
    foreach (var (itemAction, label) in DisplayOrder)
    {
      if (itemAction != action)
        continue;

      return action switch
      {
        KeybindAction.Rewind => $"Rewind {LocalSettingsStore.GetSkipSeconds()}s",
        KeybindAction.FastForward => $"Forward {LocalSettingsStore.GetSkipSeconds()}s",
        KeybindAction.FineRewind => $"Fine rewind {LocalSettingsStore.GetFineSkipSeconds()}s",
        KeybindAction.FineForward => $"Fine forward {LocalSettingsStore.GetFineSkipSeconds()}s",
        KeybindAction.SpeedBoost => $"Speed boost {PlaybackRates.Format(LocalSettingsStore.GetSpeedBoostRate())} (hold)",
        KeybindAction.SpeedSlow => $"Slow motion {PlaybackRates.Format(LocalSettingsStore.GetSpeedSlowRate())} (hold)",
        _ => label,
      };
    }

    return action.ToString();
  }

  public static bool TrySet(KeybindAction action, KeybindChord chord, out string? error)
  {
    if (!KeybindFocusRules.TryValidateChord(action, chord, out error))
      return false;

    lock (Lock)
    {
      var bindings = GetOrLoadCacheLocked();
      foreach (var (otherAction, otherChord) in bindings)
      {
        if (otherAction == action || !SameChord(otherChord, chord))
          continue;

        error = $"{KeybindFormatter.Format(chord)} is already used for \"{GetActionLabel(otherAction)}\". Change that shortcut first.";
        return false;
      }

      bindings[action] = chord;
      PersistLocked();
    }

    error = null;
    return true;
  }

  private static bool SameChord(KeybindChord a, KeybindChord b)
  {
    if (KeybindHoldRules.IsModifierOnlyChord(a) && KeybindHoldRules.IsModifierOnlyChord(b))
      return KeybindHoldRules.ModifierKeysMatch(a.Key, b.Key);

    return a.Key == b.Key && a.Modifiers == b.Modifiers;
  }

  public static void ResetToDefaults()
  {
    lock (Lock)
    {
      cache = CloneDefaults();
      PersistLocked();
    }
  }

  public static void ResetCache()
  {
    lock (Lock)
      cache = null;
  }

  private static Dictionary<KeybindAction, KeybindChord> GetOrLoadCacheLocked()
  {
    if (cache == null)
      cache = LoadFromDisk();
    return cache;
  }

  private static Dictionary<KeybindAction, KeybindChord> LoadFromDisk()
  {
    var loaded = CloneDefaults();
    if (!LocalSettingsStore.ContainsKey(Keys.KeybindsJson))
      return loaded;

    try
    {
      string? json = LocalSettingsStore.GetString(Keys.KeybindsJson);
      if (string.IsNullOrWhiteSpace(json))
        return loaded;

      var parsed = JsonSerializer.Deserialize(json, AppJsonContext.Shared.DictionaryStringKeybindChord);
      if (parsed == null)
        return loaded;

      var saved = new HashSet<KeybindAction>();

      foreach (var pair in parsed)
      {
        string actionName = pair.Key == "ExitFullscreen" ? nameof(KeybindAction.ToggleFullscreen) : pair.Key;
        if (!Enum.TryParse<KeybindAction>(actionName, out var action) || pair.Value == null)
          continue;

        KeybindChord chord = KeybindHoldRules.IsHoldAction(action)
            ? KeybindHoldRules.SanitizeHoldChord(pair.Value)
            : pair.Value;

        if (action == KeybindAction.ToggleFullscreen
            && chord.Key == 0x1B
            && chord.Modifiers == 0)
          continue;

        loaded[action] = chord;
        saved.Add(action);
      }

      // An action added in an update must not take over a chord the user already picked.
      foreach (KeybindAction action in loaded.Keys.Where(action => !saved.Contains(action)).ToList())
      {
        if (saved.Any(other => SameChord(loaded[other], loaded[action])))
          loaded[action] = new KeybindChord();
      }
    }
    catch
    {
    }

    return loaded;
  }

  private static void PersistLocked()
  {
    var serializable = cache!.ToDictionary(
        pair => pair.Key.ToString(),
        pair => pair.Value);
    LocalSettingsStore.SetString(Keys.KeybindsJson, JsonSerializer.Serialize(serializable, AppJsonContext.Shared.DictionaryStringKeybindChord));
  }

  private static Dictionary<KeybindAction, KeybindChord> CloneDefaults() =>
      Defaults.ToDictionary(pair => pair.Key, pair => new KeybindChord(pair.Value.Key, pair.Value.Modifiers));
}
