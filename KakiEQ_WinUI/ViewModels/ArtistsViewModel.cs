using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using KakiEQ_WinUI.Helpers;
using KakiEQ_WinUI.Models;
using KakiEQ_WinUI.Services.Data;

namespace KakiEQ_WinUI.ViewModels
{
    public class ArtistsViewModel : ViewModelBase
    {
        private readonly DatabaseService _dbService;
        private readonly List<ArtistItem> _allArtists = new();
        private string _searchQuery = string.Empty;

        public BulkObservableCollection<ArtistItem> Artists { get; } = new();

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                if (_searchQuery != value)
                {
                    _searchQuery = value;
                    OnPropertyChanged();
                    FilterArtists();
                }
            }
        }

        public string TotalArtistsCountFormatted => $"{Artists.Count} {(Artists.Count == 1 ? "artista" : "artistas")}";

        public ArtistsViewModel(DatabaseService dbService)
        {
            _dbService = dbService;
            _ = LoadArtistsAsync();
        }

        public async Task LoadArtistsAsync()
        {
            var uniqueArtists = await Task.Run(async () =>
            {
                var tracks = await _dbService.GetAllTracksAsync();
                var artistTracksMap = new Dictionary<string, List<Track>>(StringComparer.OrdinalIgnoreCase);

                foreach (var track in tracks)
                {
                    var artists = Helpers.ArtistHelper.SplitArtists(track.Artist)
                        .Concat(string.IsNullOrWhiteSpace(track.AlbumArtist)
                            ? Enumerable.Empty<string>()
                            : Helpers.ArtistHelper.SplitArtists(track.AlbumArtist))
                        .Where(a => !a.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase);

                    bool anyAdded = false;
                    foreach (var artist in artists)
                    {
                        anyAdded = true;
                        if (!artistTracksMap.TryGetValue(artist, out var list))
                        {
                            list = new List<Track>();
                            artistTracksMap[artist] = list;
                        }
                        list.Add(track);
                    }

                    if (!anyAdded)
                    {
                        if (!artistTracksMap.TryGetValue("Unknown Artist", out var list))
                        {
                            list = new List<Track>();
                            artistTracksMap["Unknown Artist"] = list;
                        }
                        list.Add(track);
                    }
                }

                var result = new List<ArtistItem>();
                foreach (var kvp in artistTracksMap)
                {
                    string artistName = kvp.Key;
                    var aTracks = kvp.Value;
                    string? customPhoto = _dbService.GetArtistPhotoPath(artistName);
                    string? cover = customPhoto ?? aTracks.FirstOrDefault(t => !string.IsNullOrEmpty(t.CoverImagePath))?.CoverImagePath;

                    result.Add(new ArtistItem
                    {
                        Name = artistName,
                        CoverImagePath = cover,
                        TrackCount = aTracks.Count,
                        AlbumCount = aTracks
                            .Where(t => !string.IsNullOrWhiteSpace(t.Album))
                            .Select(t => t.Album.Trim())
                            .Distinct(StringComparer.Ordinal)
                            .Count()
                    });
                }

                return result.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
            });

            RunOnUIThread(() =>
            {
                _allArtists.Clear();
                _allArtists.AddRange(uniqueArtists);
                FilterArtists();
            });
        }

        private void FilterArtists()
        {
            string query = (_searchQuery ?? string.Empty).Trim().ToLowerInvariant();
            var filtered = string.IsNullOrEmpty(query)
                ? _allArtists
                : _allArtists.Where(a => a.Name != null && a.Name.ToLowerInvariant().Contains(query)).ToList();

            Artists.ReplaceAll(filtered);
            OnPropertyChanged(nameof(TotalArtistsCountFormatted));
        }

        public void NotifyArtistPhotoChanged(string artistName, string photoPath)
        {
            if (string.IsNullOrWhiteSpace(artistName)) return;

            RunOnUIThread(() =>
            {
                var match = _allArtists.FirstOrDefault(a => a.Name.Equals(artistName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    match.CoverImagePath = photoPath;
                }

                var visibleMatch = Artists.FirstOrDefault(a => a.Name.Equals(artistName, StringComparison.OrdinalIgnoreCase));
                if (visibleMatch != null)
                {
                    visibleMatch.CoverImagePath = photoPath;
                }
            });
        }
    }
}
