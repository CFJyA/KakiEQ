using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using KakiEQ_WinUI.Helpers;
using KakiEQ_WinUI.Models;
using KakiEQ_WinUI.ViewModels;

namespace KakiEQ_WinUI.Views
{
    public sealed partial class PlaylistDetailView : Page
    {
        public PlaylistDetailViewModel? ViewModel => DataContext as PlaylistDetailViewModel;
        private INotifyCollectionChanged? _observedTracks;

        public PlaylistDetailView()
        {
            InitializeComponent();
            DataContextChanged += (s, e) =>
            {
                Bindings?.Update();
                HookTracksCollection();
            };
            Loaded += (s, e) => HookTracksCollection();
            Unloaded += (s, e) => UnhookTracksCollection();
            ActualThemeChanged += (s, e) => ViewModel?.RefreshSortVisualProperties();
        }

        private void UnhookTracksCollection()
        {
            if (_observedTracks != null)
            {
                _observedTracks.CollectionChanged -= Tracks_CollectionChanged;
                _observedTracks = null;
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is PlaylistDetailViewModel vm)
            {
                DataContext = vm;
            }
            FluidAnimationHelper.PlayPageEntranceAnimation(this);
        }

        private void HookTracksCollection()
        {
            if (_observedTracks != null)
            {
                _observedTracks.CollectionChanged -= Tracks_CollectionChanged;
                _observedTracks = null;
            }

            if (ViewModel?.Tracks is INotifyCollectionChanged observable)
            {
                _observedTracks = observable;
                _observedTracks.CollectionChanged += Tracks_CollectionChanged;
            }
        }

        private void Tracks_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Move && ViewModel?.IsCustomSort == true)
            {
                _ = ViewModel.ReorderTracksAsync();
            }
        }

        private void TracksListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            if (ViewModel?.IsCustomSort == true)
            {
                _ = ViewModel.ReorderTracksAsync();
            }
        }

        private void Track_ItemClick(object sender, ItemClickEventArgs e)
        {
            var vm = ViewModel ?? DataContext as PlaylistDetailViewModel;
            if (e.ClickedItem is Track track && vm != null)
            {
                _ = MainViewModel.Instance?.PlayTrackAsync(track, new List<Track>(vm.Tracks));
            }
        }

        private async void EditPlaylist_Click(object sender, RoutedEventArgs e)
        {
            var vm = ViewModel ?? DataContext as PlaylistDetailViewModel;
            if (vm != null)
            {
                var xamlRoot = this.XamlRoot ?? MainWindow.Instance?.Content?.XamlRoot;
                if (xamlRoot == null) return;

                bool edited = await PlaylistDialogHelper.ShowEditPlaylistDialogAsync(xamlRoot, vm.CurrentPlaylist);
                if (edited)
                {
                    await vm.RefreshDetailsAsync();
                }
            }
        }

        private async void DeletePlaylist_Click(object sender, RoutedEventArgs e)
        {
            var vm = ViewModel ?? DataContext as PlaylistDetailViewModel;
            if (vm != null)
            {
                var xamlRoot = this.XamlRoot ?? MainWindow.Instance?.Content?.XamlRoot;
                if (xamlRoot == null)
                {
                    vm.DeletePlaylistCommand.Execute(null);
                    return;
                }

                var confirmDialog = new ContentDialog
                {
                    Title = "Eliminar playlist",
                    Content = $"¿Estás seguro de que deseas eliminar la playlist \"{vm.CurrentPlaylist.Name}\"? Esta acción no se puede deshacer.",
                    PrimaryButtonText = "Eliminar",
                    CloseButtonText = "Cancelar",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = xamlRoot
                };

                var result = await confirmDialog.ShowAsync();
                if (result == ContentDialogResult.Primary)
                {
                    vm.DeletePlaylistCommand.Execute(null);
                }
            }
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            var vm = ViewModel ?? DataContext as PlaylistDetailViewModel;
            if (sender is FrameworkElement btn && ((btn.Tag as Track) ?? (btn.DataContext as Track)) is Track track)
            {
                TrackContextMenuHelper.ShowAtTarget(
                    track,
                    btn,
                    null,
                    onRemoveFromPlaylist: () => vm?.RemoveTrackCommand.Execute(track));
            }
        }

        private void TrackRow_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
        {
            var vm = ViewModel ?? DataContext as PlaylistDetailViewModel;
            if (sender is FrameworkElement row && ((row.Tag as Track) ?? (row.DataContext as Track)) is Track track)
            {
                TrackContextMenuHelper.ShowAtTarget(
                    track,
                    row,
                    e.GetPosition(row),
                    onRemoveFromPlaylist: () => vm?.RemoveTrackCommand.Execute(track));
            }
        }

        private async void OpenKronatlCodex_Click(object sender, RoutedEventArgs e)
        {
            var vm = ViewModel;
            if (vm?.CurrentPlaylist == null) return;

            var kronatlService = MainViewModel.Instance?.KronatlService;
            var dbService = MainViewModel.Instance?.DbService;
            if (kronatlService == null || dbService == null) return;

            var allTracks = await dbService.GetAllTracksAsync();
            var allSeasons = await kronatlService.GetAllSeasonsAsync(allTracks);

            var season = allSeasons.FirstOrDefault(s => s.PlaylistName.Equals(vm.CurrentPlaylist.Name, StringComparison.OrdinalIgnoreCase))
                         ?? allSeasons.FirstOrDefault(s => vm.CurrentPlaylist.Name.Contains(s.SeasonName, StringComparison.OrdinalIgnoreCase));

            if (season != null)
            {
                MainWindow.Instance?.OpenKronatlCodex(season);
            }
        }

        private void DetailRootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double w = e.NewSize.Width;
            if (w <= 0 || DetailLeftCol == null) return;

            bool isCompact = w < 820;
            DetailLeftCol.Width = new GridLength(w < 620 ? 190 : (isCompact ? Math.Round(Math.Clamp(w * 0.34, 210, 320)) : 360));
            if (DetailRootGrid != null)
            {
                DetailRootGrid.Padding = w < 680 ? new Thickness(12, 12, 12, 0) : new Thickness(24, 18, 24, 0);
            }
            if (DetailVertSep != null)
            {
                DetailVertSep.Margin = w < 680 ? new Thickness(0, 4, 10, 116) : new Thickness(0, 4, 20, 116);
            }
        }
    }
}
