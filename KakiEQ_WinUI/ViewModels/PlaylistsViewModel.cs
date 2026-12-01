using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using KakiEQ_WinUI.Helpers;
using KakiEQ_WinUI.Models;
using KakiEQ_WinUI.Services.Data;

namespace KakiEQ_WinUI.ViewModels
{
    public class PlaylistsViewModel : ViewModelBase
    {
        private readonly DatabaseService _dbService;

        public BulkObservableCollection<Playlist> Playlists { get; } = new();

        public ICommand CreatePlaylistCommand { get; }

        public PlaylistsViewModel(DatabaseService dbService)
        {
            _dbService = dbService;
            CreatePlaylistCommand = new RelayCommand(async () => await CreatePlaylistAsync());
            _ = LoadPlaylistsAsync();
        }

        public async Task LoadPlaylistsAsync()
        {
            var playlists = await _dbService.GetAllPlaylistsAsync();
            RunOnUIThread(() =>
            {
                var items = new List<Playlist>(playlists.Count + 1)
                {
                    new Playlist
                    {
                        Id = -1,
                        Name = "Crear Playlist",
                        IsCreateCard = true
                    }
                };
                items.AddRange(playlists.Where(x => !x.IsCreateCard));
                Playlists.ReplaceAll(items);
            });
        }

        public void EnsureCreateCardExists()
        {
            if (Playlists.Count == 0 || !Playlists[0].IsCreateCard)
            {
                Playlists.Insert(0, new Playlist
                {
                    Id = -1,
                    Name = "Crear Playlist",
                    IsCreateCard = true
                });
            }
        }

        public void InsertPlaylistInstant(Playlist newPlaylist)
        {
            if (newPlaylist == null || newPlaylist.IsCreateCard) return;
            RunOnUIThread(() =>
            {
                EnsureCreateCardExists();
                var existing = Playlists.FirstOrDefault(p => !p.IsCreateCard && p.Id == newPlaylist.Id);
                if (existing == null)
                {
                    Playlists.Insert(Math.Min(1, Playlists.Count), newPlaylist);
                }
                else
                {
                    existing.Name = newPlaylist.Name;
                    existing.Description = newPlaylist.Description;
                    existing.CoverImagePath = newPlaylist.CoverImagePath;
                    existing.TrackCount = newPlaylist.TrackCount;
                }
            });
        }

        public void UpdatePlaylistInstant(Playlist updated)
        {
            if (updated == null || updated.IsCreateCard) return;
            RunOnUIThread(() =>
            {
                var match = Playlists.FirstOrDefault(p => !p.IsCreateCard &&
                    (p.Id == updated.Id || p.Name.Equals(updated.Name, StringComparison.OrdinalIgnoreCase)));
                if (match != null && !ReferenceEquals(match, updated))
                {
                    match.Name = updated.Name;
                    match.Description = updated.Description;
                    match.CoverImagePath = updated.CoverImagePath;
                    match.TrackCount = updated.TrackCount;
                    match.TrackIds = updated.TrackIds?.ToList() ?? match.TrackIds;
                    match.TrackFilePaths = updated.TrackFilePaths?.ToList() ?? match.TrackFilePaths;
                }
            });
        }

        public void UpdatePlaylistStatsInstant(string playlistName, int trackCount, string? coverImagePath)
        {
            if (string.IsNullOrWhiteSpace(playlistName)) return;
            RunOnUIThread(() =>
            {
                var match = Playlists.FirstOrDefault(p => !p.IsCreateCard && p.Name.Equals(playlistName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    match.TrackCount = trackCount;
                    if (!string.IsNullOrEmpty(coverImagePath))
                    {
                        match.CoverImagePath = coverImagePath;
                    }
                    else if (trackCount == 0)
                    {
                        match.CoverImagePath = null;
                    }
                }
            });
        }

        public void RemovePlaylistInstant(int playlistId)
        {
            RunOnUIThread(() =>
            {
                var match = Playlists.FirstOrDefault(p => !p.IsCreateCard && p.Id == playlistId);
                if (match != null)
                {
                    Playlists.Remove(match);
                }
            });
        }

        public async Task CreatePlaylistAsync(string? name = null)
        {
            int realCount = Playlists.Count(p => !p.IsCreateCard);
            string playlistName = string.IsNullOrWhiteSpace(name) ? $"Playlist {realCount + 1}" : name;
            var newPlaylist = new Playlist { Name = playlistName, TrackCount = 0 };
            var created = await _dbService.CreatePlaylistWithTracksAsync(newPlaylist);
            if (MainViewModel.Instance != null)
            {
                MainViewModel.Instance.NotifyPlaylistCreated(created);
            }
            else
            {
                InsertPlaylistInstant(created);
            }
        }

        public async Task DeletePlaylistAsync(Playlist playlist)
        {
            if (playlist == null || playlist.IsCreateCard) return;
            if (MainViewModel.Instance != null)
            {
                MainViewModel.Instance.NotifyPlaylistDeleted(playlist.Id);
            }
            else
            {
                RemovePlaylistInstant(playlist.Id);
            }
            await _dbService.DeletePlaylistAsync(playlist.Id);
        }
    }
}

