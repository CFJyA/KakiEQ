using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KakiEQ_WinUI.Models;

namespace KakiEQ_WinUI.Services.Data
{
    public class DatabaseService
    {
        private readonly string _dbPath;
        private readonly string _playlistsDbPath;
        private readonly string _deviceEqProfilesDbPath;
        private readonly SemaphoreSlim _tracksLock = new(1, 1);
        private readonly SemaphoreSlim _playlistsLock = new(1, 1);
        private readonly SemaphoreSlim _deviceProfilesLock = new(1, 1);

        private List<Track>? _cachedTracks;
        private List<Playlist>? _cachedPlaylists;
        private List<DeviceEqProfile>? _cachedDeviceEqProfiles;
        private readonly ConcurrentDictionary<string, string?> _artistPhotoCache = new(StringComparer.OrdinalIgnoreCase);

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = false
        };

        private static Task WriteJsonAtomicallyAsync(string targetPath, string json)
        {
            return Task.Run(() =>
            {
                string tmpPath = targetPath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, targetPath, overwrite: true);
            });
        }

        public DatabaseService(string? customDataFolder = null)
        {
            var dataFolder = !string.IsNullOrWhiteSpace(customDataFolder)
                ? customDataFolder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KakiEQ");
            _dbPath = Path.Combine(dataFolder, "library_data.json");
            _playlistsDbPath = Path.Combine(dataFolder, "playlists_data.json");
            _deviceEqProfilesDbPath = Path.Combine(dataFolder, "device_eq_profiles.json");
            Directory.CreateDirectory(dataFolder);
        }

        public async Task<List<Track>> GetAllTracksAsync()
        {
            await _tracksLock.WaitAsync();
            try
            {
                if (_cachedTracks != null)
                {
                    return _cachedTracks.ToList();
                }

                if (!File.Exists(_dbPath))
                {
                    _cachedTracks = new List<Track>();
                    return new List<Track>();
                }

                var json = await Task.Run(() => File.ReadAllText(_dbPath));
                var tracks = JsonSerializer.Deserialize<List<Track>>(json) ?? new List<Track>();
                _cachedTracks = tracks.OrderBy(t => t.Artist).ThenBy(t => t.Album).ThenBy(t => t.TrackNumber).ToList();
                return _cachedTracks.ToList();
            }
            catch
            {
                return _cachedTracks != null ? _cachedTracks.ToList() : new List<Track>();
            }
            finally
            {
                _tracksLock.Release();
            }
        }

        private async Task<List<Track>> LoadTracksLockedAsync()
        {
            if (_cachedTracks != null)
                return _cachedTracks;

            if (!File.Exists(_dbPath))
            {
                _cachedTracks = new List<Track>();
                return _cachedTracks;
            }

            try
            {
                var json = await Task.Run(() => File.ReadAllText(_dbPath));
                var tracks = JsonSerializer.Deserialize<List<Track>>(json) ?? new List<Track>();
                _cachedTracks = tracks.OrderBy(t => t.Artist).ThenBy(t => t.Album).ThenBy(t => t.TrackNumber).ToList();
            }
            catch
            {
                _cachedTracks = new List<Track>();
            }
            return _cachedTracks;
        }

        public async Task InsertTracksAsync(IEnumerable<Track> tracks)
        {
            await _tracksLock.WaitAsync();
            try
            {
                var ordered = tracks.OrderBy(t => t.Artist).ThenBy(t => t.Album).ThenBy(t => t.TrackNumber).ToList();
                _cachedTracks = ordered;
                var json = JsonSerializer.Serialize(ordered, JsonOptions);
                await WriteJsonAtomicallyAsync(_dbPath, json);
            }
            finally
            {
                _tracksLock.Release();
            }
        }

        public async Task ClearLibraryAsync()
        {
            await _tracksLock.WaitAsync();
            try
            {
                _cachedTracks = new List<Track>();
                if (File.Exists(_dbPath))
                {
                    await Task.Run(() => File.Delete(_dbPath));
                }
            }
            finally
            {
                _tracksLock.Release();
            }
        }

        private async Task<List<Playlist>> LoadPlaylistsLockedAsync()
        {
            if (_cachedPlaylists != null)
                return _cachedPlaylists;

            if (!File.Exists(_playlistsDbPath))
            {
                _cachedPlaylists = new List<Playlist>();
                return _cachedPlaylists;
            }

            try
            {
                var json = await Task.Run(() => File.ReadAllText(_playlistsDbPath));
                var playlists = JsonSerializer.Deserialize<List<Playlist>>(json) ?? new List<Playlist>();
                _cachedPlaylists = playlists.Where(p => !p.IsCreateCard).ToList();
                return _cachedPlaylists;
            }
            catch
            {
                return _cachedPlaylists ?? new List<Playlist>();
            }
        }

        private async Task SavePlaylistsLockedAsync(List<Playlist> playlists)
        {
            var cleanList = playlists.Where(p => !p.IsCreateCard).ToList();
            _cachedPlaylists = cleanList;
            var json = JsonSerializer.Serialize(cleanList, JsonOptions);
            await WriteJsonAtomicallyAsync(_playlistsDbPath, json);
        }

        public async Task<List<Playlist>> GetAllPlaylistsAsync()
        {
            if (_cachedPlaylists != null)
            {
                return _cachedPlaylists.Where(p => !p.IsCreateCard).ToList();
            }

            await _playlistsLock.WaitAsync();
            try
            {
                if (_cachedPlaylists != null)
                {
                    return _cachedPlaylists.Where(p => !p.IsCreateCard).ToList();
                }

                var playlists = await LoadPlaylistsLockedAsync();
                return playlists.Where(p => !p.IsCreateCard).ToList();
            }
            finally
            {
                _playlistsLock.Release();
            }
        }

        public async Task SavePlaylistsAsync(IEnumerable<Playlist> playlists)
        {
            await _playlistsLock.WaitAsync();
            try
            {
                await SavePlaylistsLockedAsync(playlists.ToList());
            }
            finally
            {
                _playlistsLock.Release();
            }
        }

        public async Task<Playlist> CreatePlaylistWithTracksAsync(Playlist playlist, IEnumerable<Track>? initialTracks = null)
        {
            await _playlistsLock.WaitAsync();
            try
            {
                var playlists = await LoadPlaylistsLockedAsync();
                playlist.Id = playlists.Any() ? playlists.Max(p => p.Id) + 1 : 1;
                playlist.CreatedAt = DateTime.Now;
                if (playlist.TrackIds == null) playlist.TrackIds = new List<int>();
                if (playlist.TrackFilePaths == null) playlist.TrackFilePaths = new List<string>();

                if (initialTracks != null)
                {
                    foreach (var track in initialTracks)
                    {
                        if (track == null) continue;
                        if (!playlist.TrackIds.Contains(track.Id))
                            playlist.TrackIds.Add(track.Id);
                        if (!string.IsNullOrEmpty(track.FilePath) && !playlist.TrackFilePaths.Contains(track.FilePath))
                            playlist.TrackFilePaths.Add(track.FilePath);
                        if (string.IsNullOrEmpty(playlist.CoverImagePath) && !string.IsNullOrEmpty(track.CoverImagePath))
                            playlist.CoverImagePath = track.CoverImagePath;
                    }
                }

                playlist.TrackCount = Math.Max(playlist.TrackIds.Count, playlist.TrackFilePaths.Count);
                playlists.Add(playlist);
                await SavePlaylistsLockedAsync(playlists);
                return playlist;
            }
            finally
            {
                _playlistsLock.Release();
            }
        }

        public async Task AddPlaylistAsync(Playlist playlist)
        {
            await CreatePlaylistWithTracksAsync(playlist, null);
        }

        public async Task DeletePlaylistAsync(int playlistId)
        {
            await _playlistsLock.WaitAsync();
            try
            {
                var playlists = await LoadPlaylistsLockedAsync();
                var existing = playlists.FirstOrDefault(p => p.Id == playlistId);
                if (existing != null)
                {
                    playlists.Remove(existing);
                    await SavePlaylistsLockedAsync(playlists);
                }
            }
            finally
            {
                _playlistsLock.Release();
            }
        }

        public async Task UpdatePlaylistAsync(Playlist playlist)
        {
            await _playlistsLock.WaitAsync();
            try
            {
                var playlists = await LoadPlaylistsLockedAsync();
                var existing = playlists.FirstOrDefault(p => p.Id == playlist.Id);
                if (existing != null)
                {
                    int idx = playlists.IndexOf(existing);
                    playlists[idx] = playlist;
                    await SavePlaylistsLockedAsync(playlists);
                }
            }
            finally
            {
                _playlistsLock.Release();
            }
        }

        public async Task AddTrackToPlaylistAsync(string playlistName, Track track)
        {
            if (track == null) return;
            await AddTracksToPlaylistAsync(playlistName, new[] { track });
        }

        public async Task AddTracksToPlaylistAsync(string playlistName, IEnumerable<Track> tracks)
        {
            await _playlistsLock.WaitAsync();
            try
            {
                var playlists = await LoadPlaylistsLockedAsync();
                var playlist = playlists.FirstOrDefault(p => p.Name.Equals(playlistName, StringComparison.OrdinalIgnoreCase));

                if (playlist == null)
                {
                    playlist = new Playlist { Name = playlistName, TrackCount = 0 };
                    playlist.Id = playlists.Any() ? playlists.Max(p => p.Id) + 1 : 1;
                    playlist.CreatedAt = DateTime.Now;
                    playlists.Add(playlist);
                }

                if (playlist.TrackIds == null) playlist.TrackIds = new List<int>();
                if (playlist.TrackFilePaths == null) playlist.TrackFilePaths = new List<string>();

                foreach (var track in tracks)
                {
                    if (track == null) continue;
                    if (!playlist.TrackIds.Contains(track.Id))
                    {
                        playlist.TrackIds.Add(track.Id);
                    }
                    if (!string.IsNullOrEmpty(track.FilePath) && !playlist.TrackFilePaths.Any(p => string.Equals(p, track.FilePath, StringComparison.OrdinalIgnoreCase)))
                    {
                        playlist.TrackFilePaths.Add(track.FilePath);
                    }
                    if (string.IsNullOrEmpty(playlist.CoverImagePath) && !string.IsNullOrEmpty(track.CoverImagePath))
                    {
                        playlist.CoverImagePath = track.CoverImagePath;
                    }
                }

                playlist.TrackCount = Math.Max(playlist.TrackIds.Count, playlist.TrackFilePaths.Count);
                await SavePlaylistsLockedAsync(playlists);
            }
            finally
            {
                _playlistsLock.Release();
            }
        }

        public async Task UpdatePlaylistTracksOrderAsync(string playlistName, IEnumerable<Track> orderedTracks)
        {
            await _playlistsLock.WaitAsync();
            try
            {
                var playlists = await LoadPlaylistsLockedAsync();
                var playlist = playlists.FirstOrDefault(p => p.Name.Equals(playlistName, StringComparison.OrdinalIgnoreCase));
                if (playlist != null)
                {
                    var trackList = orderedTracks.ToList();
                    playlist.TrackIds = trackList.Select(t => t.Id).ToList();
                    playlist.TrackFilePaths = trackList.Where(t => !string.IsNullOrEmpty(t.FilePath)).Select(t => t.FilePath).ToList();
                    playlist.TrackCount = playlist.TrackIds.Count;
                    await SavePlaylistsLockedAsync(playlists);
                }
            }
            finally
            {
                _playlistsLock.Release();
            }
        }

        public async Task<List<Track>> GetTracksForPlaylistAsync(string playlistName)
        {
            var playlists = await GetAllPlaylistsAsync();
            var playlist = playlists.FirstOrDefault(p => p.Name.Equals(playlistName, StringComparison.OrdinalIgnoreCase));

            if (playlist == null)
                return new List<Track>();

            var allTracks = await GetAllTracksAsync();
            var trackByPath = allTracks.Where(t => !string.IsNullOrEmpty(t.FilePath))
                                       .GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase)
                                       .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var trackById = allTracks.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());

            var result = new List<Track>();

            if (playlist.TrackFilePaths != null && playlist.TrackFilePaths.Count > 0)
            {
                foreach (var path in playlist.TrackFilePaths)
                {
                    if (trackByPath.TryGetValue(path, out var track))
                    {
                        if (!result.Contains(track))
                        {
                            result.Add(track);
                        }
                    }
                }
            }
            else if (playlist.TrackIds != null && playlist.TrackIds.Count > 0)
            {
                foreach (var id in playlist.TrackIds)
                {
                    if (trackById.TryGetValue(id, out var track))
                    {
                        if (!result.Contains(track))
                        {
                            result.Add(track);
                        }
                    }
                }
            }

            return result;
        }

        public async Task<bool> IsTrackInPlaylistAsync(string playlistName, Track track)
        {
            if (track == null) return false;
            var playlists = await GetAllPlaylistsAsync();
            var playlist = playlists.FirstOrDefault(p => p.Name.Equals(playlistName, StringComparison.OrdinalIgnoreCase));

            if (playlist == null) return false;
            if (!string.IsNullOrEmpty(track.FilePath) && playlist.TrackFilePaths != null && playlist.TrackFilePaths.Count > 0)
            {
                return playlist.TrackFilePaths.Any(p => p.Equals(track.FilePath, StringComparison.OrdinalIgnoreCase));
            }
            return playlist.TrackIds != null && playlist.TrackIds.Contains(track.Id);
        }

        public async Task RemoveTrackFromPlaylistAsync(string playlistName, Track track)
        {
            if (track == null) return;
            await _playlistsLock.WaitAsync();
            try
            {
                var playlists = await LoadPlaylistsLockedAsync();
                var playlist = playlists.FirstOrDefault(p => p.Name.Equals(playlistName, StringComparison.OrdinalIgnoreCase));

                if (playlist != null)
                {
                    playlist.TrackIds?.Remove(track.Id);
                    if (!string.IsNullOrEmpty(track.FilePath) && playlist.TrackFilePaths != null)
                    {
                        playlist.TrackFilePaths.RemoveAll(p => p.Equals(track.FilePath, StringComparison.OrdinalIgnoreCase));
                    }
                    playlist.TrackCount = playlist.TrackFilePaths?.Count > 0
                        ? playlist.TrackFilePaths.Count
                        : (playlist.TrackIds?.Count ?? 0);

                    if (playlist.TrackCount == 0)
                    {
                        playlist.CoverImagePath = null;
                    }

                    await SavePlaylistsLockedAsync(playlists);
                }
            }
            finally
            {
                _playlistsLock.Release();
            }
        }

        public async Task RecordTrackPlayAsync(Track track)
        {
            if (track == null) return;
            await _tracksLock.WaitAsync();
            try
            {
                var tracks = await LoadTracksLockedAsync();
                Track? existing = null;
                if (!string.IsNullOrEmpty(track.FilePath))
                {
                    existing = tracks.FirstOrDefault(t => !string.IsNullOrEmpty(t.FilePath) && t.FilePath.Equals(track.FilePath, StringComparison.OrdinalIgnoreCase));
                }
                existing ??= tracks.FirstOrDefault(t => t.Id == track.Id);

                if (existing != null)
                {
                    existing.PlayCount++;
                    existing.LastPlayed = DateTime.Now;
                    track.PlayCount = existing.PlayCount;
                    track.LastPlayed = existing.LastPlayed;
                    var json = JsonSerializer.Serialize(tracks, JsonOptions);
                    await WriteJsonAtomicallyAsync(_dbPath, json);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Database] Error recording play: {ex.Message}");
            }
            finally
            {
                _tracksLock.Release();
            }
        }

        public async Task SaveHarmonicDataBatchAsync(IEnumerable<Track> updatedTracks)
        {
            if (updatedTracks == null) return;
            var batch = updatedTracks.Where(t => t != null && !string.IsNullOrEmpty(t.FilePath)).ToList();
            if (batch.Count == 0) return;

            await _tracksLock.WaitAsync();
            try
            {
                var tracks = await LoadTracksLockedAsync();
                var map = tracks.Where(t => !string.IsNullOrEmpty(t.FilePath))
                                .GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase)
                                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                bool anyChanged = false;
                foreach (var src in batch)
                {
                    if (map.TryGetValue(src.FilePath, out var existing))
                    {
                        if (src.Bpm > 0 && Math.Abs(existing.Bpm - src.Bpm) > 0.01)
                        {
                            existing.Bpm = src.Bpm;
                            anyChanged = true;
                        }
                        if (!string.IsNullOrEmpty(src.CamelotKey) && existing.CamelotKey != src.CamelotKey)
                        {
                            existing.CamelotKey = src.CamelotKey;
                            anyChanged = true;
                        }
                        if (existing.HasUnembeddedMetadata != src.HasUnembeddedMetadata)
                        {
                            existing.HasUnembeddedMetadata = src.HasUnembeddedMetadata;
                            anyChanged = true;
                        }
                    }
                }

                if (anyChanged)
                {
                    var ordered = tracks.OrderBy(t => t.Artist).ThenBy(t => t.Album).ThenBy(t => t.TrackNumber).ToList();
                    _cachedTracks = ordered;
                    var json = JsonSerializer.Serialize(ordered, JsonOptions);
                    await WriteJsonAtomicallyAsync(_dbPath, json);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Database] Error saving harmonic batch: {ex.Message}");
            }
            finally
            {
                _tracksLock.Release();
            }
        }

        public string? GetArtistPhotoPath(string artistName)
        {
            if (string.IsNullOrWhiteSpace(artistName)) return null;

            return _artistPhotoCache.GetOrAdd(artistName, name =>
            {
                var artistsFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KakiEQ", "Artists");
                if (!Directory.Exists(artistsFolder)) return null;
                string safeName = string.Join("_", name.Split(Path.GetInvalidFileNameChars()));
                try
                {
                    var files = Directory.GetFiles(artistsFolder, $"{safeName}_*.*");
                    if (files.Length > 0)
                    {
                        return files.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).First();
                    }
                }
                catch { }
                return null;
            });
        }

        public string SaveArtistPhoto(string artistName, string sourceImagePath)
        {
            var artistsFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KakiEQ", "Artists");
            Directory.CreateDirectory(artistsFolder);
            string safeName = string.Join("_", artistName.Split(Path.GetInvalidFileNameChars()));

            try
            {
                var oldFiles = Directory.GetFiles(artistsFolder, $"{safeName}_*.*");
                foreach (var old in oldFiles)
                {
                    try { File.Delete(old); } catch { }
                }
            }
            catch { }

            string ext = Path.GetExtension(sourceImagePath);
            if (string.IsNullOrEmpty(ext)) ext = ".jpg";
            string targetPath = Path.Combine(artistsFolder, $"{safeName}_{DateTime.Now.Ticks}{ext}");
            File.Copy(sourceImagePath, targetPath, true);

            _artistPhotoCache[artistName] = targetPath;
            return targetPath;
        }

        public async Task<List<DeviceEqProfile>> GetAllDeviceEqProfilesAsync()
        {
            if (_cachedDeviceEqProfiles != null)
            {
                return _cachedDeviceEqProfiles.Select(p => p.Clone()).ToList();
            }

            await _deviceProfilesLock.WaitAsync();
            try
            {
                if (_cachedDeviceEqProfiles != null)
                {
                    return _cachedDeviceEqProfiles.Select(p => p.Clone()).ToList();
                }

                if (!File.Exists(_deviceEqProfilesDbPath))
                {
                    _cachedDeviceEqProfiles = new List<DeviceEqProfile>();
                    return new List<DeviceEqProfile>();
                }

                var json = await Task.Run(() => File.ReadAllText(_deviceEqProfilesDbPath));
                var profiles = JsonSerializer.Deserialize<List<DeviceEqProfile>>(json) ?? new List<DeviceEqProfile>();
                _cachedDeviceEqProfiles = profiles;
                return _cachedDeviceEqProfiles.Select(p => p.Clone()).ToList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Database] Error reading device EQ profiles: {ex.Message}");
                return _cachedDeviceEqProfiles?.Select(p => p.Clone()).ToList() ?? new List<DeviceEqProfile>();
            }
            finally
            {
                _deviceProfilesLock.Release();
            }
        }

        public async Task<DeviceEqProfile?> GetDeviceEqProfileAsync(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return null;
            var all = await GetAllDeviceEqProfilesAsync();
            return all.FirstOrDefault(p => p.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));
        }

        public DeviceEqProfile? GetCachedDeviceEqProfile(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId) || _cachedDeviceEqProfiles == null) return null;
            return _cachedDeviceEqProfiles.FirstOrDefault(p => p.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase))?.Clone();
        }

        public async Task SaveDeviceEqProfileAsync(DeviceEqProfile profile)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.DeviceId)) return;

            await _deviceProfilesLock.WaitAsync();
            try
            {
                var list = _cachedDeviceEqProfiles ?? new List<DeviceEqProfile>();
                if (!File.Exists(_deviceEqProfilesDbPath) && _cachedDeviceEqProfiles == null)
                {
                    list = new List<DeviceEqProfile>();
                }
                else if (_cachedDeviceEqProfiles == null)
                {
                    try
                    {
                        var jsonExisting = await Task.Run(() => File.ReadAllText(_deviceEqProfilesDbPath));
                        list = JsonSerializer.Deserialize<List<DeviceEqProfile>>(jsonExisting) ?? new List<DeviceEqProfile>();
                    }
                    catch
                    {
                        list = new List<DeviceEqProfile>();
                    }
                }

                int index = list.FindIndex(p => p.DeviceId.Equals(profile.DeviceId, StringComparison.OrdinalIgnoreCase));
                var toSave = profile.Clone();
                toSave.LastModified = DateTime.UtcNow;

                if (index >= 0)
                {
                    list[index] = toSave;
                }
                else
                {
                    list.Add(toSave);
                }

                _cachedDeviceEqProfiles = list;
                var json = JsonSerializer.Serialize(list, JsonOptions);
                await WriteJsonAtomicallyAsync(_deviceEqProfilesDbPath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Database] Error saving device EQ profile: {ex.Message}");
            }
            finally
            {
                _deviceProfilesLock.Release();
            }
        }
    }
}
