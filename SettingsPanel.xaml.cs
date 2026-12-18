// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yesify.Services;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>The Settings pop-up's pages. Everything they show is in the view model; here is what needs a window.</summary>
public partial class SettingsPanel : UserControl
{
    private static readonly Dictionary<string, (string Title, string Note)> Titles = new()
    {
        ["playback"] = ("Playback", "How songs sound and how fast they go."),
        ["equalizer"] = ("Equalizer", "Shape the sound, or pick a curve that's ready."),
        ["lyrics"] = ("Lyrics", "How lyrics look, and in which language."),
        ["shortcuts"] = ("Shortcuts", "Click the keys to change them. With the globe on, they also work while another app or a game is in front."),
        ["mini"] = ("Miniplayer", "The small player that floats over your other windows."),
        ["appearance"] = ("Appearance", "Choose the overall appearance of the app."),
        ["covers"] = ("Covers", "How your mixes and the genres are drawn."),
        ["sleep"] = ("Sleep screen", "What shows when you leave Yesify alone for a while."),
        ["taste"] = ("Recommendations", "How Yesify picks music for you: Home, Explore, mixes, radio and what plays next."),
        ["local"] = ("Your files", "Play music you already have on this PC."),
        ["import"] = ("Import", "Bring in a playlist, album or song: copy its share link in another app and paste it here."),
        ["discord"] = ("Discord", "Let friends see what you're listening to."),
        ["storage"] = ("Storage", "What Yesify keeps on this PC."),
        ["about"] = ("About", "Your version, updates, and what Yesify is made of."),
    };

    private MainViewModel? _vm;

    public SettingsPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Watch(DataContext as MainViewModel);
    }

    private void Watch(MainViewModel? vm)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = vm; // null when the window closes: the view model outlives it
        if (vm == null) return;
        vm.PropertyChanged += OnVmChanged;
        ShowTitle();
        ShowLanguage();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsSettingsOpen):
                _vm!.StopRecording();
                break;
            case nameof(MainViewModel.SettingsPage):
                _vm!.StopRecording();
                ShowTitle();
                PageScroller.ScrollToTop();
                Rise(Head, 8);
                Rise(Pages, 14);
                break;
            case nameof(MainViewModel.IsEditingTheme) when _vm!.IsEditingTheme:
                Rise(ThemeEditor, 14);
                Dispatcher.BeginInvoke(() => ThemeEditor.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
                break;
            case nameof(MainViewModel.TranslateTo):
                ShowLanguage();
                break;
        }
    }

    private void ShowTitle()
    {
        var (title, note) = Titles.TryGetValue(_vm!.SettingsPage, out var t) ? t : Titles["playback"];
        PageTitle.Text = L.T(title);
        PageNote.Text = L.T(note);
    }

    /// <summary>A page fades and rises into place.</summary>
    private static void Rise(FrameworkElement el, double from)
    {
        if (el.RenderTransform is not TranslateTransform { IsFrozen: false } move) el.RenderTransform = move = new TranslateTransform();
        var ease = Motion.Ease;
        // A picture of itself while it moves, so fading it doesn't redraw every row.
        el.CacheMode ??= new BitmapCache(VisualTreeHelper.GetDpi(el).DpiScaleX) { SnapsToDevicePixels = true };
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        var glide = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease };
        glide.Completed += (_, _) => el.CacheMode = null;
        move.BeginAnimation(TranslateTransform.YProperty, glide);
    }

    private void OwnLanguage_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (var (code, name) in _vm!.OwnLanguages)
        {
            var item = new MenuItem { Header = name };
            if (code == _vm.Language) (item.FontWeight, item.Header) = (FontWeights.Bold, name + "  ✓");
            item.Click += (_, _) => _vm.SetLanguage(code);
            menu.Items.Add(item);
            if (code == "windows") menu.Items.Add(new Separator());
        }
        menu.IsOpen = true;
    }

    private void ShowLanguage() => LanguageName.Text = _vm!.Languages.FirstOrDefault(l => l.Code == _vm.TranslateTo)?.Name ?? _vm.TranslateTo;

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LanguageButton, Placement = PlacementMode.Bottom, MaxHeight = 360 };
        foreach (var l in _vm!.Languages)
            menu.Items.Add(new MenuItem { Header = l.Name, Command = _vm.SetTranslateToCommand, CommandParameter = l.Code });
        menu.IsOpen = true;
    }

    private async void LyricsFrom_Click(object sender, RoutedEventArgs e) => await ShowLyricsSourcesAsync((UIElement)sender, _vm!);

    /// <summary>The places the playing song's lyrics were found at, to pick from (also under the lyrics themselves).</summary>
    internal static async Task ShowLyricsSourcesAsync(UIElement at, MainViewModel vm)
    {
        var choices = await vm.LyricsChoicesAsync();
        if (choices.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom };
        foreach (var (from, name, on) in choices)
        {
            if (from == "none") menu.Items.Add(new Separator());
            var item = new MenuItem { Header = name };
            if (on) (item.FontWeight, item.Header) = (FontWeights.Bold, name + "  ✓");
            item.Click += (_, _) => vm.PickLyricsFrom(from);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void Output_Click(object sender, RoutedEventArgs e) => ShowOutputs(OutputButton, _vm!);

    /// <summary>The speakers and headphones to choose from (also from the volume button's menu).</summary>
    internal static void ShowOutputs(UIElement at, MainViewModel vm)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom };
        MenuItem Entry(string name, AudioOutput? output)
        {
            var item = new MenuItem { Header = name };
            if (vm.IsOutput(output)) (item.FontWeight, item.Header) = (FontWeights.Bold, name + "  ✓");
            item.Click += (_, _) => vm.SetOutput(output);
            return item;
        }
        menu.Items.Add(Entry(L.T("Same as Windows"), null));
        if (AudioOutputs.All.Count > 0) menu.Items.Add(new Separator());
        foreach (var o in AudioOutputs.All.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)) menu.Items.Add(Entry(o.Name, o));
        menu.IsOpen = true;
    }

    private void FocusWhenShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox box)
            Dispatcher.BeginInvoke(() => { System.Windows.Input.Keyboard.Focus(box); box.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Charts_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ChartsButton, Placement = PlacementMode.Bottom, MaxHeight = 360 };
        foreach (var (code, name) in _vm!.ChartCountries)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => _vm.SetChartsCountry(code);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void MixImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = L.T("Choose a picture for your mixes"), Filter = L.T("Pictures") + "|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp|" + L.T("All files") + "|*.*" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _vm!.SetMixImage(dialog.FileName);
    }

    /// <summary>Your own picture on or off; the first time, it asks which one.</summary>
    private void MixOwn_Click(object sender, RoutedEventArgs e)
    {
        var on = ((CheckBox)sender).IsChecked == true;
        if (on && !_vm!.HasMixImage) MixImage_Click(sender, e);
        else _vm!.MixOwn = on;
        ((CheckBox)sender).GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget(); // off again if none was chosen
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e) => ChooseFiles(Window.GetWindow(this), _vm!);

    /// <summary>Asks for music files and adds them (also from the "Your files" page).</summary>
    internal static void ChooseFiles(Window? owner, MainViewModel vm)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Add songs"), Multiselect = true,
            Filter = $"{L.T("Music")}|{string.Join(';', LocalMusic.Types.Select(t => "*" + t))}|{L.T("All files")}|*.*",
        };
        if (dialog.ShowDialog(owner) == true) _ = vm.AddLocalAsync(dialog.FileNames);
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Add a folder of songs") };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = _vm!.AddLocalAsync([dialog.FolderName]);
    }

    private void ShowReleases_Click(object sender, RoutedEventArgs e)
    {
        _vm!.CloseSettingsCommand.Execute(null);
        _vm.OpenReleasesCommand.Execute(null);
    }

    private void MoveStorage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Keep Yesify's music in") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        // A folder of its own, unless it's an empty one already.
        var dir = dialog.FolderName;
        var empty = System.IO.Directory.Exists(dir) && !System.IO.Directory.EnumerateFileSystemEntries(dir).Any();
        _ = _vm!.MoveStorageAsync(empty || System.IO.Path.GetFileName(dir).Equals("Yesify", StringComparison.OrdinalIgnoreCase) ? dir : System.IO.Path.Combine(dir, "Yesify"));
    }

    private void MoveBack_Click(object sender, RoutedEventArgs e) => _ = _vm!.MoveStorageAsync(null);

    /// <summary>The license, or the libraries' notices.</summary>
    private void Legal_Click(object sender, RoutedEventArgs e)
    {
        try { Legal.Open((sender as FrameworkElement)?.Tag as string ?? "license"); }
        catch (Exception ex) { _vm!.Fail(L.T("Couldn't open that"), ex); }
    }

    private void RemoveDownloads_Click(object sender, RoutedEventArgs e) => _vm!.RemoveDownloads(_vm.AllDownloads); // (the button has asked already)
}
