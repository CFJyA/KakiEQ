using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KakiEQ_WinUI.Models;

namespace KakiEQ_WinUI.Services.Audio
{
    public static class KaraokeService
    {
        private static readonly string CacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KakiEQ",
            "KaraokeCache");

        private static readonly ConcurrentDictionary<string, bool> CachedKeys = new();
        private static readonly ConcurrentQueue<Track> HighPriorityQueue = new();
        private static readonly ConcurrentQueue<Track> LibraryQueue = new();
        private static readonly HashSet<string> EnqueuedKeys = new();
        private static readonly object PreloadLock = new();
        private static bool _isPreloaderRunning = false;

        // --- PERSISTENT DAEMON PROCESS FIELDS ---
        private static Process? _daemonProcess;
        private static StreamWriter? _daemonWriter;
        private static readonly object DaemonLock = new();
        private static readonly SemaphoreSlim JobSerializationLock = new(1, 1);
        private static TaskCompletionSource<bool>? _daemonReadyTcs;
        private static TaskCompletionSource<string?>? _currentJobTcs;
        private static IProgress<int>? _currentJobProgress;
        private static string? _currentJobTargetFile;

        public static event EventHandler<Track>? TrackKaraokeReady;

        static KaraokeService()
        {
            Initialize();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
        }

        public static void Shutdown()
        {
            try
            {
                lock (DaemonLock)
                {
                    if (_daemonProcess != null)
                    {
                        try
                        {
                            if (!_daemonProcess.HasExited)
                            {
                                try { _daemonWriter?.WriteLine("EXIT"); _daemonWriter?.Flush(); } catch { }
                                if (!_daemonProcess.WaitForExit(350))
                                {
                                    _daemonProcess.Kill(entireProcessTree: true);
                                }
                            }
                        }
                        catch { }
                        finally
                        {
                            try { _daemonWriter?.Dispose(); } catch { }
                            try { _daemonProcess.Dispose(); } catch { }
                            _daemonWriter = null;
                            _daemonProcess = null;
                        }
                    }
                }
                _currentJobTcs?.TrySetCanceled();
            }
            catch { }
        }

        public static void Initialize()
        {
            try
            {
                if (!Directory.Exists(CacheDirectory))
                {
                    Directory.CreateDirectory(CacheDirectory);
                }

                var files = Directory.GetFiles(CacheDirectory, "*.kinst");
                foreach (var file in files)
                {
                    string key = Path.GetFileNameWithoutExtension(file);
                    if (!string.IsNullOrEmpty(key))
                    {
                        CachedKeys[key] = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KaraokeService] Init error: {ex.Message}");
            }
        }

        public static string GetTrackKey(Track track)
        {
            if (string.IsNullOrEmpty(track.FilePath)) return string.Empty;
            using var md5 = MD5.Create();
            byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(track.FilePath.ToLowerInvariant()));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static string? GetInstrumentalPath(Track? track)
        {
            if (track == null || string.IsNullOrEmpty(track.FilePath)) return null;
            string key = GetTrackKey(track);
            if (string.IsNullOrEmpty(key)) return null;

            string expectedPath = Path.Combine(CacheDirectory, $"{key}.kinst");
            if (CachedKeys.ContainsKey(key) || File.Exists(expectedPath))
            {
                CachedKeys[key] = true;
                return expectedPath;
            }
            return null;
        }

        public static bool IsTrackReady(Track? track)
        {
            return GetInstrumentalPath(track) != null;
        }

        public static void ClearCache()
        {
            try
            {
                CachedKeys.Clear();
                if (Directory.Exists(CacheDirectory))
                {
                    var files = Directory.GetFiles(CacheDirectory, "*.kinst");
                    foreach (var file in files)
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KaraokeService] ClearCache error: {ex.Message}");
            }
        }

        private static string GetScriptPath()
        {
            string appBase = AppContext.BaseDirectory;
            string localScript = Path.Combine(appBase, "Assets", "Scripts", "karaoke_daemon.py");
            if (File.Exists(localScript)) return localScript;

            string projectFallback = Path.GetFullPath(Path.Combine(appBase, "..", "..", "..", "..", "KakiEQ_WinUI", "Assets", "Scripts", "karaoke_daemon.py"));
            if (File.Exists(projectFallback)) return projectFallback;

            return localScript;
        }

        // --- DAEMON LIFECYCLE ---
        private static async Task<bool> EnsureDaemonRunningAsync()
        {
            lock (DaemonLock)
            {
                if (_daemonProcess != null && !_daemonProcess.HasExited)
                {
                    return true;
                }
            }

            string scriptPath = GetScriptPath();
            if (!File.Exists(scriptPath))
            {
                Debug.WriteLine($"[KaraokeService] Daemon script not found at {scriptPath}");
                return false;
            }

            _daemonReadyTcs = new TaskCompletionSource<bool>();

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = $"-u \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                var proc = new Process { StartInfo = psi };

                var percentRegex = new Regex(@"PROGRESS:(\d+)", RegexOptions.Compiled);

                proc.OutputDataReceived += (s, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data)) return;

                    if (e.Data.Contains("DAEMON_READY"))
                    {
                        Debug.WriteLine("[KaraokeService] Persistent AI Daemon is WARM and READY!");
                        _daemonReadyTcs?.TrySetResult(true);
                        return;
                    }

                    var match = percentRegex.Match(e.Data);
                    if (match.Success && int.TryParse(match.Groups[1].Value, out int pct))
                    {
                        _currentJobProgress?.Report(Math.Clamp(pct, 1, 99));
                        return;
                    }

                    if (e.Data.StartsWith("SUCCESS\t"))
                    {
                        string outPath = e.Data.Substring(8).Trim();
                        _currentJobProgress?.Report(100);
                        _currentJobTcs?.TrySetResult(outPath);
                        return;
                    }

                    if (e.Data.StartsWith("ERROR\t"))
                    {
                        Debug.WriteLine($"[KaraokeDaemon Error] {e.Data}");
                        _currentJobTcs?.TrySetResult(null);
                        return;
                    }
                };

                proc.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        Debug.WriteLine($"[KaraokeDaemon Stderr] {e.Data}");
                    }
                };

                proc.Start();
                try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                lock (DaemonLock)
                {
                    _daemonProcess = proc;
                    _daemonWriter = proc.StandardInput;
                }

                // Wait up to 15 seconds for daemon to warm up
                var completedTask = await Task.WhenAny(_daemonReadyTcs.Task, Task.Delay(15000));
                return completedTask == _daemonReadyTcs.Task && _daemonReadyTcs.Task.Result;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KaraokeService] Daemon start failed: {ex.Message}");
                return false;
            }
        }

        // Single execution fallback if daemon is unavailable
        private static async Task<string?> SeparateTrackFallbackAsync(
            Track track,
            string targetKinstPath,
            IProgress<int>? progress,
            CancellationToken ct)
        {
            string scriptPath = GetScriptPath();
            return await Task.Run(() =>
            {
                Process? proc = null;
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "python",
                        Arguments = $"\"{scriptPath}\" \"{track.FilePath}\" \"{targetKinstPath}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

                    proc = new Process { StartInfo = psi };
                    var percentRegex = new Regex(@"PROGRESS:(\d+)", RegexOptions.Compiled);

                    proc.OutputDataReceived += (s, e) =>
                    {
                        if (string.IsNullOrEmpty(e.Data)) return;
                        var m = percentRegex.Match(e.Data);
                        if (m.Success && int.TryParse(m.Groups[1].Value, out int pct))
                        {
                            progress?.Report(Math.Clamp(pct, 1, 99));
                        }
                    };

                    proc.Start();
                    try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    while (!proc.WaitForExit(500))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            try { proc.Kill(true); } catch { }
                            return null;
                        }
                    }

                    if (proc.ExitCode == 0 && File.Exists(targetKinstPath))
                    {
                        return targetKinstPath;
                    }
                    return null;
                }
                catch
                {
                    return null;
                }
                finally
                {
                    proc?.Dispose();
                }
            }, ct);
        }

        public static async Task<string?> SeparateTrackAsync(
            Track track,
            IProgress<int>? progress = null,
            Action<string>? statusCallback = null,
            CancellationToken cancellationToken = default)
        {
            if (track == null || string.IsNullOrEmpty(track.FilePath) || !File.Exists(track.FilePath))
            {
                return null;
            }

            string? existing = GetInstrumentalPath(track);
            if (!string.IsNullOrEmpty(existing))
            {
                progress?.Report(100);
                return existing;
            }

            string key = GetTrackKey(track);
            string targetKinstPath = Path.Combine(CacheDirectory, $"{key}.kinst");
            statusCallback?.Invoke("Aislando instrumental con IA ultrarrápida (DirectML GPU)...");

            await JobSerializationLock.WaitAsync(cancellationToken);
            try
            {
                bool daemonReady = await EnsureDaemonRunningAsync();

                string? resultPath = null;
                if (daemonReady && _daemonWriter != null)
                {
                    var jobTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (DaemonLock)
                    {
                        _currentJobProgress = progress;
                        _currentJobTcs = jobTcs;
                        _currentJobTargetFile = targetKinstPath;
                        _daemonWriter.WriteLine($"PROCESS\t{track.FilePath}\t{targetKinstPath}");
                    }

                    using (cancellationToken.Register(() => jobTcs.TrySetCanceled()))
                    {
                        try
                        {
                            resultPath = await jobTcs.Task;
                        }
                        catch (OperationCanceledException)
                        {
                            return null;
                        }
                        finally
                        {
                            lock (DaemonLock)
                            {
                                _currentJobProgress = null;
                                if (ReferenceEquals(_currentJobTcs, jobTcs))
                                {
                                    _currentJobTcs = null;
                                }
                                _currentJobTargetFile = null;
                            }
                        }
                    }
                }

                // Fallback if daemon timed out or failed
                if (string.IsNullOrEmpty(resultPath) || !File.Exists(resultPath))
                {
                    resultPath = await SeparateTrackFallbackAsync(track, targetKinstPath, progress, cancellationToken);
                }

                if (!string.IsNullOrEmpty(resultPath) && File.Exists(resultPath))
                {
                    CachedKeys[key] = true;
                    progress?.Report(100);
                    TrackKaraokeReady?.Invoke(null, track);
                    return resultPath;
                }

                return null;
            }
            finally
            {
                JobSerializationLock.Release();
            }
        }

        // --- PROACTIVE PRE-PROCESSING ENGINE ---
        public static void PrioritizeTrack(Track? track)
        {
            if (track == null || string.IsNullOrEmpty(track.FilePath) || IsTrackReady(track))
                return;

            string key = GetTrackKey(track);
            lock (PreloadLock)
            {
                HighPriorityQueue.Enqueue(track);
                EnqueuedKeys.Add(key);

                if (!_isPreloaderRunning)
                {
                    _isPreloaderRunning = true;
                    _ = Task.Run(ProcessPreloadQueueAsync);
                }
            }
        }

        public static void EnqueueTracksForPreload(IEnumerable<Track>? tracks)
        {
            // Keep AI stem separation strictly on-demand so large libraries never trigger
            // ribuan/thousands of heavy Python/Demucs background runs after startup.
            _ = tracks;
        }

        private static async Task ProcessPreloadQueueAsync()
        {
            while (true)
            {
                Track? nextTrack = null;
                lock (PreloadLock)
                {
                    if (HighPriorityQueue.TryDequeue(out nextTrack))
                    {
                    }
                    else if (LibraryQueue.TryDequeue(out nextTrack))
                    {
                    }
                    else
                    {
                        _isPreloaderRunning = false;
                        return;
                    }
                }

                if (nextTrack != null)
                {
                    try
                    {
                        if (!IsTrackReady(nextTrack))
                        {
                            await SeparateTrackAsync(nextTrack);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[KaraokePreloader] Error: {ex.Message}");
                    }
                }

                // Short sleep between tracks to keep system responsive
                await Task.Delay(300);
            }
        }
    }
}
