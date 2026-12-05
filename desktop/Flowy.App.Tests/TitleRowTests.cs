using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Flowy.Core;
using Xunit;

namespace Flowy.App.Tests;

/// <summary>The window's top row: the menu alone where the window keeps the system's title bar, and the title bar itself where the window draws into it.</summary>
public class TitleRowTests
{
    [AvaloniaFact]
    public void A_window_that_keeps_its_title_bar_gets_the_menu_alone()
    {
        var window = new Window { Title = "Plum - Flowy Docs" };
        var row = new TitleRow(window, new NativeMenuBar());
        window.Content = row;
        window.Show();
        Assert.False(row.IsTitleBar);
        Assert.Equal(WindowDecorationsElementRole.None, WindowDecorationProperties.GetElementRole(row));
    }

    [AvaloniaFact]
    public void Drawn_into_the_title_bar_it_moves_the_window_and_leaves_the_menu_and_the_buttons_their_clicks()
    {
        var window = new Window { Title = "Plum - Flowy Docs" };
        var menu = new NativeMenuBar();
        var row = new TitleRow(window, menu);
        window.Content = row;
        window.Show();
        row.Show(true, new Thickness(0, 30, 0, 0));
        Assert.True(row.IsTitleBar);
        Assert.Equal(WindowDecorationsElementRole.TitleBar, WindowDecorationProperties.GetElementRole(row));
        Assert.Equal(WindowDecorationsElementRole.User, WindowDecorationProperties.GetElementRole(menu));
        Assert.Equal(30, row.MinHeight);
        window.Title = "Other - Flowy Docs";
        Assert.Contains(row.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Other - Flowy Docs");

        // Full screen has no title bar: the row goes back to the menu alone.
        window.WindowState = WindowState.FullScreen;
        row.Show(true, new Thickness(0, 30, 0, 0));
        Assert.False(row.IsTitleBar);
    }

    [AvaloniaFact]
    public void Maximized_extended_window_insets_frame_by_off_screen_margin_and_clears_it_in_fullscreen()
    {
        using var temp = new TempFolder();
        var shell = new Shell(new UserStateStore(Path.Combine(temp.Path, "state.json")));
        var window = new MainWindow(shell);
        window.WindowState = WindowState.Maximized;
        window.ApplyOffScreenMargin(true, new Thickness(8));
        Assert.Equal(new Thickness(8), window.FrameMargin);

        window.WindowState = WindowState.FullScreen;
        window.ApplyOffScreenMargin(true, new Thickness(8));
        Assert.Equal(default, window.FrameMargin);

        window.ApplyOffScreenMargin(false, new Thickness(8));
        Assert.Equal(default, window.FrameMargin);
        window.Dispose();
    }

    [AvaloniaFact]
    public void Bare_alt_does_not_trap_focus_in_the_menu_bar()
    {
        using var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "flowy");
        Directory.CreateDirectory(Path.Combine(dir, "flows"));
        File.WriteAllText(Path.Combine(dir, "model.yaml"), """
            objects:
              sys: { type: system, name: Sys }
              a: { type: app, in: sys, name: App }
              b: { type: app, in: sys, name: API }
            connections:
              - { from: a, to: b }
            """);
        File.WriteAllText(Path.Combine(dir, "flows", "f.yaml"), """
            name: Test
            view: sys
            steps:
              - { from: a, to: b, text: One }
              - { from: b, to: a, text: Two }
            """);
        var shell = new Shell(new UserStateStore(Path.Combine(temp.Path, "state.json")));
        var window = shell.Show(dir);
        try
        {
            window.Reader.GoTo("sys");
            window.Reader.Play("f", 0);
            window.Reader.Focus();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("f", window.Reader.PlayingFlowId);

            window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
            window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var menu = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Menu>().FirstOrDefault();
            Assert.False(menu?.IsOpen ?? false);
            Assert.False(menu?.IsKeyboardFocusWithin ?? false);

            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, window.Reader.PlayingStep);
        }
        finally
        {
            window.Close();
        }
    }
}
