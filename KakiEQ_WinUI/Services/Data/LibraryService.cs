using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KakiEQ_WinUI.Models;

namespace KakiEQ_WinUI.Services.Data
{
    public class LibraryService
    {
        private readonly DatabaseService _dbService;
        private readonly string? _customCoversFolder;

        public LibraryService(DatabaseService dbService, string? customCoversFolder = null)
        {
            _dbService = dbService;
            _customCoversFolder = customCoversFolder;
        }

        public async Task<int> ScanFolderAsync(string folderPath, IProgress<(int current, int total, string file)>? progress = null)
        {
            var (count, _) = await ScanFolderWithStatusAsync(folderPath, progress);
            return count;
        }

        public async Task<(int totalCount, bool hasChanges)> ScanFolderWithStatusAsync(
            string folderPath,
            IProgress<(int current, int total, string file)>? progress = null)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return (0, false);

            var scannedFiles = await Task.Run(() =>
            {
                var result = new List<(FileInfo info, string ext)>(512);
                try
                {
                    var dirInfo = new DirectoryInfo(folderPath);
                    var enumOpts = new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
                    };

                    foreach (var fi in dirInfo.EnumerateFiles("*", enumOpts))
                    {
                        string ext = fi.Extension;
                        if (!string.IsNullOrEmpty(ext) && Helpers.AudioFormatHelper.IsLibraryAudioFile(fi.Name))
                        {
                            result.Add((fi, ext));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Error enumerating music files: " + ex.Message);
                }
                return result;
            });

            int total = scannedFiles.Count;
            if (total == 0)
            {
                var prevEmptyCheck = await _dbService.GetAllTracksAsync();
                if (prevEmptyCheck.Count > 0)
                {
                    await _dbService.InsertTracksAsync(Array.Empty<Track>());
                    return (0, true);
                }
                return (0, false);
            }

            var cacheFolder = !string.IsNullOrWhiteSpace(_customCoversFolder)
                ? _customCoversFolder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KakiEQ", "Covers");
            Directory.CreateDirectory(cacheFolder);

            var existingTracks = await _dbService.GetAllTracksAsync();
            var existingMap = new Dictionary<string, Track>(existingTracks.Count, StringComparer.OrdinalIgnoreCase);
            int maxExistingId = 0;
            foreach (var t in existingTracks)
            {
                if (t.Id > maxExistingId) maxExistingId = t.Id;
                if (!string.IsNullOrEmpty(t.FilePath) && !existingMap.ContainsKey(t.FilePath))
                {
                    existingMap[t.FilePath] = t;
                }
            }

            // Assign deterministic unique Track IDs ahead of parallel scan
            int nextAvailableId = maxExistingId + 1;
            var usedTrackIds = new HashSet<int>();
            var workItems = new (FileInfo info, string ext, int stableId, Track? existing)[total];

            for (int i = 0; i < total; i++)
            {
                var (fi, ext) = scannedFiles[i];
                string fullPath = fi.FullName;
                existingMap.TryGetValue(fullPath, out var existing);

                int stableTrackId;
                if (existing != null && existing.Id > 0 && usedTrackIds.Add(existing.Id))
                {
                    stableTrackId = existing.Id;
                }
                else
                {
                    while (!usedTrackIds.Add(nextAvailableId))
                    {
                        nextAvailableId++;
                    }
                    stableTrackId = nextAvailableId++;
                }

                workItems[i] = (fi, ext, stableTrackId, existing);
            }

            // Pre-index cover cache folder in memory once (avoids thousands of File.Exists calls)
            var knownCoverFiles = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var coverFile in Directory.EnumerateFiles(cacheFolder))
                {
                    knownCoverFiles.TryAdd(Path.GetFileName(coverFile), 0);
                }
            }
            catch { }

            var coverWriteLocks = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var folderExternalCoverCache = new ConcurrentDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var results = new Track[total];

            int parsedOrUpdatedCount = 0;
            int processedCount = 0;
            long lastReportTicks = 0;
            long reportIntervalTicks = Stopwatch.Frequency / 14; // max ~14 UI progress ticks/sec
            int maxParallelism = Math.Clamp(Environment.ProcessorCount, 4, 8);

            await Task.Run(() =>
            {
                Parallel.For(
                    0,
                    total,
                    new ParallelOptions { MaxDegreeOfParallelism = maxParallelism },
                    () => MD5.Create(),
                    (idx, state, md5) =>
                    {
                        var (fi, extDot, stableTrackId, existing) = workItems[idx];
                        string file = fi.FullName;
                        long fileLen = fi.Length;
                        long lastWriteTicks = fi.LastWriteTimeUtc.Ticks;

                        // Fast incremental delta hit: file size + timestamp untouched -> skip TagLib completely
                        if (existing != null &&
                            existing.FileSize > 0 &&
                            existing.FileSize == fileLen &&
                            existing.LastWriteTimeUtcTicks == lastWriteTicks)
                        {
                            bool coverStillOk = string.IsNullOrEmpty(existing.CoverImagePath);
                            if (!coverStillOk)
                            {
                                string covFileName = Path.GetFileName(existing.CoverImagePath!);
                                coverStillOk = knownCoverFiles.ContainsKey(covFileName) || File.Exists(existing.CoverImagePath);
                            }

                            if (coverStillOk)
                            {
                                results[idx] = existing;
                                Interlocked.Increment(ref processedCount);
                                return md5;
                            }
                        }

                        Interlocked.Increment(ref parsedOrUpdatedCount);
                        int curDone = Interlocked.Increment(ref processedCount);
                        if (progress != null)
                        {
                            long nowTicks = Stopwatch.GetTimestamp();
                            long prevTicks = Volatile.Read(ref lastReportTicks);
                            if (nowTicks - prevTicks >= reportIntervalTicks &&
                                Interlocked.CompareExchange(ref lastReportTicks, nowTicks, prevTicks) == prevTicks)
                            {
                                progress.Report((curDone, total, fi.Name));
                            }
                        }

                        try
                        {
                            using var tfile = TagLib.File.Create(file);
                            string albumName = string.IsNullOrWhiteSpace(tfile.Tag.Album) ? "Unknown Album" : tfile.Tag.Album.Trim();
                            string trackArtist = Helpers.ArtistHelper.GetArtistsFromTag(tfile.Tag);
                            string albumArtist = Helpers.ArtistHelper.GetAlbumArtistsFromFile(tfile);

                            string artistNameForCover = !string.IsNullOrWhiteSpace(albumArtist)
                                ? albumArtist
                                : trackArtist;

                            // Unique case-sensitive hash based on artist and album to avoid cover collision
                            string safeKey = $"{artistNameForCover.Trim()}_{albumName}";
                            byte[] hashBytes = md5.ComputeHash(Encoding.UTF8.GetBytes(safeKey));
                            string hashFileName = Convert.ToHexString(hashBytes).ToLowerInvariant();
                            string jpgName = $"{hashFileName}.jpg";
                            string coverPath = Path.Combine(cacheFolder, jpgName);
                            bool hasCover = knownCoverFiles.ContainsKey(jpgName);

                            if (!hasCover && tfile.Tag.Pictures.Length > 0)
                            {
                                var covLock = coverWriteLocks.GetOrAdd(jpgName, static _ => new object());
                                lock (covLock)
                                {
                                    if (!knownCoverFiles.ContainsKey(jpgName))
                                    {
                                        try
                                        {
                                            var pic = tfile.Tag.Pictures[0];
                                            byte[] dispBytes = Helpers.ImageHelper.EnsureDisplayableBytes(pic.Data.Data);
                                            if (dispBytes != null && dispBytes.Length > 0)
                                            {
                                                File.WriteAllBytes(coverPath, dispBytes);
                                                knownCoverFiles.TryAdd(jpgName, 0);
                                                hasCover = true;
                                            }
                                        }
                                        catch { }
                                    }
                                    else
                                    {
                                        hasCover = true;
                                    }
                                }
                            }

                            string? resolvedCoverPath = hasCover ? coverPath : null;
                            if (resolvedCoverPath == null)
                            {
                                string dir = fi.DirectoryName ?? string.Empty;
                                resolvedCoverPath = folderExternalCoverCache.GetOrAdd(dir, _ => Helpers.ImageHelper.FindCoverInDirectory(file));
                            }

                            int playCount = existing?.PlayCount ?? 0;
                            DateTime? lastPlayed = existing?.LastPlayed;
                            DateTime dateAdded = existing?.DateAdded ?? DateTime.Now;
                            string? cachedFormat = existing?.AudioFormat;
                            int cachedBits = existing?.BitsPerSample ?? 0;
                            int cachedBitrate = existing?.Bitrate ?? 0;
                            double? cachedBaseDb = existing?.BaseDecibels;
                            double cachedBpm = existing?.Bpm ?? 0;
                            string cachedCamelotKey = existing?.CamelotKey ?? string.Empty;
                            string? cachedReleaseType = existing?.RawReleaseType;

                            var (tagBpm, tagCamelot) = Helpers.HarmonicAnalysisHelper.ExtractHarmonicMetadataFromTag(tfile);
                            double finalBpm = tagBpm > 0 ? tagBpm : cachedBpm;
                            string finalCamelot = !string.IsNullOrEmpty(tagCamelot) ? tagCamelot : cachedCamelotKey;
                            bool hasUnembedded = (finalBpm > 0 && tagBpm <= 0) || (!string.IsNullOrEmpty(finalCamelot) && string.IsNullOrEmpty(tagCamelot));

                            string tagReleaseType = Helpers.ReleaseTypeHelper.GetReleaseTypeFromTag(tfile);
                            string? hintedReleaseType = null;
                            if (string.IsNullOrEmpty(tagReleaseType) && string.IsNullOrEmpty(cachedReleaseType))
                            {
                                string detectedHint = Helpers.ReleaseTypeHelper.DetectReleaseType(albumName, 0, null);
                                if (detectedHint == Helpers.ReleaseTypeHelper.TypeEp || detectedHint == Helpers.ReleaseTypeHelper.TypeSingle)
                                {
                                    hintedReleaseType = detectedHint;
                                }
                            }
                            string finalReleaseType = !string.IsNullOrEmpty(tagReleaseType)
                                ? tagReleaseType
                                : (!string.IsNullOrEmpty(cachedReleaseType)
                                    ? cachedReleaseType
                                    : (hintedReleaseType ?? string.Empty));

                            string ext = string.IsNullOrEmpty(cachedFormat)
                                ? extDot.TrimStart('.').ToUpperInvariant()
                                : cachedFormat;

                            TimeSpan tagDuration = tfile.Properties.Duration;
                            int bitrate = cachedBitrate > 0 ? cachedBitrate : tfile.Properties.AudioBitrate;
                            int bits = cachedBits > 0 ? cachedBits : tfile.Properties.BitsPerSample;

                            if (tagDuration <= TimeSpan.Zero || bitrate <= 0 || bits <= 0)
                            {
                                if (Helpers.AudioFormatHelper.TryReadAudioPropertiesFromBass(file, out var bassDur, out int bassBr, out int bassBits, out _))
                                {
                                    if (tagDuration <= TimeSpan.Zero && bassDur > TimeSpan.Zero) tagDuration = bassDur;
                                    if (bitrate <= 0 && bassBr > 0) bitrate = bassBr;
                                    if (bits <= 0 && bassBits > 0) bits = bassBits;
                                }
                            }

                            if (bitrate <= 0 && tagDuration.TotalSeconds > 0)
                            {
                                bitrate = (int)Math.Round((fileLen * 8.0) / (tagDuration.TotalSeconds * 1000.0));
                            }

                            if (bits <= 0) bits = 16;

                            double? baseDb = cachedBaseDb;
                            if (!baseDb.HasValue)
                            {
                                if (!double.IsNaN(tfile.Tag.ReplayGainTrackGain))
                                    baseDb = tfile.Tag.ReplayGainTrackGain;
                                else if (!double.IsNaN(tfile.Tag.ReplayGainAlbumGain))
                                    baseDb = tfile.Tag.ReplayGainAlbumGain;
                                else if (!double.IsNaN(tfile.Tag.ReplayGainTrackPeak) && tfile.Tag.ReplayGainTrackPeak > 0)
                                    baseDb = 20.0 * Math.Log10(tfile.Tag.ReplayGainTrackPeak);
                                else
                                    baseDb = 0.0;
                            }

                            results[idx] = new Track
                            {
                                Id = stableTrackId,
                                FilePath = file,
                                Title = string.IsNullOrWhiteSpace(tfile.Tag.Title) ? Path.GetFileNameWithoutExtension(file) : tfile.Tag.Title,
                                Artist = trackArtist,
                                AlbumArtist = albumArtist,
                                Album = albumName,
                                Genre = string.IsNullOrWhiteSpace(tfile.Tag.FirstGenre) ? "Unknown Genre" : tfile.Tag.FirstGenre,
                                Duration = tagDuration,
                                TrackNumber = (int)tfile.Tag.Track,
                                Disc = Helpers.DiscMetadataHelper.GetDiscFromTag(tfile),
                                Year = (int)tfile.Tag.Year,
                                DateAdded = dateAdded,
                                CoverImagePath = resolvedCoverPath,
                                PlayCount = playCount,
                                LastPlayed = lastPlayed,
                                AudioFormat = ext,
                                BitsPerSample = bits,
                                Bitrate = bitrate,
                                BaseDecibels = baseDb,
                                FileSize = fileLen,
                                LastWriteTimeUtcTicks = lastWriteTicks,
                                Bpm = finalBpm,
                                CamelotKey = finalCamelot,
                                ReleaseType = finalReleaseType,
                                HasUnembeddedMetadata = hasUnembedded
                            };
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[LibraryService] Metadata parse failed for '{fi.Name}': {ex.Message}");
                            Helpers.AudioFormatHelper.TryReadAudioPropertiesFromBass(file, out var bassDur, out int bassBr, out int bassBits, out _);
                            string dir = fi.DirectoryName ?? string.Empty;
                            string? fallbackCover = existing?.CoverImagePath;
                            if (string.IsNullOrEmpty(fallbackCover))
                            {
                                fallbackCover = folderExternalCoverCache.GetOrAdd(dir, _ => Helpers.ImageHelper.FindCoverInDirectory(file));
                            }
                            string fallbackExt = !string.IsNullOrEmpty(existing?.AudioFormat)
                                ? existing.AudioFormat
                                : extDot.TrimStart('.').ToUpperInvariant();

                            results[idx] = new Track
                            {
                                Id = stableTrackId,
                                FilePath = file,
                                Title = Path.GetFileNameWithoutExtension(file),
                                Artist = "Unknown Artist",
                                Album = "Unknown Album",
                                Genre = "Unknown Genre",
                                ReleaseType = Helpers.ReleaseTypeHelper.TypeAlbum,
                                Duration = bassDur,
                                DateAdded = existing?.DateAdded ?? DateTime.Now,
                                CoverImagePath = fallbackCover,
                                PlayCount = existing?.PlayCount ?? 0,
                                LastPlayed = existing?.LastPlayed,
                                AudioFormat = fallbackExt,
                                BitsPerSample = bassBits > 0 ? bassBits : 16,
                                Bitrate = bassBr > 0 ? bassBr : 0,
                                BaseDecibels = existing?.BaseDecibels ?? 0.0,
                                Bpm = existing?.Bpm ?? 0,
                                CamelotKey = existing?.CamelotKey ?? string.Empty,
                                FileSize = fileLen,
                                LastWriteTimeUtcTicks = lastWriteTicks
                            };
                        }

                        return md5;
                    },
                    md5 => md5.Dispose());
            });

            bool countChanged = results.Length != existingTracks.Count;
            bool hasChanges = parsedOrUpdatedCount > 0 || countChanged;

            if (hasChanges)
            {
                if (parsedOrUpdatedCount > 0)
                {
                    progress?.Report((total, total, "Guardando biblioteca..."));
                }
                await _dbService.InsertTracksAsync(results);
            }

            return (results.Length, hasChanges);
        }
    }
}

