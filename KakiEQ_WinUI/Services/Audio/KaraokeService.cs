using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KakiEQ_WinUI.Helpers;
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

        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
        private static readonly Regex PercentWithJobRegex = new(@"^PROGRESS:([^:]+):(\d+)$", RegexOptions.Compiled);
        private static readonly Regex PercentLegacyRegex = new(@"PROGRESS:(\d+)", RegexOptions.Compiled);

        // --- PERSISTENT DAEMON PROCESS FIELDS ---
        private static Process? _daemonProcess;
        private static StreamWriter? _daemonWriter;
        private static readonly object DaemonLock = new();
        private static readonly SemaphoreSlim JobSerializationLock = new(1, 1);
        private static TaskCompletionSource<bool>? _daemonReadyTcs;
        private static TaskCompletionSource<string?>? _currentJobTcs;
        private static IProgress<int>? _currentJobProgress;
        private static string? _currentJobId;
        private static string? _resolvedPythonExecutable;

        public static string? LastErrorMessage { get; private set; }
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
                    ShutdownDaemonLocked(graceful: true);
                }
                _currentJobTcs?.TrySetCanceled();
            }
            catch { }
        }

        private static void ShutdownDaemonLocked(bool graceful)
        {
            if (_daemonProcess != null)
            {
                try
                {
                    if (!_daemonProcess.HasExited)
                    {
                        if (graceful)
                        {
                            try { _daemonWriter?.WriteLine("EXIT"); _daemonWriter?.Flush(); } catch { }
                            if (!_daemonProcess.WaitForExit(350))
                            {
                                _daemonProcess.Kill(entireProcessTree: true);
                            }
                        }
                        else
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
            _daemonReadyTcs = null;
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

        private static string ResolvePythonExecutable()
        {
            if (!string.IsNullOrEmpty(_resolvedPythonExecutable))
                return _resolvedPythonExecutable;

            var candidates = new List<string> { "python" };

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string winAppsPython = Path.Combine(localAppData, "Microsoft", "WindowsApps", "python.exe");
            if (File.Exists(winAppsPython)) candidates.Add(winAppsPython);

            try
            {
                string programsPyDir = Path.Combine(localAppData, "Programs", "Python");
                if (Directory.Exists(programsPyDir))
                {
                    foreach (string dir in Directory.GetDirectories(programsPyDir, "Python*").OrderByDescending(d => d))
                    {
                        string exe = Path.Combine(dir, "python.exe");
                        if (File.Exists(exe)) candidates.Add(exe);
                    }
                }
            }
            catch { }

            foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = candidate,
                        Arguments = "-c \"import torch, onnxruntime, julius, numpy\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using var testProc = Process.Start(psi);
                    if (testProc != null && testProc.WaitForExit(12000) && testProc.ExitCode == 0)
                    {
                        _resolvedPythonExecutable = candidate;
                        return candidate;
                    }
                }
                catch { }
            }

            return "python";
        }

        private static ProcessStartInfo BuildPythonStartInfo(string pythonExe, string arguments, bool redirectInput)
        {
            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = redirectInput,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom
            };
            if (redirectInput)
            {
                psi.StandardInputEncoding = Utf8NoBom;
            }
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PYTHONUTF8"] = "1";
            return psi;
        }

        // --- DAEMON LIFECYCLE ---
        private static async Task<bool> EnsureDaemonRunningAsync()
        {
            lock (DaemonLock)
            {
                if (_daemonProcess != null && !_daemonProcess.HasExited && _daemonReadyTcs?.Task.IsCompletedSuccessfully == true && _daemonReadyTcs.Task.Result)
                {
                    return true;
                }
                ShutdownDaemonLocked(graceful: false);
            }

            string scriptPath = GetScriptPath();
            if (!File.Exists(scriptPath))
            {
                LastErrorMessage = $"No se encontró el script de IA en {scriptPath}";
                Debug.WriteLine($"[KaraokeService] Daemon script not found at {scriptPath}");
                return false;
            }

            var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string pythonExe = await Task.Run(ResolvePythonExecutable);

            try
            {
                var psi = BuildPythonStartInfo(pythonExe, $"-u \"{scriptPath}\"", redirectInput: true);
                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };

                proc.OutputDataReceived += (s, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data)) return;

                    if (e.Data.Contains("DAEMON_READY"))
                    {
                        Debug.WriteLine("[KaraokeService] Persistent AI Daemon is WARM and READY!");
                        readyTcs.TrySetResult(true);
                        return;
                    }

                    var jobPctMatch = PercentWithJobRegex.Match(e.Data);
                    if (jobPctMatch.Success)
                    {
                        string msgJobId = jobPctMatch.Groups[1].Value;
                        if (msgJobId == _currentJobId && int.TryParse(jobPctMatch.Groups[2].Value, out int pct))
                        {
                            _currentJobProgress?.Report(Math.Clamp(pct, 1, 99));
                        }
                        return;
                    }

                    var legacyPctMatch = PercentLegacyRegex.Match(e.Data);
                    if (legacyPctMatch.Success && int.TryParse(legacyPctMatch.Groups[1].Value, out int legacyPct))
                    {
                        _currentJobProgress?.Report(Math.Clamp(legacyPct, 1, 99));
                        return;
                    }

                    if (e.Data.StartsWith("SUCCESS\t"))
                    {
                        string[] parts = e.Data.Substring(8).Split('\t');
                        if (parts.Length >= 2)
                        {
                            string msgJobId = parts[0].Trim();
                            string outPath = parts[1].Trim();
                            if (msgJobId == _currentJobId)
                            {
                                _currentJobProgress?.Report(100);
                                _currentJobTcs?.TrySetResult(outPath);
                            }
                        }
                        else
                        {
                            string outPath = parts[0].Trim();
                            _currentJobProgress?.Report(100);
                            _currentJobTcs?.TrySetResult(outPath);
                        }
                        return;
                    }

                    if (e.Data.StartsWith("ERROR\t"))
                    {
                        string[] parts = e.Data.Substring(6).Split('\t', 2);
                        if (parts.Length == 2 && parts[0].Trim() == _currentJobId)
                        {
                            LastErrorMessage = parts[1].Trim();
                            Debug.WriteLine($"[KaraokeDaemon Error] {LastErrorMessage}");
                            _currentJobTcs?.TrySetResult(null);
                        }
                        else
                        {
                            LastErrorMessage = parts[0].Trim();
                            Debug.WriteLine($"[KaraokeDaemon Error] {e.Data}");
                            readyTcs.TrySetResult(false);
                            _currentJobTcs?.TrySetResult(null);
                        }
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

                proc.Exited += (s, e) =>
                {
                    readyTcs.TrySetResult(false);
                    _currentJobTcs?.TrySetResult(null);
                    lock (DaemonLock)
                    {
                        if (ReferenceEquals(_daemonProcess, proc))
                        {
                            _daemonWriter = null;
                            _daemonProcess = null;
                            _daemonReadyTcs = null;
                        }
                    }
                };

                proc.Start();
                try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                lock (DaemonLock)
                {
                    _daemonReadyTcs = readyTcs;
                    _daemonProcess = proc;
                    _daemonWriter = proc.StandardInput;
                }

                // Wait up to 60s on first warmup (handles cold import + optional 28MB ONNX download)
                var completedTask = await Task.WhenAny(readyTcs.Task, Task.Delay(60000));
                bool isReady = completedTask == readyTcs.Task && readyTcs.Task.Result;
                if (!isReady)
                {
                    lock (DaemonLock)
                    {
                        ShutdownDaemonLocked(graceful: false);
                    }
                }
                return isReady;
            }
            catch (Exception ex)
            {
                LastErrorMessage = ex.Message;
                Debug.WriteLine($"[KaraokeService] Daemon start failed: {ex.Message}");
                lock (DaemonLock)
                {
                    ShutdownDaemonLocked(graceful: false);
                }
                return false;
            }
        }

        // Single execution fallback if daemon is unavailable
        private static async Task<string?> SeparateTrackFallbackAsync(
            string inputAudioPath,
            string targetKinstPath,
            IProgress<int>? progress,
            CancellationToken ct)
        {
            string scriptPath = GetScriptPath();
            string pythonExe = ResolvePythonExecutable();

            return await Task.Run(() =>
            {
                Process? proc = null;
                try
                {
                    var psi = BuildPythonStartInfo(pythonExe, $"\"{scriptPath}\" \"{inputAudioPath}\" \"{targetKinstPath}\"", redirectInput: false);
                    proc = new Process { StartInfo = psi };

                    proc.OutputDataReceived += (s, e) =>
                    {
                        if (string.IsNullOrEmpty(e.Data)) return;
                        var m = PercentLegacyRegex.Match(e.Data);
                        if (m.Success && int.TryParse(m.Groups[1].Value, out int pct))
                        {
                            progress?.Report(Math.Clamp(pct, 1, 99));
                        }
                        else if (e.Data.StartsWith("ERROR\t"))
                        {
                            LastErrorMessage = e.Data.Substring(6).Trim();
                            Debug.WriteLine($"[KaraokeFallback Error] {LastErrorMessage}");
                        }
                    };

                    proc.ErrorDataReceived += (s, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data))
                        {
                            Debug.WriteLine($"[KaraokeFallback Stderr] {e.Data}");
                        }
                    };

                    proc.Start();
                    try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    while (!proc.WaitForExit(350))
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
                catch (Exception ex)
                {
                    LastErrorMessage = ex.Message;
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
            LastErrorMessage = null;

            await JobSerializationLock.WaitAsync(cancellationToken);
            string? tempDecodedWav = null;
            try
            {
                string jobId = Guid.NewGuid().ToString("N");
                string daemonInputPath = track.FilePath;

                // Pre-decode ANY audio format (WAV/MP3/M4A/ALAC/OPUS/OGG/WMA/WV/APE/WEBM/MKA/FLAC)
                // into a clean 44.1 kHz 16-bit Stereo PCM WAV at a pure ASCII path via BASS+Plugins/MF/FFmpeg.
                statusCallback?.Invoke("Preparando audio para IA...");
                progress?.Report(2);

                string candidateTempWav = Path.Combine(Path.GetTempPath(), $"KakiEQ_Karaoke_{jobId}.wav");
                bool preDecoded = await Task.Run(
                    () => AudioFormatHelper.DecodeToKaraokeStereoWav(track.FilePath, candidateTempWav, cancellationToken),
                    cancellationToken);

                if (preDecoded && File.Exists(candidateTempWav))
                {
                    tempDecodedWav = candidateTempWav;
                    daemonInputPath = candidateTempWav;
                }

                statusCallback?.Invoke("Aislando instrumental con IA ultrarrápida (DirectML GPU)...");
                bool daemonReady = await EnsureDaemonRunningAsync();

                string? resultPath = null;
                bool daemonFailedBeforeError = false;
                if (daemonReady && _daemonWriter != null)
                {
                    var jobTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (DaemonLock)
                    {
                        _currentJobId = jobId;
                        _currentJobProgress = progress;
                        _currentJobTcs = jobTcs;
                        _daemonWriter.WriteLine($"PROCESS\t{jobId}\t{daemonInputPath}\t{targetKinstPath}");
                        _daemonWriter.Flush();
                    }

                    using (cancellationToken.Register(() =>
                    {
                        jobTcs.TrySetCanceled();
                        // Immediately stop abandoned GPU separation so next track does not wait behind stale work
                        lock (DaemonLock)
                        {
                            if (_currentJobId == jobId)
                            {
                                ShutdownDaemonLocked(graceful: false);
                            }
                        }
                    }))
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
                                if (_currentJobId == jobId)
                                {
                                    _currentJobId = null;
                                    _currentJobProgress = null;
                                    if (ReferenceEquals(_currentJobTcs, jobTcs))
                                    {
                                        _currentJobTcs = null;
                                    }
                                }
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(resultPath) && string.IsNullOrEmpty(LastErrorMessage))
                    {
                        daemonFailedBeforeError = true;
                    }
                }
                else
                {
                    daemonFailedBeforeError = true;
                }

                // Fallback to one-shot Python process only if daemon itself failed to start or crashed unexpectedly
                if (daemonFailedBeforeError && (string.IsNullOrEmpty(resultPath) || !File.Exists(resultPath)))
                {
                    resultPath = await SeparateTrackFallbackAsync(daemonInputPath, targetKinstPath, progress, cancellationToken);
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
                if (!string.IsNullOrEmpty(tempDecodedWav))
                {
                    try { if (File.Exists(tempDecodedWav)) File.Delete(tempDecodedWav); } catch { }
                }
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
            // thousands of heavy Python/Demucs background runs after startup.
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
