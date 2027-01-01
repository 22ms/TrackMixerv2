using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace TrackMixerv2;

public static class KeybindApplicator
{
    private static bool _mainWindowHooked;
    private static readonly HashSet<MixerPage> _hookedMixerPages = new();

    public static void ApplyToMainWindow(MainWindow window)
    {
        if (_mainWindowHooked)
            return;

        // handledEventsToo: true so that global media keys (Space, arrow seek) reach
        // HandleMainWindowKey even when a child element such as a TabViewItem has
        // already consumed the event for its own navigation.  The handler itself
        // checks args.Handled before doing anything that could double-fire.
        window.RootGrid.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler((sender, args) => HandleMainWindowKey(window, args)),
            true);

        window.RootGrid.AddHandler(
            UIElement.KeyUpEvent,
            new KeyEventHandler((sender, args) => HandleMainWindowKeyUp(window, args)),
            true);

        // A click never takes keyboard focus, or Space and the arrows would go to the clicked
        // control instead of the player. Tab and screen readers do move it. FocusSink stands for
        // "the keys belong to the player".
        FocusManager.GettingFocus += (_, e) =>
        {
            if (e.FocusState != FocusState.Pointer || KeepsOwnFocus(e.NewFocusedElement))
                return;

            if (ReferenceEquals(e.OldFocusedElement, window.FocusSink) || !e.TrySetNewFocusedElement(window.FocusSink))
                e.TryCancel();
        };

        FocusManager.GotFocus += (_, e) =>
        {
            // Keeps the sink out of the Tab order.
            window.FocusSink.IsTabStop = ReferenceEquals(e.NewFocusedElement, window.FocusSink);

            // Screen readers focus without a focus ring.
            if (e.NewFocusedElement is Control { FocusState: FocusState.Programmatic } control
                && !ReferenceEquals(control, window.FocusSink)
                && !KeepsOwnFocus(control))
                control.Focus(FocusState.Keyboard);
        };

        // Nothing in a hidden control bar can take focus.
        window.RootGrid.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Tab)
                window.ActiveMixerPage?.MixedMediaPlayer.customMixedMediaPlayerControl.Show();
        };

        // On release, because a button that loses focus while pressed does not click.
        window.RootGrid.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler((_, args) =>
            {
                if (!TryGiveKeysToPlayer(window) && ClickedOutsideTextBox(window, args))
                    window.GiveKeysToPlayer();
            }),
            true);

        _mainWindowHooked = true;
    }

    /// <summary>Text boxes, dialogs and flyouts take focus from a click too.</summary>
    private static bool KeepsOwnFocus(DependencyObject? element) =>
        element is TextBox or AutoSuggestBox or PasswordBox or NumberBox || IsInsideDialogOrPopup(element);

    private static bool ClickedOutsideTextBox(MainWindow window, PointerRoutedEventArgs args)
    {
        if (FocusManager.GetFocusedElement(window.RootGrid.XamlRoot) is not TextBox textBox || IsInsideDialogOrPopup(textBox))
            return false;

        for (var element = args.OriginalSource as DependencyObject; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (element == textBox)
                return false;
        }

        return true;
    }

    private static bool TryGiveKeysToPlayer(MainWindow window)
    {
        if (FocusManager.GetFocusedElement(window.RootGrid.XamlRoot) is not Control focused
            || ReferenceEquals(focused, window.FocusSink)
            || KeepsOwnFocus(focused))
            return false;

        window.GiveKeysToPlayer();
        return true;
    }

    private static bool IsInsideDialogOrPopup(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is ContentDialog or FlyoutPresenter or MenuFlyoutPresenter or Microsoft.UI.Xaml.Controls.Primitives.Popup)
                return true;
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    private static void HandleMainWindowKeyUp(MainWindow window, KeyRoutedEventArgs args)
    {
        if (window.ActiveMixerPage?.TryHandleKeybindRecordingKeyUp(args) != true)
            return;

        args.Handled = true;
    }

    public static void RemoveMixerPage(MixerPage page) => _hookedMixerPages.Remove(page);

    public static void ApplyToMixerPage(MixerPage page)
    {
        if (!_hookedMixerPages.Add(page))
            return;

        page.PageRootGrid.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler((sender, args) => HandleMixerPageKey(page, args)),
            false);

        page.PageRootGrid.AddHandler(
            UIElement.KeyUpEvent,
            new KeyEventHandler((sender, args) => HandleMixerPageKeyUp(page, args)),
            true);
    }

    private static void HandleMixerPageKeyUp(MixerPage page, KeyRoutedEventArgs args)
    {
        if (!page.TryHandleKeybindRecordingKeyUp(args))
            return;

        args.Handled = true;
    }

    private static void HandleMainWindowKey(MainWindow window, KeyRoutedEventArgs args)
    {
        if (!IsModifierKey(args.Key))
            window.ActiveMixerPage?.NotifyNonModifierKeyDown();

        if (!args.Handled && window.ActiveMixerPage?.TryHandleKeybindRecordingKeyDown(args) == true)
        {
            args.Handled = true;
            return;
        }

        if (TryHandleEscape(window, args))
            return;

        // Window-scoped actions (F11, tab management) only run when no child element
        // has already claimed the event and focus policy allows it.
        if (ShouldHandleKeybind(window.RootGrid, args))
        {
            if (TryHandleMainWindowAction(window, KeybindAction.ToggleFullscreen, args))
                return;
            if (TryHandleMainWindowAction(window, KeybindAction.NewTab, args))
                return;
            if (TryHandleMainWindowAction(window, KeybindAction.CloseTab, args))
                return;
            if (TryHandleMainWindowAction(window, KeybindAction.NextTab, args))
                return;
            if (TryHandleMainWindowAction(window, KeybindAction.PreviousTab, args))
                return;
        }

        // Media keys (play/pause and the skips) are dispatched globally so they
        // work even when focus is on the TabView header or another non-MixerPage element.
        TryDispatchGlobalMediaKey(window, args);
    }

    /// <summary>
    /// Routes media keybinds to the active MixerPage.
    /// This runs at the window level so keys work even when the TabView header has focus.
    /// </summary>
    private static void TryDispatchGlobalMediaKey(MainWindow window, KeyRoutedEventArgs args)
    {
        if (window.ActiveMixerPage == null || !ShouldHandleKeybind(window.RootGrid, args))
            return;

        TryHandleMediaAction(window.ActiveMixerPage, args);
    }

    private static void HandleMixerPageKey(MixerPage page, KeyRoutedEventArgs args)
    {
        // Handled, so the window handler never runs the action that was just bound.
        if (page.TryHandleKeybindRecordingKeyDown(args))
        {
            args.Handled = true;
            return;
        }

        if (!ShouldHandleKeybind(page.PageRootGrid, args))
            return;

        TryHandleMediaAction(page, args);
    }

    private static readonly KeybindAction[] MediaActions =
    [
        KeybindAction.PlayPause,
        KeybindAction.Rewind,
        KeybindAction.FastForward,
        KeybindAction.FineRewind,
        KeybindAction.FineForward,
    ];

    private static void TryHandleMediaAction(MixerPage page, KeyRoutedEventArgs args)
    {
        foreach (KeybindAction action in MediaActions)
        {
            if (TryHandleMixerPageAction(page, action, args))
                return;
        }
    }

    private static bool ShouldHandleKeybind(UIElement scope, KeyRoutedEventArgs args)
    {
        if (args.Handled)
            return false;

        if (KeybindRecordingGate.IsRecording)
            return false;

        if (IsModifierKey(args.Key))
            return false;

        DependencyObject? focused = FocusManager.GetFocusedElement(scope.XamlRoot) as DependencyObject;
        return !KeybindFocusPolicy.ShouldDeferKeybind(focused, args);
    }

    private static bool TryHandleEscape(MainWindow window, KeyRoutedEventArgs args)
    {
        if (args.Handled || args.Key != VirtualKey.Escape || KeybindRecordingGate.IsRecording)
            return false;

        if (TryGiveKeysToPlayer(window))
        {
            args.Handled = true;
            return true;
        }

        if (window.ActiveMixerPage is { IsExportFormOpen: true } page)
        {
            page.HandleExportFormEscape();
            args.Handled = true;
            return true;
        }

        if (!window.IsPlayerFullScreen)
            return false;

        window.ExitPlayerFullScreenFromKeybind(null!, null!);
        args.Handled = true;
        return true;
    }

    private static bool TryHandleMainWindowAction(MainWindow window, KeybindAction action, KeyRoutedEventArgs args)
    {
        if (!Matches(action, args))
            return false;

        switch (action)
        {
            case KeybindAction.ToggleFullscreen:
                window.TogglePlayerFullScreenFromKeybind(null!, null!);
                break;
            case KeybindAction.NewTab:
                window.NewTabFromKeybind(null!, null!);
                break;
            case KeybindAction.CloseTab:
                window.CloseTabFromKeybind(null!, null!);
                break;
            case KeybindAction.NextTab:
                window.NextTabFromKeybind(null!, null!);
                break;
            case KeybindAction.PreviousTab:
                window.PreviousTabFromKeybind(null!, null!);
                break;
        }

        args.Handled = true;
        return true;
    }

    private static bool TryHandleMixerPageAction(MixerPage page, KeybindAction action, KeyRoutedEventArgs args)
    {
        if (!Matches(action, args))
            return false;

        switch (action)
        {
            case KeybindAction.PlayPause:
                page.PlayPauseFromKeybind(null!, null!);
                break;
            case KeybindAction.Rewind:
                page.RewindFromKeybind(null!, null!);
                break;
            case KeybindAction.FastForward:
                page.FastForwardFromKeybind(null!, null!);
                break;
            case KeybindAction.FineRewind:
                page.SkipFromKeybind(-LocalSettingsStore.GetFineSkipSeconds());
                break;
            case KeybindAction.FineForward:
                page.SkipFromKeybind(LocalSettingsStore.GetFineSkipSeconds());
                break;
        }

        args.Handled = true;
        return true;
    }

    internal static bool Matches(KeybindAction action, KeyRoutedEventArgs args)
    {
        if (IsModifierKey(args.Key))
            return false;

        KeybindChord chord = KeybindStore.Get(action);
        return chord.Key != 0 && (int)args.Key == chord.Key && KeybindChordCapture.GetCurrentModifiers() == chord.Modifiers;
    }

    private static bool IsModifierKey(VirtualKey key) =>
        KeybindChordCapture.IsModifierKey(key);
}
