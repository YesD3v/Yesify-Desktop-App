// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Yesify.Models;
using Yesify.Services;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// Explore's moving parts, the rows and shelves that go on sideways (there and on every other page), and the "Not
/// Interested" menu.
/// </summary>
public partial class MainWindow
{
    private void InitExplore()
    {
        Vm.HotShelf.Columns.CollectionChanged += OnHotShelfChanged;
        Closed += (_, _) => Vm.HotShelf.Columns.CollectionChanged -= OnHotShelfChanged;
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(OnTiltedWheel);
    }

    /// <summary>A tilted wheel, or two fingers sideways on a touchpad: WPF doesn't know them, so the row under the pointer is told here.</summary>
    private IntPtr OnTiltedWheel(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int MouseHWheel = 0x020E;
        if (msg != MouseHWheel || SideRow.Around(Mouse.DirectlyOver as DependencyObject) is not { } row) return IntPtr.Zero;
        row.Turn((short)(wParam.ToInt64() >> 16) * 0.9);
        handled = true;
        return IntPtr.Zero;
    }

    // ---------------------------------------------------------------- rows that go on

    private void Row_NearEnd(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: HomeSection row }) _ = Vm.FillSectionAsync(row);
    }

    private void ArtistSongs_NearEnd(object sender, RoutedEventArgs e) => _ = Vm.FillArtistSongsAsync();

    private bool _queueGrowing;

    private void QueueScroller_ScrollChanged(object sender, ScrollChangedEventArgs e) => GrowQueue();

    /// <summary>The end of Up next is coming into sight: it lists more, a few at a time, until there's enough below.</summary>
    private void GrowQueue()
    {
        if (_queueGrowing || !Vm.HasMoreUpNext || !QueueScroller.IsVisible || QueueScroller.ScrollableHeight - QueueScroller.VerticalOffset > QueueScroller.ViewportHeight + 300) return;
        _queueGrowing = true;
        Dispatcher.BeginInvoke(() =>
        {
            Vm.ShowMoreQueue();
            Dispatcher.BeginInvoke(() => // once those have been laid out
            {
                _queueGrowing = false;
                GrowQueue();
            }, System.Windows.Threading.DispatcherPriority.Background);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    // ---------------------------------------------------------------- songs in a shelf

    private void ShelfSong_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ShelfSong song, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();
        FillShelfMenu(menu.Items, song);
    }

    private void ShelfMore_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: ShelfSong song } button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        FillShelfMenu(menu.Items, song);
        menu.IsOpen = true;
    }

    private void FillShelfMenu(ItemCollection items, ShelfSong song)
    {
        items.Add(Item(L.T("Play"), () => Vm.PlayShelfCommand.Execute(song)));
        AddSongItems(items, song.Track);
    }

    // Resting on a song gets it ready, like in the lists.
    private void ShelfSong_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShelfSong song }) RestOn(song.Track);
    }

    private void ShelfSong_MouseLeave(object sender, MouseEventArgs e) => RestOn(null);

    // ---------------------------------------------------------------- the spotlight

    private void Deck_Open(object sender, RoutedEventArgs e) => Vm.OpenSpotCommand.Execute(null);
    private void Spot_Open(object sender, MouseButtonEventArgs e) => Vm.OpenSpotCommand.Execute(null);

    private void Spot_OpenArtist(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Vm.OpenSpotArtistCommand.Execute(null);
    }

    private void SpotMore_Click(object sender, RoutedEventArgs e)
    {
        if (Vm.Spot?.Album is not { } album) return;
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        FillTileMenu(menu.Items, album);
        menu.IsOpen = true;
    }

    /// <summary>A narrower page: smaller covers, then none, and the words get what's left.</summary>
    private void SpotArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = SpotArea.ActualWidth;
        var side = width switch { >= 860 => 236.0, >= 700 => 196, >= 560 => 148, _ => 0 };
        SpotDeck.Visibility = side > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (side > 0 && Deck.Side != side) Deck.Side = SpotDots.Width = side;
        SpotWords.MaxWidth = Math.Max(240, width - (side > 0 ? side * 1.335 + 16 + 34 : 0));
    }

    /// <summary>Another list: its songs fade and slide in.</summary>
    private void OnHotShelfChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset || !IsVisible || !Vm.IsExploreView) return;
        HotSongs.BeginAnimation(OpacityProperty, Motion.Between(0, 1, 360, 40));
        if (HotSongs.RenderTransform is not TranslateTransform { IsFrozen: false } move) HotSongs.RenderTransform = move = new TranslateTransform();
        move.BeginAnimation(TranslateTransform.XProperty, Motion.Between(26, 0, 460, 40));
    }

    // ---------------------------------------------------------------- not interested

    /// <summary>
    /// "Not Interested ▸": this song, anyone on it, its album, or its whole type of music (looked up now if it isn't
    /// known yet). What's been turned down already can be allowed again.
    /// </summary>
    private MenuItem NotInterestedMenu(Func<List<NotEntry>> choices, string? artist)
    {
        var menu = new MenuItem { Header = L.T("Not Interested") };
        void Fill()
        {
            menu.Items.Clear();
            var all = choices();
            foreach (var entry in all)
            {
                var gone = Vm.IsNotInterested(entry);
                menu.Items.Add(Item(Words(entry, gone), () =>
                {
                    if (gone) Vm.AllowAgainCommand.Execute(entry);
                    else Vm.NotInterested(entry);
                }));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("More in Settings…"), () => Vm.OpenSettingsCommand.Execute("taste")));
        }
        Fill();
        if (!string.IsNullOrWhiteSpace(artist) && choices().All(c => c.Kind != NotKind.Style)) _ = Find();
        return menu;

        async Task Find()
        {
            if (await Vm.TypeOfMusicAsync(artist!) != null) Fill();
        }

        static string Words(NotEntry e, bool gone) => e.Kind switch
        {
            NotKind.Song => gone ? L.T("Allow This Song Again") : L.T("This Song"),
            NotKind.Artist => gone ? L.F($"Allow {e.Name} Again") : L.F($"The Artist {e.Name}"),
            NotKind.Album => gone ? L.F($"Allow “{e.Name}” Again") : L.F($"The Album “{e.Name}”"),
            NotKind.Style => gone ? L.F($"Allow {L.T(e.Name)} Again") : L.F($"All {L.T(e.Name)}"),
            _ => gone ? L.T("Allow It Again") : e.Detail == "Mix" ? L.T("This Mix") : L.T("This Playlist"),
        };
    }
}
