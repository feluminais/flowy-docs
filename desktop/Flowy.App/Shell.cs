using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Threading;
using Flowy.Core;

namespace Flowy.App;

/// <summary>
/// The app as a whole: the windows and which of them holds each open model folder, the recent folders, and what the app remembers. A folder is open once: opening it again brings its
/// tab forward. A new one opens in a tab of the window it was asked from, and a sketch beside its model. A folder with no Flowy model says so and creates nothing.
/// </summary>
internal sealed class Shell
{
    private readonly Dictionary<string, MainWindow> _open = []; // which window holds each folder, by its key
    private readonly UserStateStore? _store;
    private readonly LaunchOptions? _launch;
    private UserState _state;

    /// <param name="store">Where to remember things between runs; null remembers nothing (a screenshot run).</param>
    /// <param name="launch">What the command line asked for, for the windows this opens.</param>
    public Shell(UserStateStore? store, LaunchOptions? launch = null)
    {
        _store = store;
        _launch = launch;
        // A screenshot run remembers nothing, and has Autoplay off: a picture shows the step it names, not one Autoplay has gone on to.
        _state = store?.Load() ?? (launch?.Shot is null ? UserState.Default : UserState.Default with { Autoplay = false });
    }

    public static Shell? Current { get; set; }

    public UserState State => _state;

    public IReadOnlyList<string> Recent => Recents.Existing(_state.Recent);

    public event Action? RecentChanged;

    public IEnumerable<MainWindow> Windows => _open.Values.Distinct();

    private void Remember(UserState state)
    {
        _state = state;
        _store?.Save(state);
    }

    public void RememberLines(string? lines) => Remember(_state with { Lines = lines });

    /// <summary>The comparison's Show changes switch, as the reader left it.</summary>
    public void RememberChanges(bool on) => Remember(_state with { ShowChanges = on });

    /// <summary>The player's Autoplay switch, as the reader left it.</summary>
    public void RememberAutoplay(bool on) => Remember(_state with { Autoplay = on });

    /// <summary>The player's playback speed, as the reader left it.</summary>
    public void RememberSpeed(double speed) => Remember(_state with { Speed = speed });

    /// <summary>Whether the player's step body is folded, as the reader left it.</summary>
    public void RememberPlayerFolded(bool folded) => Remember(_state with { PlayerFolded = folded });

    /// <summary>The height the player was dragged to, or null for its usual one.</summary>
    public void RememberPlayerHeight(double? height) => Remember(_state with { PlayerHeight = height });

    public void RememberCheckForUpdates(bool check) => Remember(_state with { CheckForUpdates = check });

    public void RememberWindow(WindowSize size) => Remember(_state with { Window = size });

    /// <summary>What the navigator of the project in <paramref name="dir"/> remembered last, or null.</summary>
    public NavigatorState? NavigatorFor(string dir) => _state.Navigators is { } all && all.TryGetValue(ModelFolders.Key(dir), out var saved) ? saved : null;

    public void RememberNavigator(string dir, NavigatorState navigator)
    {
        var all = new Dictionary<string, NavigatorState>(_state.Navigators ?? new Dictionary<string, NavigatorState>()) { [ModelFolders.Key(dir)] = navigator };
        while (all.Count > NavigatorState.MaxProjects) all.Remove(all.Keys.First(k => k != ModelFolders.Key(dir)));
        Remember(_state with { Navigators = all });
    }

    public event Action? OpenFilesWithChanged;

    public event Action? CodeEditorChanged;

    private readonly Lazy<IReadOnlyList<EditorApp>> _editors = new(() => Editors.Find(new EditorProbe(File.Exists, SubFolders, Environment.GetEnvironmentVariable,
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "other")));

    private static IEnumerable<string> SubFolders(string dir)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.EnumerateDirectories(dir).ToList() : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The editors on this computer, looked for once, the first time a path is shown or the menu is built.</summary>
    public IReadOnlyList<EditorApp> InstalledEditors => _editors.Value;

    /// <summary>The editor code paths open in: the one picked under File › Open Code In, else the first found; null when there is none.</summary>
    public EditorApp? CodeEditor => InstalledEditors.FirstOrDefault(e => e.Id == _state.CodeEditor) ?? InstalledEditors.FirstOrDefault();

    /// <summary>Open code in the editor with this id from now on. Every window's menu and paths follow.</summary>
    public void RememberCodeEditor(string id)
    {
        Remember(_state with { CodeEditor = id });
        CodeEditorChanged?.Invoke();
    }

    /// <summary>The app that opens a box's linked files, or null for the system's default. Every window's menu follows.</summary>
    public void RememberOpenFilesWith(string? app)
    {
        Remember(_state with { OpenFilesWith = app });
        OpenFilesWithChanged?.Invoke();
    }

    /// <summary>The sample model that ships with the app (Plum, a made-up delivery service), or null when this build has none beside it.</summary>
    public static string? DemoDir => Path.Combine(AppContext.BaseDirectory, "Demo", "flowy") is var dir && Directory.Exists(dir) ? dir : null;

    /// <summary>Opens what was picked, dropped or typed, in a tab of <paramref name="owner"/>: a model folder, or a repo with one inside. Says so if there is none.</summary>
    public async Task<MainWindow?> OpenAsync(string picked, Window? owner, LaunchOptions? options = null)
    {
        var dir = ModelFolders.Resolve(picked);
        if (dir is null)
        {
            await MessageDialog.ShowAsync(owner, "No Flowy model here",
                $"“{ModelFolders.Title(picked)}” has no flowy folder, and no model.yaml of its own. Open a repo that has one, or the flowy folder itself.");
            return null;
        }
        return Show(dir, options, owner as MainWindow);
    }

    /// <summary>Shows a model folder's tab: the one already open for it, else a new one in the window <paramref name="from"/> asked for it.</summary>
    public MainWindow Show(string dir, LaunchOptions? options = null, MainWindow? from = null)
    {
        var key = ModelFolders.Key(dir);
        if (_open.TryGetValue(key, out var existing))
        {
            existing.ShowTab(key);
            Bring(existing);
            return existing;
        }
        var window = WindowFor(dir, from);
        _open[key] = window;
        window.Open(dir, options);
        Remember(_state with { Recent = Recents.Push(_state.Recent, dir) });
        RecentChanged?.Invoke();
        if (!window.IsVisible) window.Show();
        Bring(window);
        return window;
    }

    /// <summary>Where a new tab goes: a sketch beside its model, wherever that is; else the window that asked, the one with nothing open yet, the last one, or a new one.</summary>
    private MainWindow WindowFor(string dir, MainWindow? from)
    {
        if (Sketches.ModelOf(dir) is { } model && _open.TryGetValue(ModelFolders.Key(model), out var owner)) return owner;
        return from ?? EmptyWindow() ?? _open.Values.LastOrDefault() ?? Create();
    }

    private MainWindow Create()
    {
        var window = new MainWindow(this, _launch);
        window.Closed += (_, _) =>
        {
            foreach (var key in _open.Where(kv => kv.Value == window).Select(kv => kv.Key).ToList()) _open.Remove(key);
            RecentChanged?.Invoke();
        };
        return window;
    }

    private MainWindow? EmptyWindow() => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<MainWindow>().FirstOrDefault(w => w.Dir is null);

    /// <summary>A tab was closed: its folder is free to open again.</summary>
    internal void TabClosed(string key)
    {
        _open.Remove(key);
        RecentChanged?.Invoke();
    }

    /// <summary>A window with nothing open yet, for File › New Window.</summary>
    public MainWindow NewWindow()
    {
        var window = Create();
        window.Show();
        Bring(window);
        return window;
    }

    /// <summary>Takes <paramref name="tabs"/> out of <paramref name="from"/> and into a new window, as they are.</summary>
    internal MainWindow MoveToNewWindow(MainWindow from, IReadOnlyList<DocTab> tabs)
    {
        var window = Create();
        foreach (var tab in tabs)
        {
            from.Release(tab);
            window.Adopt(tab);
            _open[tab.Key] = window;
        }
        window.Show();
        Bring(window);
        window.Reader.Focus();
        return window;
    }

    private static void Bring(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>A folder from the command line (or a second launch), else the newest recent one that still exists, else a window asking for one.</summary>
    public async Task LaunchAsync(IReadOnlyList<string> args, string cwd, LaunchOptions? options = null)
    {
        // For a picture, a folder with no model in it is passed over: saying so takes a dialog that nobody can answer, and the picture would never be taken.
        if (ModelFolders.FromArguments(args, cwd) is { } folder && (options?.Shot is null || ModelFolders.Resolve(folder) is not null))
        {
            await OpenAsync(folder, _open.Values.LastOrDefault(), options);
            return;
        }
        if (_open.Count > 0)
        {
            Bring(_open.Values.Last());
            return;
        }
        if (Recent.FirstOrDefault() is { } last && ModelFolders.Resolve(last) is { } dir)
        {
            Show(dir, options);
            return;
        }
        var window = EmptyWindow() ?? Create();
        window.Show();
        if (options?.Shot is not null) await window.ApplyAndShootAsync(options); // a picture of the welcome, not a dialog nobody can answer
        else await ChooseAsync(window);
    }

    /// <summary>The Open dialog; opens what was chosen.</summary>
    public async Task ChooseAsync(Window owner)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Open a repo or its flowy folder", AllowMultiple = false });
        if (folders.Count == 1 && Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(folders[0]) is { } path) await OpenAsync(path, owner);
    }

    /// <summary>Opens the sample model that ships with the app, in a tab of <paramref name="from"/>.</summary>
    public void OpenDemo(MainWindow? from = null)
    {
        if (DemoDir is { } dir) Show(dir, null, from);
    }

    public void ClearRecent()
    {
        Remember(_state with { Recent = [] });
        RecentChanged?.Invoke();
    }

    /// <summary>Closes every window, which ends the program.</summary>
    public void Quit()
    {
        foreach (var window in (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.ToList() ?? []) window.Close();
    }
}

/// <summary>A small window with a message and an OK button: Avalonia has no message box of its own.</summary>
internal static class MessageDialog
{
    /// <summary>A question with two answers; true for the first. <paramref name="activate"/> false: nobody asked for it, so it opens behind whatever has the keyboard.</summary>
    public static async Task<bool> AskAsync(Window? owner, string title, string message, string yes, string no, bool activate = true)
    {
        if (owner is { IsVisible: false }) owner = null; // closed while the update check ran: ShowDialog on it would throw
        var answer = false;
        var accept = new Button { Content = yes, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center, MinWidth = 80 };
        var decline = new Button { Content = no, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center, MinWidth = 80 };
        accept.Classes.Add("tool");
        accept.Classes.Add("primary");
        decline.Classes.Add("tool");
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowActivated = activate,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, decline } },
                },
            },
        };
        accept.Click += (_, _) =>
        {
            answer = true;
            dialog.Close();
        };
        decline.Click += (_, _) => dialog.Close();
        if (owner is null)
        {
            var done = new TaskCompletionSource();
            dialog.Closed += (_, _) => done.TrySetResult();
            dialog.Show();
            await done.Task;
        }
        else await dialog.ShowDialog(owner);
        return answer;
    }

    public static async Task ShowAsync(Window? owner, string title, string message)
    {
        if (owner is { IsVisible: false }) owner = null;
        var ok = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("tool");
        ok.Classes.Add("primary");
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = owner is null,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children = { new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, ok },
            },
        };
        ok.Click += (_, _) => dialog.Close();
        if (owner is null)
        {
            var done = new TaskCompletionSource();
            dialog.Closed += (_, _) => done.TrySetResult();
            dialog.Show();
            await done.Task;
        }
        else await dialog.ShowDialog(owner);
    }
}
