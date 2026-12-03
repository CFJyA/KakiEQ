using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using ManagedBass;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace KakiEQ_WinUI.Helpers
{
    public static class AudioFormatHelper
    {
        private static readonly string DecodeCacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KakiEQ",
            "DecodeCache");

        private static readonly object _pluginLock = new();
        private static readonly object _decodeInitLock = new();
        private static bool _pluginsLoaded = false;
        private static readonly List<int> _loadedPluginHandles = new();
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _cacheLocks = new(StringComparer.OrdinalIgnoreCase);
        private static int _cachePruneTriggered = 0;

        public static readonly HashSet<string> LibraryAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".mp2", ".mp1",
            ".flac", ".wav", ".aiff", ".aif", ".aifc",
            ".m4a", ".m4b", ".aac", ".alac",
            ".ogg", ".oga", ".opus", ".spx",
            ".wma", ".asf",
            ".wv", ".ape", ".mac", ".mpc", ".mp+", ".mpp", ".tta", ".ofr", ".ofs",
            ".ac3", ".eac3", ".dts", ".dsf", ".dff",
            ".mka", ".webm", ".caf", ".au", ".snd", ".amr", ".awb",
            ".mid", ".midi"
        };

        public static readonly HashSet<string> OpenFileAudioExtensions = new(LibraryAudioExtensions, StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".m4p", ".3gp", ".3g2", ".mkv", ".mov", ".avi",
            ".mod", ".xm", ".it", ".s3m", ".mtm", ".mo3", ".umx",
            ".ra", ".rm", ".voc"
        };

        public static readonly HashSet<string> LosslessFormats = new(StringComparer.OrdinalIgnoreCase)
        {
            "FLAC", "WAV", "ALAC", "AIFF", "AIF", "AIFC", "APE", "MAC", "WV", "TTA", "OFR", "OFS", "DSF", "DFF", "CAF", "PCM"
        };

        public static bool IsLibraryAudioFile(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            string ext = Path.GetExtension(filePath);
            return !string.IsNullOrEmpty(ext) && LibraryAudioExtensions.Contains(ext);
        }

        public static bool IsSupportedAudioFile(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            string ext = Path.GetExtension(filePath);
            return !string.IsNullOrEmpty(ext) && OpenFileAudioExtensions.Contains(ext);
        }

        public static IEnumerable<string> GetPickerAudioExtensions() => OpenFileAudioExtensions.OrderBy(e => e, StringComparer.OrdinalIgnoreCase);

        public static bool IsLosslessFormat(string? formatOrExtension)
        {
            if (string.IsNullOrWhiteSpace(formatOrExtension)) return false;
            return LosslessFormats.Contains(formatOrExtension.Trim().TrimStart('.'));
        }

        public static string GetDisplayFormatName(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return "AUDIO";
            string ext = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant();
            return string.IsNullOrEmpty(ext) ? "AUDIO" : ext;
        }

        public static void EnsureBassPluginsLoaded()
        {
            if (Volatile.Read(ref _pluginsLoaded)) return;

            lock (_pluginLock)
            {
                if (_pluginsLoaded) return;

                try
                {
                    string? pluginDir = ResolveBassPluginsDirectory();
                    if (!string.IsNullOrEmpty(pluginDir) && Directory.Exists(pluginDir))
                    {
                        // Preload dependent native libraries before loading BASS plugin wrappers (e.g. OptimFROG.dll for bass_ofr.dll)
                        string optimFrog = Path.Combine(pluginDir, "OptimFROG.dll");
                        if (File.Exists(optimFrog))
                        {
                            NativeLibrary.TryLoad(optimFrog, out _);
                        }

                        var pluginFiles = Directory.GetFiles(pluginDir, "bass*.dll")
                            .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);

                        foreach (string dllPath in pluginFiles)
                        {
                            string fileName = Path.GetFileName(dllPath);
                            if (fileName.StartsWith("bassenc", StringComparison.OrdinalIgnoreCase) ||
                                fileName.Equals("bass.dll", StringComparison.OrdinalIgnoreCase) ||
                                fileName.Equals("bassmix.dll", StringComparison.OrdinalIgnoreCase) ||
                                fileName.Equals("basswasapi.dll", StringComparison.OrdinalIgnoreCase) ||
                                fileName.Equals("bass_fx.dll", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            int handle = Bass.PluginLoad(dllPath);
                            if (handle != 0)
                            {
                                _loadedPluginHandles.Add(handle);
                            }
                            else
                            {
                                Debug.WriteLine($"[AudioFormatHelper] Failed to load BASS plugin {fileName}: {Bass.LastError}");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[AudioFormatHelper] EnsureBassPluginsLoaded error: {ex.Message}");
                }
                finally
                {
                    _pluginsLoaded = true;
                }
            }
        }

        private static string? ResolveBassPluginsDirectory()
        {
            string appBase = AppContext.BaseDirectory;
            string local = Path.Combine(appBase, "BassPlugins");
            if (Directory.Exists(local)) return local;

            string fallback = Path.GetFullPath(Path.Combine(appBase, "..", "..", "..", "..", "KakiEQ_WinUI", "BassPlugins"));
            if (Directory.Exists(fallback)) return fallback;

            return null;
        }

        public static void EnsureBassInitializedForDecoding()
        {
            EnsureBassPluginsLoaded();
            if (Bass.CurrentDevice >= 0) return;

            lock (_decodeInitLock)
            {
                if (Bass.CurrentDevice < 0)
                {
                    Bass.Init(0, 44100, DeviceInitFlags.Default, IntPtr.Zero);
                }
            }
        }

        public static int CreateBassStream(string filePath, bool decodeOnly, bool preferFloat = true)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return 0;

            EnsureBassPluginsLoaded();
            if (decodeOnly)
            {
                EnsureBassInitializedForDecoding();
            }

            BassFlags primaryFlags = (preferFloat ? BassFlags.Float : BassFlags.Default)
                                   | (decodeOnly ? BassFlags.Decode : BassFlags.Default);
            BassFlags fallbackFlags = decodeOnly ? BassFlags.Decode : BassFlags.Default;

            int stream = Bass.CreateStream(filePath, 0, 0, primaryFlags);
            if (stream != 0) return stream;

            Errors lastErr = Bass.LastError;
            if (!decodeOnly && lastErr == Errors.Init)
            {
                // Preserve Errors.Init so BassAudioEngine can re-initialize the physical output device cleanly
                return 0;
            }

            if (preferFloat)
            {
                stream = Bass.CreateStream(filePath, 0, 0, fallbackFlags);
                if (stream != 0) return stream;

                lastErr = Bass.LastError;
                if (!decodeOnly && lastErr == Errors.Init)
                    return 0;
            }

            // Fallback decoding via Windows Media Foundation or FFmpeg for exotic/unsupported containers
            // (e.g., WebM, Matroska .mka, Apple CAF, AMR, 3GP, AU, non-standard headers)
            string? decodedWav = EnsureDecodedWavCachePath(filePath);
            if (!string.IsNullOrEmpty(decodedWav) && File.Exists(decodedWav))
            {
                stream = Bass.CreateStream(decodedWav, 0, 0, primaryFlags);
                if (stream == 0 && preferFloat)
                {
                    stream = Bass.CreateStream(decodedWav, 0, 0, fallbackFlags);
                }
            }

            return stream;
        }

        public static bool TryReadAudioPropertiesFromBass(
            string filePath,
            out TimeSpan duration,
            out int bitrate,
            out int bitsPerSample,
            out int sampleRate)
        {
            duration = TimeSpan.Zero;
            bitrate = 0;
            bitsPerSample = 0;
            sampleRate = 0;

            int stream = 0;
            try
            {
                stream = CreateBassStream(filePath, decodeOnly: true, preferFloat: true);
                if (stream == 0) return false;

                if (Bass.ChannelGetInfo(stream, out var info))
                {
                    sampleRate = info.Frequency;
                    bitsPerSample = info.OriginalResolution;
                }

                long totalBytes = Bass.ChannelGetLength(stream, PositionFlags.Bytes);
                if (totalBytes > 0)
                {
                    double seconds = Bass.ChannelBytes2Seconds(stream, totalBytes);
                    if (seconds > 0)
                    {
                        duration = TimeSpan.FromSeconds(seconds);
                        try
                        {
                            long fileLen = new FileInfo(filePath).Length;
                            if (fileLen > 0)
                            {
                                bitrate = (int)Math.Round((fileLen * 8.0) / (seconds * 1000.0));
                            }
                        }
                        catch { }
                    }
                }

                return duration > TimeSpan.Zero || sampleRate > 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (stream != 0)
                {
                    Bass.StreamFree(stream);
                }
            }
        }

        public static bool DecodeToKaraokeStereoWav(string inputPath, string outputWavPath, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
                return false;

            int stream = 0;
            string tempOut = outputWavPath + ".tmp";
            try
            {
                ct.ThrowIfCancellationRequested();

                stream = CreateBassStream(inputPath, decodeOnly: true, preferFloat: true);
                if (stream == 0)
                {
                    // Last-resort direct FFmpeg decode to 44.1 kHz stereo 16-bit WAV
                    return TryFfmpegDecodeToWav(inputPath, outputWavPath, targetSampleRate: 44100, targetChannels: 2, floatOutput: false, ct);
                }

                if (!Bass.ChannelGetInfo(stream, out var info))
                    return false;

                int srcRate = Math.Clamp(info.Frequency > 0 ? info.Frequency : 44100, 8000, 384000);
                int srcChannels = Math.Max(1, info.Channels);

                var bassStereoProvider = new BassDecodeStereoSampleProvider(stream, srcRate, srcChannels, ct);
                ISampleProvider finalProvider = srcRate == 44100
                    ? bassStereoProvider
                    : new WdlResamplingSampleProvider(bassStereoProvider, 44100);

                string? outDir = Path.GetDirectoryName(outputWavPath);
                if (!string.IsNullOrEmpty(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }

                WritePcm16StereoWav(tempOut, finalProvider, 44100, ct);

                if (File.Exists(tempOut) && new FileInfo(tempOut).Length > 44)
                {
                    File.Move(tempOut, outputWavPath, overwrite: true);
                    return true;
                }
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioFormatHelper] DecodeToKaraokeStereoWav error: {ex.Message}");
                return false;
            }
            finally
            {
                if (stream != 0)
                {
                    Bass.StreamFree(stream);
                }
                try
                {
                    if (File.Exists(tempOut)) File.Delete(tempOut);
                }
                catch { }
            }
        }

        private static void WritePcm16StereoWav(string wavPath, ISampleProvider stereo44kProvider, int sampleRate, CancellationToken ct)
        {
            const int channels = 2;
            const int bitsPerSample = 16;
            const int chunkSamples = 16384; // 8192 stereo frames

            float[] floatBuf = new float[chunkSamples];
            byte[] byteBuf = new byte[chunkSamples * sizeof(short)];
            long totalDataBytes = 0;

            using (var fs = new FileStream(wavPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: true))
            {
                // Placeholder 44-byte RIFF/WAVE header
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(0);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)channels);
                bw.Write(sampleRate);
                bw.Write(sampleRate * channels * (bitsPerSample / 8));
                bw.Write((short)(channels * (bitsPerSample / 8)));
                bw.Write((short)bitsPerSample);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(0);

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int read = stereo44kProvider.Read(floatBuf, 0, floatBuf.Length);
                    if (read <= 0) break;

                    int dst = 0;
                    for (int i = 0; i < read; i++)
                    {
                        float clamped = Math.Clamp(floatBuf[i], -1.0f, 1.0f);
                        short s = (short)MathF.Round(clamped * 32767.0f);
                        byteBuf[dst++] = (byte)(s & 0xFF);
                        byteBuf[dst++] = (byte)((s >> 8) & 0xFF);
                    }

                    fs.Write(byteBuf, 0, dst);
                    totalDataBytes += dst;
                }

                // Patch RIFF and data chunk sizes (cap to uint32 max if extraordinarily huge)
                uint dataChunkSize = (uint)Math.Min(totalDataBytes, uint.MaxValue - 44);
                uint riffSize = dataChunkSize + 36;
                fs.Position = 4;
                bw.Write(riffSize);
                fs.Position = 40;
                bw.Write(dataChunkSize);
            }
        }

        private sealed class BassDecodeStereoSampleProvider : ISampleProvider
        {
            private readonly int _stream;
            private readonly int _srcChannels;
            private readonly CancellationToken _ct;
            private float[] _rawBuf = Array.Empty<float>();

            public NAudio.Wave.WaveFormat WaveFormat { get; }

            public BassDecodeStereoSampleProvider(int stream, int sampleRate, int srcChannels, CancellationToken ct)
            {
                _stream = stream;
                _srcChannels = Math.Max(1, srcChannels);
                _ct = ct;
                WaveFormat = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
            }

            public int Read(float[] buffer, int offset, int count)
            {
                _ct.ThrowIfCancellationRequested();

                int targetFrames = count / 2;
                if (targetFrames <= 0) return 0;

                int rawSamplesNeeded = targetFrames * _srcChannels;
                if (_rawBuf.Length < rawSamplesNeeded)
                {
                    _rawBuf = new float[rawSamplesNeeded];
                }

                int bytesRead = Bass.ChannelGetData(_stream, _rawBuf, rawSamplesNeeded * sizeof(float));
                if (bytesRead <= 0) return 0;

                int rawSamplesGot = bytesRead / sizeof(float);
                int framesGot = rawSamplesGot / _srcChannels;
                if (framesGot <= 0) return 0;

                int outIdx = offset;
                if (_srcChannels == 1)
                {
                    for (int f = 0; f < framesGot; f++)
                    {
                        float s = _rawBuf[f];
                        buffer[outIdx++] = s;
                        buffer[outIdx++] = s;
                    }
                }
                else if (_srcChannels == 2)
                {
                    for (int f = 0; f < framesGot; f++)
                    {
                        int srcIdx = f * 2;
                        buffer[outIdx++] = _rawBuf[srcIdx];
                        buffer[outIdx++] = _rawBuf[srcIdx + 1];
                    }
                }
                else
                {
                    // Surround downmix (e.g. 5.1 / 7.1): preserve center vocals and surround ambience cleanly
                    for (int f = 0; f < framesGot; f++)
                    {
                        int b = f * _srcChannels;
                        float fl = _rawBuf[b];
                        float fr = _rawBuf[b + 1];
                        float c = _srcChannels >= 3 ? _rawBuf[b + 2] * 0.7071f : 0f;
                        // Skip LFE at index 3; mix rear/side surrounds softly
                        float sl = _srcChannels >= 5 ? _rawBuf[b + 4] * 0.5f : 0f;
                        float sr = _srcChannels >= 6 ? _rawBuf[b + 5] * 0.5f : sl;
                        if (_srcChannels >= 8)
                        {
                            sl += _rawBuf[b + 6] * 0.35f;
                            sr += _rawBuf[b + 7] * 0.35f;
                        }

                        float l = fl + c + sl;
                        float r = fr + c + sr;
                        float norm = _srcChannels >= 5 ? 0.72f : 0.85f;
                        buffer[outIdx++] = Math.Clamp(l * norm, -1.0f, 1.0f);
                        buffer[outIdx++] = Math.Clamp(r * norm, -1.0f, 1.0f);
                    }
                }

                return framesGot * 2;
            }
        }

        private static string? EnsureDecodedWavCachePath(string filePath)
        {
            try
            {
                var fi = new FileInfo(filePath);
                if (!fi.Exists) return null;

                Directory.CreateDirectory(DecodeCacheDirectory);
                TriggerDecodeCachePruneOnce();

                string sig = $"{filePath.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
                string key;
                using (var md5 = MD5.Create())
                {
                    key = Convert.ToHexString(md5.ComputeHash(Encoding.UTF8.GetBytes(sig))).ToLowerInvariant();
                }

                string cachedPath = Path.Combine(DecodeCacheDirectory, $"{key}.wav");
                if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length > 44)
                {
                    try { File.SetLastAccessTimeUtc(cachedPath, DateTime.UtcNow); } catch { }
                    return cachedPath;
                }

                var keyLock = _cacheLocks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
                keyLock.Wait();
                try
                {
                    if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length > 44)
                    {
                        return cachedPath;
                    }

                    string tempPath = cachedPath + ".tmp";
                    try
                    {
                        if (TryMediaFoundationDecodeToWav(filePath, tempPath))
                        {
                            File.Move(tempPath, cachedPath, overwrite: true);
                            return cachedPath;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[AudioFormatHelper] MediaFoundation fallback failed for '{Path.GetFileName(filePath)}': {ex.Message}");
                    }
                    finally
                    {
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    }

                    if (TryFfmpegDecodeToWav(filePath, cachedPath, targetSampleRate: 0, targetChannels: 0, floatOutput: true, CancellationToken.None))
                    {
                        return cachedPath;
                    }
                }
                finally
                {
                    keyLock.Release();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioFormatHelper] EnsureDecodedWavCachePath error: {ex.Message}");
            }

            return null;
        }

        private static bool TryMediaFoundationDecodeToWav(string inputPath, string outputWavPath)
        {
            using var reader = new MediaFoundationReader(inputPath);
            if (reader.TotalTime <= TimeSpan.Zero && reader.WaveFormat.SampleRate <= 0)
                return false;

            var sampleProvider = reader.ToSampleProvider();
            var waveProvider = new SampleToWaveProvider(sampleProvider);
            NAudio.Wave.WaveFileWriter.CreateWaveFile(outputWavPath, waveProvider);

            return File.Exists(outputWavPath) && new FileInfo(outputWavPath).Length > 44;
        }

        public static string? FindFfmpegExecutable()
        {
            string appDirFfmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(appDirFfmpeg)) return appDirFfmpeg;

            string[] commonPaths =
            {
                @"C:\ffmpeg\bin\ffmpeg.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links\ffmpeg.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"ffmpeg\bin\ffmpeg.exe")
            };

            foreach (string candidate in commonPaths)
            {
                if (File.Exists(candidate)) return candidate;
            }

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    try
                    {
                        string p = Path.Combine(dir, "ffmpeg.exe");
                        if (File.Exists(p)) return p;
                    }
                    catch { }
                }
            }

            return null;
        }

        private static bool TryFfmpegDecodeToWav(
            string inputPath,
            string outputWavPath,
            int targetSampleRate,
            int targetChannels,
            bool floatOutput,
            CancellationToken ct)
        {
            string? ffmpeg = FindFfmpegExecutable();
            if (string.IsNullOrEmpty(ffmpeg)) return false;

            string tempOut = outputWavPath + ".fftmp.wav";
            Process? proc = null;
            try
            {
                var args = new StringBuilder();
                args.Append($"-y -v error -i \"{inputPath}\" -vn ");
                if (targetChannels > 0) args.Append($"-ac {targetChannels} ");
                if (targetSampleRate > 0) args.Append($"-ar {targetSampleRate} ");
                args.Append(floatOutput ? "-c:a pcm_f32le " : "-c:a pcm_s16le ");
                args.Append($"\"{tempOut}\"");

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args.ToString(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };

                proc = Process.Start(psi);
                if (proc == null) return false;

                while (!proc.WaitForExit(200))
                {
                    if (ct.IsCancellationRequested)
                    {
                        try { proc.Kill(true); } catch { }
                        ct.ThrowIfCancellationRequested();
                    }
                }

                if (proc.ExitCode == 0 && File.Exists(tempOut) && new FileInfo(tempOut).Length > 44)
                {
                    string? outDir = Path.GetDirectoryName(outputWavPath);
                    if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
                    File.Move(tempOut, outputWavPath, overwrite: true);
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioFormatHelper] FFmpeg fallback failed: {ex.Message}");
            }
            finally
            {
                proc?.Dispose();
                try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
            }

            return false;
        }

        private static void TriggerDecodeCachePruneOnce()
        {
            if (Interlocked.Exchange(ref _cachePruneTriggered, 1) != 0) return;

            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(DecodeCacheDirectory)) return;

                    const long maxCacheBytes = 512L * 1024L * 1024L;
                    var files = new DirectoryInfo(DecodeCacheDirectory)
                        .GetFiles("*.wav")
                        .OrderByDescending(f => f.LastAccessTimeUtc)
                        .ToList();

                    long total = 0;
                    foreach (var fi in files)
                    {
                        total += fi.Length;
                        if (total > maxCacheBytes)
                        {
                            try { fi.Delete(); } catch { }
                        }
                    }

                    // Clean stale temporary files left over from interrupted runs
                    foreach (var tmp in new DirectoryInfo(DecodeCacheDirectory).GetFiles("*.tmp*"))
                    {
                        if ((DateTime.UtcNow - tmp.LastWriteTimeUtc).TotalMinutes > 10)
                        {
                            try { tmp.Delete(); } catch { }
                        }
                    }
                }
                catch { }
            });
        }
    }
}
