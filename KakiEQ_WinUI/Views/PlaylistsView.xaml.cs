using System;
using System.Collections.Specialized;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using KakiEQ_WinUI.Helpers;
using KakiEQ_WinUI.Models;
using KakiEQ_WinUI.ViewModels;

namespace KakiEQ_WinUI.Views
{
    public sealed partial class PlaylistsView : Page
    {
        public PlaylistsViewModel? ViewModel => (DataContext as PlaylistsViewModel) ?? MainViewModel.Instance?.PlaylistsVm;
        private PlaylistsViewModel? _subscribedVm;

        public PlaylistsView()
        {
            if (MainViewModel.Instance != null)
            {
                DataContext = MainViewModel.Instance.PlaylistsVm;
            }
            InitializeComponent();
            AttachCollectionAnimationHook(ViewModel);
            DataContextChanged += (s, e) =>
            {
                Bindings?.Update();
                AttachCollectionAnimationHook(ViewModel);
            };
        }

        private void AttachCollectionAnimationHook(PlaylistsViewModel? vm)
        {
            if (ReferenceEquals(_subscribedVm, vm)) return;
            if (_subscribedVm != null)
            {
                _subscribedVm.Playlists.CollectionChanged -= Playlists_CollectionChanged;
            }
            _subscribedVm = vm;
            if (_subscribedVm != null)
            {
                _subscribedVm.Playlists.CollectionChanged += Playlists_CollectionChanged;
            }
        }

        private void Playlists_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems == null) return;
            foreach (var item in e.NewItems)
            {
                if (item is Playlist p && !p.IsCreateCard)
                {
                    DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Normal, () =>
                    {
                        if (PlaylistsGridView?.ContainerFromItem(p) is FrameworkElement container)
                        {
                            FluidAnimationHelper.AnimatePopIn(container);
                        }
                    });
                }
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is PlaylistsViewModel vm && DataContext != vm)
            {
                DataContext = vm;
                Bindings?.Update();
            }
            FluidAnimationHelper.PlayPageEntranceAnimation(this);
        }

        private void Playlist_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is Playlist playlist)
            {
                if (playlist.IsCreateCard)
                {
                    CreatePlaylist_Click(sender, new RoutedEventArgs());
                    return;
                }

                MainViewModel.Instance?.NavigateToPlaylist(playlist);
            }
        }

        private async void CreatePlaylist_Click(object sender, RoutedEventArgs e)
        {
            var xamlRoot = this.XamlRoot ?? MainWindow.Instance?.Content?.XamlRoot;
            if (xamlRoot == null) return;

            await PlaylistDialogHelper.ShowCreatePlaylistDialogAsync(xamlRoot);
        }

        private async void PlayPlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.Tag is Playlist playlist)
            {
                var dbService = MainViewModel.Instance?.DbService;
                if (dbService != null)
                {
                    var tracks = await dbService.GetTracksForPlaylistAsync(playlist.Name);
                    if (tracks.Count > 0 && MainViewModel.Instance != null)
                    {
                        await MainViewModel.Instance.PlayTrackAsync(tracks[0], tracks);
                    }
                }
            }
        }

        private async void EditPlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.Tag is Playlist playlist)
            {
                var xamlRoot = this.XamlRoot ?? MainWindow.Instance?.Content?.XamlRoot;
                if (xamlRoot == null) return;

                await PlaylistDialogHelper.ShowEditPlaylistDialogAsync(xamlRoot, playlist);
            }
        }

        private async void DeletePlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.Tag is Playlist playlist)
            {
                var xamlRoot = this.XamlRoot ?? MainWindow.Instance?.Content?.XamlRoot;
                if (xamlRoot == null) return;

                var confirmDialog = new ContentDialog
                {
                    Title = "Eliminar Playlist",
                    Content = $"¿Estás seguro de que deseas eliminar la playlist \"{playlist.Name}\"?",
                    PrimaryButtonText = "Eliminar",
                    CloseButtonText = "Cancelar",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = xamlRoot
                };

                var res = await confirmDialog.ShowAsync();
                if (res == ContentDialogResult.Primary && ViewModel != null)
                {
                    await ViewModel.DeletePlaylistAsync(playlist);
                    MainWindow.Instance?.ShowToast($"Playlist \"{playlist.Name}\" eliminada");
                }
            }
        }
    }
}
