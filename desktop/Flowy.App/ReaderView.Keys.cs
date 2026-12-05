using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Flowy.App.Canvas;
using Flowy.Core;

namespace Flowy.App;

// The keys: what the reader looks like when one is pressed (KeyState), and what each can do (KeyActions). Which key does what is in KeyMap.
internal sealed partial class ReaderView
{
    private IKeyActions? _keyActions;
    private bool _spaceTaken; // Space went to the player and has not come back up yet

    private bool InNavigator(object? source) => _nav.IsVisible && source is Visual v && (ReferenceEquals(v, _nav) || v.GetVisualAncestors().Contains(_nav));

    /// <summary>
    /// A click in the navigator makes Escape close it. A click anywhere else (the diagram, Details) makes Escape leave it alone, and takes the keyboard out of it.
    /// A click outside the search box closes it, and the keyboard goes where the click went.
    /// </summary>
    private void OnPointerDown(object? sender, PointerPressedEventArgs e)
    {
        if (_search is { } search && !search.Holds(e.Source)) CloseSearch(false);
        var inside = InNavigator(e.Source);
        _compareMode.PressedOutsidePicker(e.Source);
        _perfPanel.PressedOutside(e.Source);
        _nav.RunLinks.PressedOutside(e.Source);
        _panels.NavUsed = inside;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (!inside && FieldLeft(focused, e.Source))
        {
            // A caret left in a field would survive a click on the diagram, and the next pick would swap the form under the typing. The press
            // saves the field first: Focus() below is code, and a field saves only when the reader moves on.
            if (focused is Visual typing && typing.FindAncestorOfType<FieldBox>() is { } box) _ = box.Commit();
            Focus();
        }
        else if (!inside && InNavigator(focused)) Focus();
    }

    /// <summary>The press landed outside <paramref name="focused"/>, a text box, and not in another text box (which takes the keyboard itself).</summary>
    private static bool FieldLeft(IInputElement? focused, object? source) =>
        focused is TextBox field && source is Visual v && !ReferenceEquals(v, field) && !v.GetVisualAncestors().Contains(field) && v.FindAncestorOfType<TextBox>(true) is null;

    /// <summary>What the keys' conditions ask about, as the reader is now. <paramref name="inNavigator"/>: the press came from inside the navigator.</summary>
    private KeyState KeyStateNow(bool inNavigator) => new(
        Editing, ReadOnly, _edit.UndoMove, _search is not null, _shortcuts is not null, _side is Side.Boxes, Recording is not null,
        PlayingFlow() is not null, Comparing, Comparing && _compareMode.State is { Mode: "swap" }, ComparingRuns, PerfOpen, LoadTest is not null, FailuresOpen, ShowFlows, CanPerf, CanFailures,
        ShownTab is not null, _panels.NavUsed, inNavigator, RightOpen, CurrentView() != Names.Root, ComparingFlows && _compareMode.View is { } view && view.Target.Inside);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_folder is null || !IsVisible) return; // every tab's reader listens on the window; the keys are for the one on show
        if (e.Key == Key.Escape && (_canvas.CloseDotCard() || (ComparingFlows && CompareShown is { } compare && compare.Panes.Any(p => p.Canvas.CloseDotCard()))))
        {
            e.Handled = true; // the payload card on a paused dot is the innermost layer: Esc takes it away and nothing else
            return;
        }
        if (e.Key == Key.Escape && _compareMode.AnswerEscape())
        {
            e.Handled = true; // the question is the innermost layer, and Esc answers it with Keep
            return;
        }
        var inNavigator = InNavigator(e.Source);
        if (e.Source is TextBox field)
        {
            // A field keeps its keys. Escape a field left alone takes the keyboard out of it, so the next one closes what is open. The navigator's
            // filters give up Escape once they are empty, so it closes with a click in one.
            if (e.Key != Key.Escape) return;
            if (!inNavigator)
            {
                Focus();
                e.Handled = true;
                return;
            }
            if (!string.IsNullOrEmpty(field.Text))
            {
                field.Text = "";
                e.Handled = true;
                return;
            }
        }
        if (_nav.Explorer.Holds(e.Source) && e.Key != Key.Escape) return; // the tree has its own keys, and a letter typed in it goes to its filter
        if (KeyMap.Dispatch(KeyPress.Of(e), KeyStateNow(inNavigator), _keyActions ??= new KeyActions(this))) e.Handled = true;
    }

    /// <summary>
    /// Space plays and pauses before a button that was only clicked can hear it: that button keeps the focus, and pausing after a click on Next must not press Next again.
    /// A control Tab came to keeps Space, and a text box its spaces. Held down, it plays or pauses once.
    /// </summary>
    private void OnSpaceDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.Source is TextBox || !IsVisible) return; // every tab's reader listens on the window; the key is for the one on show
        if (_spaceTaken) e.Handled = true;
        else if (e.Source is not StyledElement tabbed || !tabbed.Classes.Contains(":focus-visible"))
        {
            OnKeyDown(sender, e);
            _spaceTaken = e.Handled;
        }
    }

    /// <summary>A button that heard no press must not hear the release: it would click.</summary>
    private void OnSpaceUp(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || !_spaceTaken) return;
        _spaceTaken = false;
        e.Handled = true;
    }

    /// <summary>
    /// Left and Right step the flow (or load run / failures) before a ScrollViewer or SelectableTextBlock can swallow them.
    /// Controls that legitimately own arrow keys (text boxes, sashes, menus, sliders, Explorer tree, YAML viewer) keep them.
    /// </summary>
    private void OnArrowDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key is not (Key.Left or Key.Right) || e.KeyModifiers != KeyModifiers.None || !IsVisible || _folder is null) return;
        if (OwnsArrows(e.Source)) return;
        OnKeyDown(sender, e);
    }

    private bool OwnsArrows(object? source)
    {
        if (_nav.Explorer.Holds(source)) return true;
        if (source is not Visual v) return false;
        if (_nav.Yaml.IsVisible && (ReferenceEquals(v, _nav.Yaml) || v.GetVisualAncestors().Contains(_nav.Yaml))) return true;
        for (Visual? cur = v; cur is not null; cur = cur.GetVisualParent())
        {
            if (cur is TextBox or Sash or FadeBar or Slider or ComboBox or ComboBoxItem or MenuBase or MenuItem or NativeMenuBar) return true;
        }
        return false;
    }

    /// <summary>What the keys of the Performance panel act on while two runs are compared: the pane with the focus, or the run on show in Swap. Null otherwise.</summary>
    private IRunKeys? RunKeys => ComparingRuns && _compareMode.View is { } view ? view.RunTarget : null;

    /// <summary>Up a level on purpose (Z, Backspace, the breadcrumb): Esc has nothing to go back to from there.</summary>
    private void Up()
    {
        if (ComparingFlows && _compareMode.View is { } view)
        {
            view.Target.Up(); // a pane of a comparison goes up from where it is zoomed to
            return;
        }
        if (_folder is { } folder) JumpTo(Views.ParentOf(folder.Model, CurrentView()));
    }

    /// <summary>Esc: back to the level the reader came from, or up a level when they did not come from one.</summary>
    private void Back()
    {
        if (ComparingFlows && _compareMode.View is { } view)
        {
            view.Target.Up();
            return;
        }
        if (_folder is not { } folder) return;
        var here = CurrentView();
        var came = Levels.CameBack(_levels, here, id => id == Names.Root || CanOpen(id));
        var to = came ?? Views.ParentOf(folder.Model, here);
        _arriving = (to, came is not null);
        var move = Navigation.MoveBetween(folder.Model, here, to);
        var middle = Middle();
        if (Levels.BackAbout(move, _slides.TryGetValue((to, here), out var there) ? there : null) is { } about) ZoomAt(to, move, new Pt(middle.X + about.X, middle.Y + about.Y));
        else if (Levels.BackFrom(Views.Chain(folder.Model, to), move, id => _canvas.RectOf(id) is not null) is { } from) ZoomFrom(to, move, from); // else from where the level is drawn
        else ZoomAt(to, move, middle);
    }

    /// <summary>The box with keyboard focus (Tab moves it), else the one whose panel is open: in if it opens, else its panel. False when there is none.</summary>
    private bool EnterBox()
    {
        var id = (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as BoxControl)?.Id ?? SelectedBox;
        if (id is null) return false;
        if (CanOpen(id)) ZoomInto(id);
        else OpenObject(id);
        return true;
    }

    /// <summary>What the keys do, on the reader as it is now.</summary>
    private sealed class KeyActions(ReaderView r) : IKeyActions
    {
        public void CloseSearch() => r.CloseSearch(true);

        public bool CancelGesture() => r._canvas.CancelGesture();

        public void TakeBackDrag()
        {
            r.DidSomethingElse();
            _ = r.UndoAsync();
        }

        public bool ResetPick() => r._gestures.ResetPick();

        public void ClearPicked() => r._gestures.ClearPicked();

        public void CloseShortcuts() => r.ShowShortcuts(false);

        public void CloseNavigator() => r._panels.CloseNav();

        public void StopFlow()
        {
            if (r._compareMode.Picker is not null) r._compareMode.ClosePicker(); // the Compare flyout is the innermost layer over the flow
            else r.Stop();
        }

        public void ClosePanel() => r.CloseDetails();

        public void CloseCompare() => r._compareMode.Close();

        public void SwapCompare() => r._compareMode.Swap();

        public void ToggleCompare() => r._compareMode.Toggle();

        public void Back() => r.Back();

        public void Up() => r.Up();

        public void ToggleEdit() => r.SetEditing(!r.Editing);

        public void Add() => r._gestures.OpenAdd();

        public void Delete() => _ = r._gestures.DeleteSelectedAsync();

        public void SelectAll() => r._gestures.PickAll();

        public void Undo() => _ = r.UndoAsync();

        public void Redo() => _ = r.RedoAsync();

        // While two runs are compared the keys of the Performance panel act on the run of the pane that has the focus (or the run on show in Swap).
        public void PerfStep(int by)
        {
            if (r.RunKeys is { } runs) runs.Step(by);
            else r._perf.StepLevel(PerfView.StepFrom(r._perf.ActivePos, by));
        }

        public void PerfFirst()
        {
            if (r.RunKeys is { } runs) runs.End("first");
            else r._perf.StepLevel(0);
        }

        public void PerfLast()
        {
            if (r.RunKeys is { } runs) runs.End("last");
            else if (r.LoadTest is { } top) r._perf.StepLevel(r._perf.ActiveTop(top));
        }

        public void PerfRamp()
        {
            if (r.RunKeys is { } runs) runs.Ramp();
            else r._perf.ToggleRamp();
        }

        public bool StepFailures(Key key) => r._failures.Step(key);

        // While two flows are compared the keys of a flow act on the pane that has the focus.
        public void FlowStep(int by)
        {
            if (r._compareMode.View is { } view && r.Comparing) view.Target.Step(by);
            else r.StepTo(r.StopIndex() + by);
        }

        public void FlowFirst()
        {
            if (r._compareMode.View is { } view && r.Comparing) view.Target.First();
            else r.StepTo(0);
        }

        public void FlowLast()
        {
            if (r._compareMode.View is { } view && r.Comparing) view.Target.Last();
            else if (r.PlayingFlow() is { } flow) r.StepTo(r.StopsOf(flow.Flow).Count - 1);
        }

        public void FlowPlay()
        {
            if (r._compareMode.View is { } view && r.Comparing) view.Target.TogglePlay();
            else r._playback.TogglePlay();
        }

        public void FlowAutoplay()
        {
            if (r._compareMode.View is { } view && r.Comparing) view.Target.ToggleAuto();
            else r._playback.ToggleAuto();
        }

        public void FlowSpeed()
        {
            if (r._compareMode.View is { } view && r.Comparing) view.Target.NextSpeed();
            else r._playback.NextSpeed();
        }

        public void FlowNudge(int by)
        {
            if (r._compareMode.View is { } view && r.Comparing) view.Target.Nudge(by);
            else r._playback.Nudge(by);
        }

        public void FlowReplay()
        {
            if (r._compareMode.View is { } view && r.Comparing) view.Target.Replay();
            else r._playback.Replay();
        }

        public bool Enter() => r.EnterBox();

        public void ToggleShortcuts() => r.ToggleShortcuts();

        public void Search() => r.OpenSearch();

        public void Fit() => r.FitNow();

        public void ToggleTab(PanelTab tab) => r._panels.ToggleTab(tab);

        public void TogglePerf() => r.TogglePerf();

        public void ToggleFailures() => r._failures.Toggle();
    }
}
