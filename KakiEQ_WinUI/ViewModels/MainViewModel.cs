using System;
using System.IO;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using KakiEQ_WinUI.Helpers;
using KakiEQ_WinUI.Models;
using KakiEQ_WinUI.Services.Audio;
using KakiEQ_WinUI.Services.Data;
using KakiEQ_WinUI.Services.SystemIntegration;

namespace KakiEQ_WinUI.ViewModels
{
    public class MainViewModel : INotifyPropertyChanged
    {
        private static MainViewModel? _instance;
        public static MainViewModel? Instance => _instance;

        private readonly DatabaseService _dbService;
        private readonly LibraryService _libService;
        private readonly SettingsService _settingsService;
        private readonly BassAudioEngine _audioEngine;
        private readonly SmtcService _smtcService;
        private readonly KronatlService _kronatlService;
        private readonly DispatcherQueueTimer _timer;
        private readonly DispatcherQueue _dispatcherQueue;
        private int _suppressSeekDepth;
        private int _playGeneration;
        public bool IsSuppressingSeek => Volatile.Read(ref _suppressSeekDepth) > 0;
        private readonly Queue<string> _recentAutomixHistory = new();
        private readonly HashSet<string> _recentAutomixSet = new(StringComparer.OrdinalIgnoreCase);

        public DatabaseService DbService => _dbService;
        public LibraryService LibService => _libService;
        public SettingsService SettingsService => _settingsService;
        public BassAudioEngine AudioEngine => _audioEngine;
        public SmtcService SmtcService => _smtcService;
        public KronatlService KronatlService => _kronatlService;

        // --- Current View & Navigation ---
        private object? _currentView;
        public object? CurrentView
        {
            get => _currentView;
            set { _currentView = value; OnPropertyChanged(); }
        }

        private bool _isLightTheme;
        public bool IsLightTheme
        {
            get => _isLightTheme;
            set
            {
                if (_isLightTheme != value)
                {
                    _isLightTheme = value;
                    OnPropertyChanged();
                    RefreshNavBrushes();
                }
            }
        }

        private static readonly SolidColorBrush NavInactiveBg = new(Windows.UI.Color.FromArgb(0, 0, 0, 0)); // Transparent
        private static readonly SolidColorBrush NavActiveBgLight = new(Windows.UI.Color.FromArgb(255, 237, 231, 246)); // #EDE7F6
        private static readonly SolidColorBrush NavActiveBgDark = new(Windows.UI.Color.FromArgb(255, 56, 30, 114));   // #381E72
        private static readonly SolidColorBrush NavActiveFgLight = new(Windows.UI.Color.FromArgb(255, 124, 77, 255));  // #7C4DFF
        private static readonly SolidColorBrush NavActiveFgDark = new(Windows.UI.Color.FromArgb(255, 208, 188, 255));  // #D0BCFF
        private static readonly SolidColorBrush NavInactiveFgLight = new(Windows.UI.Color.FromArgb(255, 85, 85, 85));  // #555555
        private static readonly SolidColorBrush NavInactiveFgDark = new(Windows.UI.Color.FromArgb(255, 180, 180, 180));// #B4B4B4

        private SolidColorBrush NavActiveBg => IsLightTheme ? NavActiveBgLight : NavActiveBgDark;
        private SolidColorBrush NavActiveFg => IsLightTheme ? NavActiveFgLight : NavActiveFgDark;
        private SolidColorBrush NavInactiveFg => IsLightTheme ? NavInactiveFgLight : NavInactiveFgDark;

        private string _currentSectionTitle = "Inicio";
        public string CurrentSectionTitle
        {
            get => _currentSectionTitle;
            set
            {
                _currentSectionTitle = value;
                OnPropertyChanged();
                RefreshNavBrushes();
            }
        }

        public void RefreshNavBrushes()
        {
            OnPropertyChanged(nameof(NavHomeBg));
            OnPropertyChanged(nameof(NavHomeFg));
            OnPropertyChanged(nameof(NavSongsBg));
            OnPropertyChanged(nameof(NavSongsFg));
            OnPropertyChanged(nameof(NavAlbumsBg));
            OnPropertyChanged(nameof(NavAlbumsFg));
            OnPropertyChanged(nameof(NavArtistsBg));
            OnPropertyChanged(nameof(NavArtistsFg));
            OnPropertyChanged(nameof(NavPlaylistsBg));
            OnPropertyChanged(nameof(NavPlaylistsFg));
            OnPropertyChanged(nameof(NavEqBg));
            OnPropertyChanged(nameof(NavEqFg));
            OnPropertyChanged(nameof(NavMultiOutputBg));
            OnPropertyChanged(nameof(NavMultiOutputFg));
            OnPropertyChanged(nameof(NavKronatlBg));
            OnPropertyChanged(nameof(NavKronatlFg));
        }

        public SolidColorBrush NavHomeBg => CurrentSectionTitle == "Inicio" ? NavActiveBg : NavInactiveBg;
        public SolidColorBrush NavHomeFg => CurrentSectionTitle == "Inicio" ? NavActiveFg : NavInactiveFg;

        public SolidColorBrush NavSongsBg => CurrentSectionTitle == "Canciones" ? NavActiveBg : NavInactiveBg;
        public SolidColorBrush NavSongsFg => CurrentSectionTitle == "Canciones" ? NavActiveFg : NavInactiveFg;

        public SolidColorBrush NavAlbumsBg => CurrentSectionTitle == "Álbumes" ? NavActiveBg : NavInactiveBg;
        public SolidColorBrush NavAlbumsFg => CurrentSectionTitle == "Álbumes" ? NavActiveFg : NavInactiveFg;

        public SolidColorBrush NavArtistsBg => CurrentSectionTitle == "Artistas" ? NavActiveBg : NavInactiveBg;
        public SolidColorBrush NavArtistsFg => CurrentSectionTitle == "Artistas" ? NavActiveFg : NavInactiveFg;

        public SolidColorBrush NavPlaylistsBg => CurrentSectionTitle == "Playlists" ? NavActiveBg : NavInactiveBg;
        public SolidColorBrush NavPlaylistsFg => CurrentSectionTitle == "Playlists" ? NavActiveFg : NavInactiveFg;

        public SolidColorBrush NavEqBg => CurrentSectionTitle == "Ecualizador" ? NavActiveBg : NavInactiveBg;
        public SolidColorBrush NavEqFg => CurrentSectionTitle == "Ecualizador" ? NavActiveFg : NavInactiveFg;

        public SolidColorBrush NavMultiOutputBg => CurrentSectionTitle == "Salidas de Audio" ? NavActiveBg : NavInactiveBg;
        public SolidColorBrush NavMultiOutputFg => CurrentSectionTitle == "Salidas de Audio" ? NavActiveFg : NavInactiveFg;

        public SolidColorBrush NavKronatlBg => CurrentSectionTitle == "Kronatl" ? NavActiveBg : NavInactiveBg;
        public SolidColorBrush NavKronatlFg => CurrentSectionTitle == "Kronatl" ? NavActiveFg : NavInactiveFg;

        // --- Sidebar State ---
        private bool _isSidebarExpanded = true;
        public bool IsSidebarExpanded
        {
            get => _isSidebarExpanded;
            set
            {
                _isSidebarExpanded = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SidebarVisibility));
                OnPropertyChanged(nameof(SidebarToggleIconGlyph));
                OnPropertyChanged(nameof(SidebarToggleTooltip));
                OnPropertyChanged(nameof(WorkspaceContentMargin));
            }
        }

        public Visibility SidebarVisibility => IsSidebarExpanded ? Visibility.Visible : Visibility.Collapsed;
        public string SidebarToggleIconGlyph => IsSidebarExpanded ? "\uE76B" : "\uE76C"; // < when expanded, > when collapsed
        public string SidebarToggleTooltip => IsSidebarExpanded ? "Ocultar barra lateral" : "Mostrar barra lateral";
        public Thickness WorkspaceContentMargin => IsSidebarExpanded ? new Thickness(216, 0, 0, 0) : new Thickness(28, 0, 0, 0);

        // --- Scanning / Library state ---
        private bool _isScanning;
        public bool IsScanning
        {
            get => _isScanning;
            set
            {
                _isScanning = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ScanningVisibility));
            }
        }

        public Visibility ScanningVisibility => IsScanning ? Visibility.Visible : Visibility.Collapsed;

        private string _scanStatusText = string.Empty;
        public string ScanStatusText
        {
            get => _scanStatusText;
            set { _scanStatusText = value; OnPropertyChanged(); }
        }

        // --- Player State ---
        private Track? _currentTrack;
        public Track? CurrentTrack
        {
            get => _currentTrack;
            set
            {
                _currentTrack = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasTrack));
                UpdateCurrentTrackTechnicalInfo();
                _ = UpdateLikeStateAsync();
                _ = LoadLyricsForCurrentTrackAsync();
                _ = UpdateBlurredCoverAsync(value);
                UpdateKaraokeUiProperties();
            }
        }

        public bool HasTrack => CurrentTrack != null;

        private ImageSource? _currentBlurredCover;
        public ImageSource? CurrentBlurredCover
        {
            get => _currentBlurredCover;
            set { _currentBlurredCover = value; OnPropertyChanged(); }
        }

        private long _blurredCoverGeneration;

        private async Task UpdateBlurredCoverAsync(Track? track)
        {
            long gen = Interlocked.Increment(ref _blurredCoverGeneration);
            if (track != null && !string.IsNullOrEmpty(track.CoverImagePath) && File.Exists(track.CoverImagePath))
            {
                string sourceCover = track.CoverImagePath;
                // Show cover art as immediate preview (with JXL support)
                _dispatcherQueue.TryEnqueue(() =>
                {
                    if (Volatile.Read(ref _blurredCoverGeneration) != gen) return;
                    try
                    {
                        var preview = Helpers.ImageHelper.LoadBitmapSync(sourceCover);
                        CurrentBlurredCover = preview ?? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.GetFullPath(sourceCover)));
                    }
                    catch
                    {
                        CurrentBlurredCover = null;
                    }
                });

                string? blurPath = await Helpers.ImageBlurHelper.GetBlurredCoverAsync(sourceCover);
                if (Volatile.Read(ref _blurredCoverGeneration) != gen) return;
                if (!string.IsNullOrEmpty(blurPath) && File.Exists(blurPath))
                {
                    _dispatcherQueue.TryEnqueue(() =>
                    {
                        if (Volatile.Read(ref _blurredCoverGeneration) != gen) return;
                        try
                        {
                            CurrentBlurredCover = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.GetFullPath(blurPath)));
                        }
                        catch
                        {
                        }
                    });
                }
            }
            else
            {
                _dispatcherQueue.TryEnqueue(() =>
                {
                    if (Volatile.Read(ref _blurredCoverGeneration) != gen) return;
                    CurrentBlurredCover = null;
                });
            }
        }

        private bool _isPlaying;
        public bool IsPlaying
        {
            get => _isPlaying;
            set
            {
                _isPlaying = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlayPauseIconGlyph));
                OnPropertyChanged(nameof(PlayPauseTooltip));
                _smtcService?.UpdatePlaybackState(value);
            }
        }

        public string PlayPauseIconGlyph => IsPlaying ? "\uE769" : "\uF5B0"; // Pause / Play Solid glyph
        public string PlayPauseTooltip => IsPlaying ? "Pausar" : "Reproducir";

        private static readonly SolidColorBrush AccentBrush = new(Windows.UI.Color.FromArgb(255, 187, 134, 252));
        private static readonly SolidColorBrush InactiveBrush = new(Windows.UI.Color.FromArgb(255, 180, 180, 192));
        private static readonly SolidColorBrush HeartBrush = new(Windows.UI.Color.FromArgb(255, 255, 64, 129));

        // --- NowPlaying Drawer & Lyrics State ---
        private bool _isNowPlayingQueueVisible = false;
        public bool IsNowPlayingQueueVisible
        {
            get => _isNowPlayingQueueVisible;
            set
            {
                _isNowPlayingQueueVisible = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(NowPlayingQueueVisibility));
                OnPropertyChanged(nameof(QueueToggleBrush));
                OnPropertyChanged(nameof(QueueToggleForegroundBrush));
            }
        }

        public Visibility NowPlayingQueueVisibility => IsNowPlayingQueueVisible ? Visibility.Visible : Visibility.Collapsed;
        private static readonly SolidColorBrush QueueClosedBrush = new(Windows.UI.Color.FromArgb(255, 28, 28, 36));
        public SolidColorBrush QueueToggleBrush => IsNowPlayingQueueVisible ? AccentBrush : QueueClosedBrush;
        public SolidColorBrush QueueToggleForegroundBrush => IsNowPlayingQueueVisible ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 18, 18, 24)) : new SolidColorBrush(Microsoft.UI.Colors.White);

        private bool _isLyricsVisible = false;
        public bool IsLyricsVisible
        {
            get => _isLyricsVisible;
            set
            {
                if (_isLyricsVisible == value) return;
                _isLyricsVisible = value;
                if (value && _isConstellationVisible)
                {
                    _isConstellationVisible = false;
                    OnPropertyChanged(nameof(IsConstellationVisible));
                    OnPropertyChanged(nameof(ConstellationVisibility));
                    OnPropertyChanged(nameof(ConstellationBrush));
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(LyricsVisibility));
                OnPropertyChanged(nameof(AlbumCoverVisibility));
                OnPropertyChanged(nameof(LyricsBrush));
                OnPropertyChanged(nameof(KaraokeButtonVisibility));
                if (value && CurrentLyricsLines.Count == 0)
                {
                    _ = LoadLyricsForCurrentTrackAsync();
                }
            }
        }

        private bool _isConstellationVisible = false;
        public bool IsConstellationVisible
        {
            get => _isConstellationVisible;
            set
            {
                if (_isConstellationVisible == value) return;
                _isConstellationVisible = value;
                if (value && _isLyricsVisible)
                {
                    _isLyricsVisible = false;
                    OnPropertyChanged(nameof(IsLyricsVisible));
                    OnPropertyChanged(nameof(LyricsVisibility));
                    OnPropertyChanged(nameof(LyricsBrush));
                    OnPropertyChanged(nameof(KaraokeButtonVisibility));
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(ConstellationVisibility));
                OnPropertyChanged(nameof(AlbumCoverVisibility));
                OnPropertyChanged(nameof(ConstellationBrush));
            }
        }

        public Visibility LyricsVisibility => IsLyricsVisible ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ConstellationVisibility => IsConstellationVisible ? Visibility.Visible : Visibility.Collapsed;
        public Visibility AlbumCoverVisibility => (!IsLyricsVisible && !IsConstellationVisible) ? Visibility.Visible : Visibility.Collapsed;
        public SolidColorBrush LyricsBrush => IsLyricsVisible ? AccentBrush : InactiveBrush;
        public SolidColorBrush ConstellationBrush => IsConstellationVisible ? AccentBrush : InactiveBrush;

        public ObservableCollection<LrcLine> CurrentLyricsLines { get; } = new();
        public bool HasLyrics => CurrentLyricsLines.Count > 0;
        public Visibility HasLyricsVisibility => HasLyrics ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoLyricsVisibility => !HasLyrics ? Visibility.Visible : Visibility.Collapsed;
        private int _activeLyricIndex = -1;

        public event EventHandler<int>? LyricLineChanged;
        public Action? ExitFullScreenIfActive { get; set; }

        private bool _isFullScreen;
        public bool IsFullScreen
        {
            get => _isFullScreen;
            set
            {
                _isFullScreen = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FullScreenGlyph));
                OnPropertyChanged(nameof(FullScreenTooltip));
                OnPropertyChanged(nameof(KaraokeButtonVisibility));
            }
        }
        public string FullScreenGlyph => IsFullScreen ? "\uE73F" : "\uE740";
                public string FullScreenTooltip => IsFullScreen ? "Salir de pantalla completa" : "Pantalla completa";

        private bool _isKaraokeActive;
        private bool _isKaraokeProcessing;
        private int _karaokeProgressPercent;
        private CancellationTokenSource? _karaokeCts;

        public bool IsKaraokeActive
        {
            get => _isKaraokeActive;
            private set
            {
                if (_isKaraokeActive != value)
                {
                    _isKaraokeActive = value;
                    _audioEngine.IsKaraokeMode = value;
                    OnPropertyChanged();
                    UpdateKaraokeUiProperties();
                }
            }
        }

        public bool IsKaraokeProcessing
        {
            get => _isKaraokeProcessing;
            private set
            {
                if (_isKaraokeProcessing != value)
                {
                    _isKaraokeProcessing = value;
                    OnPropertyChanged();
                    UpdateKaraokeUiProperties();
                }
            }
        }

        public int KaraokeProgressPercent
        {
            get => _karaokeProgressPercent;
            private set
            {
                if (_karaokeProgressPercent != value)
                {
                    _karaokeProgressPercent = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(KaraokeButtonText));
                    OnPropertyChanged(nameof(KaraokeTooltip));
                }
            }
        }

        public Visibility KaraokeButtonVisibility => (IsFullScreen && IsLyricsVisible) ? Visibility.Visible : Visibility.Collapsed;

        public string KaraokeButtonText
        {
            get
            {
                if (IsKaraokeProcessing)
                    return KaraokeProgressPercent > 0 ? $"Separando IA ({KaraokeProgressPercent}%)" : "Separando IA...";
                if (IsKaraokeActive)
                    return "Modo Karaoke (Activo)";
                if (KaraokeService.IsTrackReady(CurrentTrack))
                    return "Modo Karaoke (Listo)";
                return "Modo Karaoke";
            }
        }

        public string KaraokeIconGlyph => IsKaraokeProcessing ? "\uE895" : "\uE720";

        public SolidColorBrush KaraokeButtonBackground => (IsKaraokeActive || IsKaraokeProcessing)
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(70, 187, 134, 252)) 
            : new SolidColorBrush(Windows.UI.Color.FromArgb(50, 24, 24, 32));

        public SolidColorBrush KaraokeButtonBorderBrush => (IsKaraokeActive || IsKaraokeProcessing)
            ? AccentBrush 
            : (KaraokeService.IsTrackReady(CurrentTrack)
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(140, 187, 134, 252))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(50, 255, 255, 255)));

        public SolidColorBrush KaraokePillForeground => (IsKaraokeActive || IsKaraokeProcessing || KaraokeService.IsTrackReady(CurrentTrack)) ? AccentBrush : new SolidColorBrush(Microsoft.UI.Colors.White);
        public SolidColorBrush KaraokeIconBrush => (IsKaraokeActive || IsKaraokeProcessing || KaraokeService.IsTrackReady(CurrentTrack)) ? AccentBrush : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 208, 208, 220));
        public string KaraokeTooltip
        {
            get
            {
                if (IsKaraokeProcessing)
                    return $"Separando voz con IA ({KaraokeProgressPercent}%)...";
                if (IsKaraokeActive)
                    return "Modo Karaoke activo (Pista instrumental de estudio). Clic para volver a la canción original.";
                if (KaraokeService.IsTrackReady(CurrentTrack))
                    return "Modo Karaoke: Pista lista (Clic para activar al instante en 0 ms)";
                return "Modo Karaoke: Separa y reproduce el instrumental de estudio con IA";
            }
        }

        public ICommand ToggleKaraokeCommand { get; }

        private void UpdateKaraokeUiProperties()
        {
            OnPropertyChanged(nameof(KaraokeButtonText));
            OnPropertyChanged(nameof(KaraokeIconGlyph));
            OnPropertyChanged(nameof(KaraokeButtonBackground));
            OnPropertyChanged(nameof(KaraokeButtonBorderBrush));
            OnPropertyChanged(nameof(KaraokePillForeground));
            OnPropertyChanged(nameof(KaraokeIconBrush));
            OnPropertyChanged(nameof(KaraokeTooltip));
        }

        public async Task ToggleKaraokeAsync()
        {
            if (CurrentTrack == null) return;

            // 1. If currently active -> Turn OFF and restore original track
            if (IsKaraokeActive)
            {
                if (IsKaraokeProcessing)
                {
                    _karaokeCts?.Cancel();
                    IsKaraokeProcessing = false;
                }

                if (!string.IsNullOrEmpty(CurrentTrack.FilePath) && File.Exists(CurrentTrack.FilePath))
                {
                    await _audioEngine.SwitchStreamPreservingPositionAsync(CurrentTrack.FilePath);
                }

                IsKaraokeActive = false;
                MainWindow.Instance?.ShowToast("Modo Karaoke desactivado (Audio original)");
                return;
            }

            // 2. If already processed/cached -> Switch INSTANTLY (0 ms)!
            string? cachedPath = KaraokeService.GetInstrumentalPath(CurrentTrack);
            if (!string.IsNullOrEmpty(cachedPath) && File.Exists(cachedPath))
            {
                bool switched = await _audioEngine.SwitchStreamPreservingPositionAsync(cachedPath);
                if (switched)
                {
                    IsKaraokeActive = true;
                    MainWindow.Instance?.ShowToast("✨ Modo Karaoke activado (Instrumental de estudio)");
                    return;
                }
            }

            // 3. Not processed yet -> Run AI separation with live progress
            if (IsKaraokeProcessing)
            {
                MainWindow.Instance?.ShowToast("La separación de voz con IA ya está en curso...");
                return;
            }

            var trackToProcess = CurrentTrack;
            IsKaraokeProcessing = true;
            KaraokeProgressPercent = 0;
            MainWindow.Instance?.ShowToast("⏳ Separando instrumental con IA en segundo plano... Puedes seguir escuchando.");

            _karaokeCts?.Cancel();
            _karaokeCts = new CancellationTokenSource();
            var ct = _karaokeCts.Token;

            var progress = new Progress<int>(pct =>
            {
                _dispatcherQueue.TryEnqueue(() =>
                {
                    if (IsKaraokeProcessing)
                    {
                        KaraokeProgressPercent = pct;
                    }
                });
            });

            _ = Task.Run(async () =>
            {
                try
                {
                    string? resultPath = await KaraokeService.SeparateTrackAsync(
                        trackToProcess,
                        progress,
                        status =>
                        {
                            System.Diagnostics.Debug.WriteLine($"[Karaoke] Status: {status}");
                        },
                        ct);

                    _dispatcherQueue.TryEnqueue(async () =>
                    {
                        IsKaraokeProcessing = false;

                        if (!string.IsNullOrEmpty(resultPath) && File.Exists(resultPath))
                        {
                            if (IsSameTrackReference(CurrentTrack, trackToProcess))
                            {
                                bool switched = await _audioEngine.SwitchStreamPreservingPositionAsync(resultPath);
                                if (switched)
                                {
                                    IsKaraokeActive = true;
                                    MainWindow.Instance?.ShowToast("✨ ¡Karaoke listo! Calidad de estudio activada.");
                                }
                                else
                                {
                                    MainWindow.Instance?.ShowToast("Se generó el instrumental, pero no se pudo cambiar el flujo de audio.");
                                }
                            }
                            else
                            {
                                MainWindow.Instance?.ShowToast($"✨ Pista de Karaoke lista para '{trackToProcess.Title}'");
                            }
                        }
                        else if (!ct.IsCancellationRequested)
                        {
                            string reason = !string.IsNullOrWhiteSpace(KaraokeService.LastErrorMessage)
                                ? $" ({KaraokeService.LastErrorMessage})"
                                : string.Empty;
                            MainWindow.Instance?.ShowToast($"No se pudo generar la pista instrumental con IA{reason}.");
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    _dispatcherQueue.TryEnqueue(() => { IsKaraokeProcessing = false; });
                }
                catch (Exception ex)
                {
                    _dispatcherQueue.TryEnqueue(() =>
                    {
                        IsKaraokeProcessing = false;
                        MainWindow.Instance?.ShowToast($"Error al procesar Karaoke: {ex.Message}");
                    });
                }
            }, ct);
        }

        public async Task PrepareKaraokeWithAiAsync(Track track)
        {
            if (track == null || string.IsNullOrEmpty(track.FilePath)) return;

            if (KaraokeService.IsTrackReady(track))
            {
                MainWindow.Instance?.ShowToast($"'{track.Title}' ya tiene su pista de Karaoke lista.");
                return;
            }

            MainWindow.Instance?.ShowToast($"⏳ Preparando Karaoke con IA para '{track.Title}'...");

            try
            {
                string? result = await KaraokeService.SeparateTrackAsync(track);
                _dispatcherQueue.TryEnqueue(() =>
                {
                    if (!string.IsNullOrEmpty(result))
                    {
                        MainWindow.Instance?.ShowToast($"✨ ¡Pista de Karaoke lista para '{track.Title}'!");
                    }
                    else
                    {
                        string reason = !string.IsNullOrWhiteSpace(KaraokeService.LastErrorMessage)
                            ? $" ({KaraokeService.LastErrorMessage})"
                            : string.Empty;
                        MainWindow.Instance?.ShowToast($"No se pudo generar el Karaoke para '{track.Title}'{reason}.");
                    }
                });
            }
            catch (Exception ex)
            {
                _dispatcherQueue.TryEnqueue(() =>
                {
                    MainWindow.Instance?.ShowToast($"Error al procesar: {ex.Message}");
                });
            }
        }

        private bool _isWindowMaximized;
        public bool IsWindowMaximized
        {
            get => _isWindowMaximized;
            set
            {
                if (_isWindowMaximized != value)
                {
                    _isWindowMaximized = value;
                    OnPropertyChanged();
                }
            }
        }

        public void UpdateActiveLyric()
        {
            if (CurrentLyricsLines.Count == 0) return;
            var pos = TimeSpan.FromSeconds(CurrentPositionSeconds);
            var list = CurrentLyricsLines.ToList();
            int newIndex = Services.Audio.LrcService.FindActiveIndex(list, pos);
            if (newIndex != _activeLyricIndex)
            {
                if (_activeLyricIndex >= 0 && _activeLyricIndex < CurrentLyricsLines.Count)
                {
                    CurrentLyricsLines[_activeLyricIndex].IsActive = false;
                }
                _activeLyricIndex = newIndex;
                for (int i = 0; i < CurrentLyricsLines.Count; i++)
                {
                    CurrentLyricsLines[i].DistanceFromActive = _activeLyricIndex >= 0
                        ? Math.Abs(i - _activeLyricIndex)
                        : 99;
                }
                if (_activeLyricIndex >= 0 && _activeLyricIndex < CurrentLyricsLines.Count)
                {
                    CurrentLyricsLines[_activeLyricIndex].IsActive = true;
                    LyricLineChanged?.Invoke(this, _activeLyricIndex);
                }
            }
        }

        public async Task LoadLyricsForCurrentTrackAsync()
        {
            var track = CurrentTrack;
            if (track == null)
            {
                _dispatcherQueue.TryEnqueue(() =>
                {
                    CurrentLyricsLines.Clear();
                    _activeLyricIndex = -1;
                    OnPropertyChanged(nameof(HasLyrics));
                    OnPropertyChanged(nameof(HasLyricsVisibility));
                    OnPropertyChanged(nameof(NoLyricsVisibility));
                });
                return;
            }

            var lrcRaw = await Services.Audio.LrcService.LoadRawLrcForTrackAsync(track);
            if (!ReferenceEquals(CurrentTrack, track) && CurrentTrack?.FilePath != track.FilePath)
                return;

            var parsed = Services.Audio.LrcService.Parse(lrcRaw);

            _dispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(CurrentTrack, track) && CurrentTrack?.FilePath != track.FilePath)
                    return;

                CurrentLyricsLines.Clear();
                _activeLyricIndex = -1;
                foreach (var line in parsed)
                {
                    CurrentLyricsLines.Add(line);
                }
                OnPropertyChanged(nameof(HasLyrics));
                OnPropertyChanged(nameof(HasLyricsVisibility));
                OnPropertyChanged(nameof(NoLyricsVisibility));
            });
        }

        private bool _isCurrentTrackLiked;
        public bool IsCurrentTrackLiked
        {
            get => _isCurrentTrackLiked;
            set
            {
                _isCurrentTrackLiked = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LikeBrush));
                OnPropertyChanged(nameof(LikeGlyph));
                OnPropertyChanged(nameof(LikeTooltipText));
            }
        }

        public SolidColorBrush LikeBrush => IsCurrentTrackLiked ? HeartBrush : InactiveBrush;
        public string LikeGlyph => IsCurrentTrackLiked ? "\uEB52" : "\uEB51";
        public string LikeTooltipText => IsCurrentTrackLiked ? "Quitar de Favoritos (Yollotl)" : "Añadir a Favoritos (Yollotl)";

        private bool _isShuffle;
        public bool IsShuffle
        {
            get => _isShuffle;
            set
            {
                _isShuffle = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShuffleBrush));
            }
        }

        public SolidColorBrush ShuffleBrush => IsShuffle ? AccentBrush : InactiveBrush;

        private bool _isRepeat;
        public bool IsRepeat
        {
            get => _isRepeat;
            set
            {
                _isRepeat = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RepeatBrush));
            }
        }

        public SolidColorBrush RepeatBrush => IsRepeat ? AccentBrush : InactiveBrush;

        private bool _isHarmonicAutomix;
        public bool IsHarmonicAutomix
        {
            get => _isHarmonicAutomix;
            set
            {
                if (_isHarmonicAutomix != value)
                {
                    _isHarmonicAutomix = value;
                    _audioEngine.HarmonicAutomixEnabled = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HarmonicAutomixBrush));
                    OnPropertyChanged(nameof(HarmonicAutomixTooltip));

                    var settings = _settingsService.LoadSettings();
                    settings.HarmonicAutomixEnabled = value;
                    _settingsService.SaveSettings(settings);

                    if (value)
                    {
                        ApplyHarmonicOrderToUpcomingQueue();
                    }
                }
            }
        }

        public SolidColorBrush HarmonicAutomixBrush => IsHarmonicAutomix ? AccentBrush : InactiveBrush;
        public string HarmonicAutomixTooltip => IsHarmonicAutomix
            ? "Automix Armónico Inteligente: Activado (Rueda Camelot + BPM)"
            : "Automix Armónico Inteligente: Desactivado";

        private double _volume = 80.0;
        public double Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Clamp(value, 0, 100);
                _audioEngine.SetVolume((float)(_volume / 100.0));
                OnPropertyChanged();
                OnPropertyChanged(nameof(VolumeIconGlyph));
            }
        }

        public string VolumeIconGlyph => _volume switch
        {
            <= 0 => "\uE74F", // Mute
            < 33 => "\uE992", // Low
            < 66 => "\uE993", // Medium
            _ => "\uE995"     // High
        };

        private double _currentPositionSeconds;
        public double CurrentPositionSeconds
        {
            get => _currentPositionSeconds;
            set
            {
                int prevSec = (int)_currentPositionSeconds;
                _currentPositionSeconds = value;
                OnPropertyChanged();
                if (prevSec != (int)value)
                {
                    OnPropertyChanged(nameof(CurrentPositionFormatted));
                }
            }
        }

        public string CurrentPositionFormatted => TimeSpan.FromSeconds(CurrentPositionSeconds).ToString(@"mm\:ss");

        private double _totalDurationSeconds;
        public double TotalDurationSeconds
        {
            get => _totalDurationSeconds;
            set
            {
                _totalDurationSeconds = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TotalDurationFormatted));
            }
        }

        public string TotalDurationFormatted => TimeSpan.FromSeconds(TotalDurationSeconds).ToString(@"mm\:ss");

        private bool _isNowPlayingExpanded;
        public bool IsNowPlayingExpanded
        {
            get => _isNowPlayingExpanded;
            set
            {
                _isNowPlayingExpanded = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(NowPlayingExpandedVisibility));
                OnPropertyChanged(nameof(BottomPlayerBarVisibility));
            }
        }

        public Visibility NowPlayingExpandedVisibility => IsNowPlayingExpanded ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BottomPlayerBarVisibility => IsNowPlayingExpanded ? Visibility.Collapsed : Visibility.Visible;

        private bool _isSpectrumAnalyzerEnabled = true;
        public bool IsSpectrumAnalyzerEnabled
        {
            get => _isSpectrumAnalyzerEnabled;
            set
            {
                if (_isSpectrumAnalyzerEnabled != value)
                {
                    _isSpectrumAnalyzerEnabled = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SpectrumAnalyzerVisibility));
                }
            }
        }

        public Visibility SpectrumAnalyzerVisibility => IsSpectrumAnalyzerEnabled ? Visibility.Visible : Visibility.Collapsed;

        // --- Audio Technical Specifications (NowPlaying only) ---
        private bool _showAudioTechnicalInfo;
        public bool ShowAudioTechnicalInfo
        {
            get => _showAudioTechnicalInfo;
            set
            {
                if (_showAudioTechnicalInfo != value)
                {
                    _showAudioTechnicalInfo = value;
                    OnPropertyChanged();
                    if (value && CurrentTrack != null)
                    {
                        UpdateCurrentTrackTechnicalInfo();
                    }
                    OnPropertyChanged(nameof(AudioTechInfoVisibility));
                }
            }
        }

        private string _currentTrackAudioFormat = string.Empty;
        public string CurrentTrackAudioFormat
        {
            get => _currentTrackAudioFormat;
            set { _currentTrackAudioFormat = value; OnPropertyChanged(); }
        }

        private string _currentTrackBitDepth = string.Empty;
        public string CurrentTrackBitDepth
        {
            get => _currentTrackBitDepth;
            set { _currentTrackBitDepth = value; OnPropertyChanged(); }
        }

        private string _currentTrackBitrate = string.Empty;
        public string CurrentTrackBitrate
        {
            get => _currentTrackBitrate;
            set { _currentTrackBitrate = value; OnPropertyChanged(); }
        }

        private string _currentTrackBaseDecibels = string.Empty;
        public string CurrentTrackBaseDecibels
        {
            get => _currentTrackBaseDecibels;
            set { _currentTrackBaseDecibels = value; OnPropertyChanged(); }
        }

        private string _currentTrackCamelotKey = string.Empty;
        public string CurrentTrackCamelotKey
        {
            get => _currentTrackCamelotKey;
            set
            {
                if (_currentTrackCamelotKey != value)
                {
                    _currentTrackCamelotKey = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CurrentTrackCamelotBrush));
                    OnPropertyChanged(nameof(CurrentTrackCamelotForegroundBrush));
                    OnPropertyChanged(nameof(CurrentTrackCamelotVisibility));
                }
            }
        }

        public SolidColorBrush CurrentTrackCamelotBrush => CamelotColorConverter.GetBackgroundBrush(_currentTrackCamelotKey);
        public SolidColorBrush CurrentTrackCamelotForegroundBrush => CamelotColorConverter.GetForegroundBrush(_currentTrackCamelotKey);
        public Visibility CurrentTrackCamelotVisibility => !string.IsNullOrEmpty(_currentTrackCamelotKey) ? Visibility.Visible : Visibility.Collapsed;

        public Visibility AudioTechInfoVisibility => (ShowAudioTechnicalInfo && CurrentTrack != null && !string.IsNullOrEmpty(CurrentTrackAudioFormat))
            ? Visibility.Visible
            : Visibility.Collapsed;

        public void UpdateCurrentTrackTechnicalInfo()
        {
            var track = CurrentTrack;
            if (track == null)
            {
                CurrentTrackAudioFormat = string.Empty;
                CurrentTrackBitDepth = string.Empty;
                CurrentTrackBitrate = string.Empty;
                CurrentTrackBaseDecibels = string.Empty;
                CurrentTrackCamelotKey = string.Empty;
                OnPropertyChanged(nameof(AudioTechInfoVisibility));
                return;
            }

            // Fast-path if already populated (including CamelotKey & Bpm)
            if (!string.IsNullOrWhiteSpace(track.AudioFormat) &&
                track.Bitrate > 0 &&
                track.Bpm > 0 &&
                !string.IsNullOrWhiteSpace(track.CamelotKey))
            {
                CurrentTrackAudioFormat = AudioTechnicalInfoHelper.FormatFormat(track.AudioFormat);
                CurrentTrackBitDepth = AudioTechnicalInfoHelper.FormatBits(track.BitsPerSample);
                CurrentTrackBitrate = AudioTechnicalInfoHelper.FormatBitrate(track.Bitrate);
                CurrentTrackBaseDecibels = AudioTechnicalInfoHelper.FormatDecibels(track.BaseDecibels);
                CurrentTrackCamelotKey = AudioTechnicalInfoHelper.FormatCamelotKey(track.CamelotKey);
                OnPropertyChanged(nameof(AudioTechInfoVisibility));
                return;
            }

            // Show immediate available technical fields if any, while computing DSP/TagLib in background
            if (!string.IsNullOrWhiteSpace(track.AudioFormat) && track.Bitrate > 0)
            {
                CurrentTrackAudioFormat = AudioTechnicalInfoHelper.FormatFormat(track.AudioFormat);
                CurrentTrackBitDepth = AudioTechnicalInfoHelper.FormatBits(track.BitsPerSample);
                CurrentTrackBitrate = AudioTechnicalInfoHelper.FormatBitrate(track.Bitrate);
                CurrentTrackBaseDecibels = AudioTechnicalInfoHelper.FormatDecibels(track.BaseDecibels);
                CurrentTrackCamelotKey = AudioTechnicalInfoHelper.FormatCamelotKey(track.CamelotKey);
                OnPropertyChanged(nameof(AudioTechInfoVisibility));
            }

            // Extract via TagLib + BASS DSP fallback on a background thread and mutate Track properties strictly on the UI thread
            _ = Task.Run(() =>
            {
                var snapshot = AudioTechnicalInfoHelper.ExtractTechnicalSnapshot(track);
                bool changed = !string.Equals(track.AudioFormat, snapshot.AudioFormat, StringComparison.Ordinal)
                    || track.Bitrate != snapshot.Bitrate
                    || track.BitsPerSample != snapshot.BitsPerSample
                    || Math.Abs((track.BaseDecibels ?? 0.0) - snapshot.BaseDecibels) > 0.01
                    || Math.Abs(track.Bpm - snapshot.Bpm) > 0.01
                    || !string.Equals(track.CamelotKey, snapshot.CamelotKey, StringComparison.Ordinal);

                _dispatcherQueue.TryEnqueue(() =>
                {
                    track.AudioFormat = snapshot.AudioFormat;
                    track.Bitrate = snapshot.Bitrate;
                    track.BitsPerSample = snapshot.BitsPerSample;
                    if (Math.Abs(snapshot.BaseDecibels) > 0.01 || track.BaseDecibels == null)
                    {
                        track.BaseDecibels = snapshot.BaseDecibels;
                    }
                    if (snapshot.Bpm > 0) track.Bpm = snapshot.Bpm;
                    if (!string.IsNullOrEmpty(snapshot.CamelotKey)) track.CamelotKey = snapshot.CamelotKey;

                    if (CurrentTrack == track)
                    {
                        CurrentTrackAudioFormat = AudioTechnicalInfoHelper.FormatFormat(snapshot.AudioFormat);
                        CurrentTrackBitDepth = AudioTechnicalInfoHelper.FormatBits(snapshot.BitsPerSample);
                        CurrentTrackBitrate = AudioTechnicalInfoHelper.FormatBitrate(snapshot.Bitrate);
                        CurrentTrackBaseDecibels = AudioTechnicalInfoHelper.FormatDecibels(track.BaseDecibels ?? snapshot.BaseDecibels);
                        CurrentTrackCamelotKey = AudioTechnicalInfoHelper.FormatCamelotKey(snapshot.CamelotKey);
                        OnPropertyChanged(nameof(AudioTechInfoVisibility));
                    }

                    if (changed)
                    {
                        _ = _dbService.SaveHarmonicDataBatchAsync(new[] { track });
                    }
                });
            });
        }

        // --- Playlists & Queue ---
        private BulkObservableCollection<Playlist> _globalPlaylists = new();
        public BulkObservableCollection<Playlist> GlobalPlaylists
        {
            get => _globalPlaylists;
            set { _globalPlaylists = value; OnPropertyChanged(); }
        }

        private ObservableCollection<Track> _currentQueue = new();
        public ObservableCollection<Track> CurrentQueue
        {
            get => _currentQueue;
            set
            {
                _currentQueue = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(QueueCountText));
            }
        }

        public string QueueCountText => $"COLA ({CurrentQueue.Count})";

        private int _currentQueueIndex = -1;
        public int CurrentQueueIndex
        {
            get => _currentQueueIndex;
            set { _currentQueueIndex = value; OnPropertyChanged(); }
        }

        // --- Cached ViewModels for Instant, Zero-Latency Navigation ---
        private HomeViewModel? _homeVm;
        private LibraryViewModel? _libraryVm;
        private ArtistsViewModel? _artistsVm;
        private AlbumsViewModel? _albumsVm;
        private PlaylistsViewModel? _playlistsVm;
        private EqualizerViewModel? _equalizerVm;
        private MultiOutputViewModel? _multiOutputVm;
        private KronatlViewModel? _kronatlVm;

        public HomeViewModel HomeVm => _homeVm ??= new HomeViewModel(_dbService);
        public LibraryViewModel LibraryVm => _libraryVm ??= new LibraryViewModel(_dbService);
        public ArtistsViewModel ArtistsVm => _artistsVm ??= new ArtistsViewModel(_dbService);
        public AlbumsViewModel AlbumsVm => _albumsVm ??= new AlbumsViewModel(_dbService);
        public PlaylistsViewModel PlaylistsVm => _playlistsVm ??= new PlaylistsViewModel(_dbService);
        public EqualizerViewModel EqualizerVm => _equalizerVm ??= new EqualizerViewModel(_audioEngine, _settingsService);
        public MultiOutputViewModel MultiOutputVm => _multiOutputVm ??= new MultiOutputViewModel(_audioEngine.MultiOutput, _audioEngine.SystemAudioRouting);
        public KronatlViewModel KronatlVm => _kronatlVm ??= new KronatlViewModel(_kronatlService, _dbService);

        // --- Navigation Commands ---
        public ICommand ToggleSidebarCommand { get; }
        public ICommand NavigateHomeCommand { get; }
        public ICommand NavigateSongsCommand { get; }
        public ICommand NavigateArtistsCommand { get; }
        public ICommand NavigateAlbumsCommand { get; }
        public ICommand NavigatePlaylistsCommand { get; }
        public ICommand NavigateEqualizerCommand { get; }
        public ICommand NavigateMultiOutputCommand { get; }
        public ICommand NavigateKronatlCommand { get; }

        // --- Player Controls Commands ---
        public ICommand PlayPauseCommand { get; }
        public ICommand NextCommand { get; }
        public ICommand PreviousCommand { get; }
        public ICommand ToggleShuffleCommand { get; }
        public ICommand ToggleRepeatCommand { get; }
        public ICommand ToggleHarmonicAutomixCommand { get; }
        public ICommand LikeTrackCommand { get; }
        public ICommand OpenNowPlayingCommand { get; }
        public ICommand CloseNowPlayingCommand { get; }
        public ICommand ToggleNowPlayingQueueCommand { get; }
        public ICommand ToggleLyricsCommand { get; }
        public ICommand ToggleConstellationCommand { get; }
        public ICommand AddTrackToPlaylistCommand { get; }

        public MainViewModel()
        {
            _instance = this;
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            _dbService = new DatabaseService();
            _libService = new LibraryService(_dbService);
            _settingsService = new SettingsService();
            _audioEngine = new BassAudioEngine();
            _audioEngine.MultiOutput.DatabaseService = _dbService;
            _ = _audioEngine.MultiOutput.LoadDeviceEqProfilesAsync();
            _smtcService = new SmtcService();
            _kronatlService = new KronatlService(_dbService);

            var savedSettings = _settingsService.LoadSettings();
            _volume = savedSettings.Volume * 100.0;
            _audioEngine.SetVolume(savedSettings.Volume);
            _audioEngine.CrossfadeEnabled = savedSettings.CrossfadeEnabled;
            _audioEngine.CrossfadeDurationSeconds = savedSettings.CrossfadeDurationSeconds;
            _audioEngine.VolumeNormalizationEnabled = savedSettings.VolumeNormalizationEnabled;
            _isHarmonicAutomix = savedSettings.HarmonicAutomixEnabled;
            _audioEngine.HarmonicAutomixEnabled = savedSettings.HarmonicAutomixEnabled;
            _audioEngine.StemMorphCrossfadeEnabled = savedSettings.StemMorphCrossfadeEnabled;
            _audioEngine.WasapiExclusiveEnabled = savedSettings.WasapiExclusiveEnabled;
            _isSpectrumAnalyzerEnabled = savedSettings.SpectrumAnalyzerEnabled;
            _isLightTheme = !savedSettings.IsDarkMode;
            _showAudioTechnicalInfo = savedSettings.ShowAudioTechnicalInfo;
            RefreshNavBrushes();

            // Wire SMTC Events
            _smtcService.PlayRequested += () =>
            {
                if (!IsPlaying && CurrentTrack != null) PlayPauseCommand?.Execute(null);
            };
            _smtcService.PauseRequested += () =>
            {
                if (IsPlaying) PlayPauseCommand?.Execute(null);
            };
            _smtcService.NextRequested += () =>
            {
                NextCommand?.Execute(null);
            };
            _smtcService.PreviousRequested += () =>
            {
                PreviousCommand?.Execute(null);
            };

            // Timer for tracking playback progression, lyrics synchronization, and crossfade trigger
            _timer = _dispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(220);
            _timer.Tick += (s, e) =>
            {
                if (IsSuppressingSeek) return;
                if (_audioEngine.IsPlaying)
                {
                    CurrentPositionSeconds = _audioEngine.CurrentPosition.TotalSeconds;
                    _audioEngine.CheckCrossfadeProgress();

                    if (IsLyricsVisible && CurrentLyricsLines.Count > 0)
                    {
                        UpdateActiveLyric();
                    }
                }
            };

            // Setup track ended auto next
            _audioEngine.TrackEnded += (s, e) =>
            {
                _dispatcherQueue.TryEnqueue(async () =>
                {
                    if (IsRepeat && CurrentTrack != null)
                    {
                        await PlayTrackAsync(CurrentTrack);
                    }
                    else
                    {
                        await PlayNextAsync();
                    }
                });
            };

            // Setup crossfade transition before track finishes
            _audioEngine.TrackCrossfadeTriggered += (s, e) =>
            {
                _dispatcherQueue.TryEnqueue(async () =>
                {
                    if (IsRepeat && CurrentTrack != null)
                    {
                        await PlayTrackAsync(CurrentTrack, isCrossfade: true);
                    }
                    else
                    {
                        await PlayNextAsync(isCrossfade: true);
                    }
                });
            };

            // Navigation
            ToggleSidebarCommand = new RelayCommand(() =>
            {
                IsSidebarExpanded = !IsSidebarExpanded;
            });

            NavigateHomeCommand = new RelayCommand(() =>
            {
                if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
                CurrentSectionTitle = "Inicio";
                CurrentView = HomeVm;
            });

            NavigateSongsCommand = new RelayCommand(() =>
            {
                if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
                CurrentSectionTitle = "Canciones";
                CurrentView = LibraryVm;
            });

            NavigateArtistsCommand = new RelayCommand(() =>
            {
                if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
                CurrentSectionTitle = "Artistas";
                CurrentView = ArtistsVm;
            });

            NavigateAlbumsCommand = new RelayCommand(() =>
            {
                if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
                CurrentSectionTitle = "Álbumes";
                CurrentView = AlbumsVm;
            });

            NavigatePlaylistsCommand = new RelayCommand(() =>
            {
                if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
                CurrentSectionTitle = "Playlists";
                CurrentView = PlaylistsVm;
            });

            NavigateEqualizerCommand = new RelayCommand(() =>
            {
                if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
                CurrentSectionTitle = "Ecualizador";
                CurrentView = EqualizerVm;
            });

            NavigateMultiOutputCommand = new RelayCommand(() =>
            {
                if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
                CurrentSectionTitle = "Salidas de Audio";
                CurrentView = MultiOutputVm;
            });

            NavigateKronatlCommand = new RelayCommand(() =>
            {
                if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
                CurrentSectionTitle = "Kronatl";
                CurrentView = KronatlVm;
            });

            // Player Commands
            PlayPauseCommand = new RelayCommand(async () =>
            {
                if (CurrentTrack == null) return;

                if (IsPlaying)
                {
                    await _audioEngine.PauseAsync();
                    IsPlaying = false;
                    _timer.Stop();
                }
                else
                {
                    await _audioEngine.PlayAsync();
                    IsPlaying = true;
                    _timer.Start();
                }
            });

            NextCommand = new RelayCommand(async () => await PlayNextAsync());
            PreviousCommand = new RelayCommand(async () => await PlayPreviousAsync());

            ToggleShuffleCommand = new RelayCommand(() =>
            {
                IsShuffle = !IsShuffle;
            });

            ToggleRepeatCommand = new RelayCommand(() =>
            {
                IsRepeat = !IsRepeat;
            });

            ToggleHarmonicAutomixCommand = new RelayCommand(() =>
            {
                IsHarmonicAutomix = !IsHarmonicAutomix;
            });

            LikeTrackCommand = new RelayCommand(async trackObj =>
            {
                var trackToLike = trackObj as Track ?? CurrentTrack;
                if (trackToLike != null)
                {
                    bool isLiked = await _dbService.IsTrackInPlaylistAsync("Yollotl", trackToLike);
                    if (isLiked)
                    {
                        await _dbService.RemoveTrackFromPlaylistAsync("Yollotl", trackToLike);
                    }
                    else
                    {
                        await _dbService.AddTrackToPlaylistAsync("Yollotl", trackToLike);
                    }

                    if (trackToLike == CurrentTrack)
                    {
                        await UpdateLikeStateAsync();
                    }
                    await SyncPlaylistStatsAsync("Yollotl");
                }
            });

            OpenNowPlayingCommand = new RelayCommand(() =>
            {
                IsNowPlayingQueueVisible = false; // Initially collapsed per specifications
                IsNowPlayingExpanded = true;
            });
            CloseNowPlayingCommand = new RelayCommand(() =>
            {
                IsNowPlayingExpanded = false;
                ExitFullScreenIfActive?.Invoke();
            });
            ToggleNowPlayingQueueCommand = new RelayCommand(() =>
            {
                IsNowPlayingQueueVisible = !IsNowPlayingQueueVisible;
            });
            ToggleLyricsCommand = new RelayCommand(() =>
            {
                IsLyricsVisible = !IsLyricsVisible;
            });
            ToggleConstellationCommand = new RelayCommand(() =>
            {
                IsConstellationVisible = !IsConstellationVisible;
            });
            ToggleKaraokeCommand = new RelayCommand(async () =>
            {
                await ToggleKaraokeAsync();
            });

            AddTrackToPlaylistCommand = new RelayCommand(async param =>
            {
                if (param is (Playlist playlist, Track track))
                {
                    await _dbService.AddTrackToPlaylistAsync(playlist.Name, track);
                    await SyncPlaylistStatsAsync(playlist.Name);
                }
            });

            // Set initial view to Home
            CurrentSectionTitle = "Inicio";
            CurrentView = HomeVm;
            RefreshNavBrushes();
            _ = LoadGlobalPlaylistsAsync();

            // Pre-warm shared track cache once before secondary ViewModels initialize
            _dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
            {
                await _dbService.GetAllTracksAsync();
                _ = MultiOutputVm;
                _ = EqualizerVm;
                _ = LibraryVm;
                _ = AlbumsVm;
                _ = ArtistsVm;
                _ = PlaylistsVm;
                _ = KronatlVm;
            });

            KaraokeService.TrackKaraokeReady += (s, track) =>
            {
                _dispatcherQueue.TryEnqueue(() =>
                {
                    if (IsSameTrackReference(CurrentTrack, track))
                    {
                        UpdateKaraokeUiProperties();
                    }
                });
            };

            _ = Task.Run(async () =>
            {
                var allTracks = await _dbService.GetAllTracksAsync();
                HarmonicAnalysisHelper.EnqueueTracksForAnalysis(allTracks, _dbService, _dispatcherQueue);
            });
        }

        public void NavigateToArtist(string artistName)
        {
            CurrentSectionTitle = artistName;
            CurrentView = new ArtistDetailViewModel(_dbService, artistName);
        }

        public void NavigateToAlbum(string albumTitle, string? artistName = null)
        {
            CurrentSectionTitle = albumTitle;
            CurrentView = new AlbumDetailViewModel(_dbService, albumTitle, artistName);
        }

        public void NavigateToPlaylist(Playlist playlist)
        {
            CurrentSectionTitle = playlist.Name;
            CurrentView = new PlaylistDetailViewModel(_dbService, playlist);
        }

        public void NavigateToPlaylists()
        {
            CurrentSectionTitle = "Playlists";
            CurrentView = PlaylistsVm;
        }

        public void NavigateToAlbums()
        {
            CurrentSectionTitle = "Álbumes";
            CurrentView = AlbumsVm;
        }

        public void NavigateToArtists()
        {
            CurrentSectionTitle = "Artistas";
            CurrentView = ArtistsVm;
        }

        public void NavigateToEqualizer(string? targetDeviceId = null)
        {
            if (IsNowPlayingExpanded) { IsNowPlayingExpanded = false; ExitFullScreenIfActive?.Invoke(); }
            CurrentSectionTitle = "Ecualizador";
            CurrentView = EqualizerVm;
            if (!string.IsNullOrEmpty(targetDeviceId))
            {
                EqualizerVm.SelectTargetDevice(targetDeviceId);
            }
        }

        public async Task LoadGlobalPlaylistsAsync()
        {
            var playlists = await _dbService.GetAllPlaylistsAsync();
            _dispatcherQueue.TryEnqueue(() =>
            {
                GlobalPlaylists.ReplaceAll(playlists.Where(x => !x.IsCreateCard));
            });
        }

        public void NotifyPlaylistCreated(Playlist newPlaylist)
        {
            if (newPlaylist == null || newPlaylist.IsCreateCard) return;
            _dispatcherQueue.TryEnqueue(() =>
            {
                if (!GlobalPlaylists.Any(p => p.Id == newPlaylist.Id))
                {
                    GlobalPlaylists.Insert(0, newPlaylist);
                }
                _playlistsVm?.InsertPlaylistInstant(newPlaylist);
            });
        }

        public void NotifyPlaylistUpdated(Playlist updated)
        {
            if (updated == null || updated.IsCreateCard) return;
            _dispatcherQueue.TryEnqueue(() =>
            {
                var gp = GlobalPlaylists.FirstOrDefault(p => p.Id == updated.Id || p.Name.Equals(updated.Name, StringComparison.OrdinalIgnoreCase));
                if (gp != null && !ReferenceEquals(gp, updated))
                {
                    gp.Name = updated.Name;
                    gp.Description = updated.Description;
                    gp.CoverImagePath = updated.CoverImagePath;
                    gp.TrackCount = updated.TrackCount;
                }
                _playlistsVm?.UpdatePlaylistInstant(updated);
            });
        }

        public void NotifyPlaylistDeleted(int playlistId)
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                var gp = GlobalPlaylists.FirstOrDefault(p => p.Id == playlistId);
                if (gp != null) GlobalPlaylists.Remove(gp);
                _playlistsVm?.RemovePlaylistInstant(playlistId);
            });
        }

        public async Task SyncPlaylistStatsAsync(string playlistName)
        {
            if (string.IsNullOrWhiteSpace(playlistName)) return;
            var playlists = await _dbService.GetAllPlaylistsAsync();
            var match = playlists.FirstOrDefault(p => p.Name.Equals(playlistName, StringComparison.OrdinalIgnoreCase));
            if (match == null) return;

            _dispatcherQueue.TryEnqueue(() =>
            {
                var gp = GlobalPlaylists.FirstOrDefault(p => p.Id == match.Id || p.Name.Equals(match.Name, StringComparison.OrdinalIgnoreCase));
                if (gp != null)
                {
                    gp.TrackCount = match.TrackCount;
                    gp.CoverImagePath = match.CoverImagePath;
                }
                else
                {
                    GlobalPlaylists.Insert(0, match);
                }
                _playlistsVm?.UpdatePlaylistStatsInstant(match.Name, match.TrackCount, match.CoverImagePath);
            });
        }

        private void RecordAutomixHistory(Track? track)
        {
            if (track == null || string.IsNullOrWhiteSpace(track.FilePath)) return;
            _recentAutomixHistory.Enqueue(track.FilePath);
            _recentAutomixSet.Add(track.FilePath);

            while (_recentAutomixHistory.Count > 25)
            {
                string removed = _recentAutomixHistory.Dequeue();
                if (!_recentAutomixHistory.Contains(removed, StringComparer.OrdinalIgnoreCase))
                {
                    _recentAutomixSet.Remove(removed);
                }
            }
        }

        public void ApplyHarmonicOrderToUpcomingQueue()
        {
            if (CurrentQueue == null || CurrentQueue.Count <= 1) return;

            int anchorIdx = CurrentQueueIndex >= 0 && CurrentQueueIndex < CurrentQueue.Count
                ? CurrentQueueIndex
                : (CurrentTrack != null ? CurrentQueue.IndexOf(CurrentTrack) : -1);

            int startIdx = anchorIdx + 1;
            if (startIdx >= CurrentQueue.Count - 1) return;

            var anchor = anchorIdx >= 0 ? CurrentQueue[anchorIdx] : CurrentTrack;
            var upcoming = CurrentQueue.Skip(startIdx).ToList();
            var sorted = HarmonicAnalysisHelper.SortUpcomingQueueHarmonically(anchor, upcoming);

            for (int i = 0; i < sorted.Count && (startIdx + i) < CurrentQueue.Count; i++)
            {
                if (!ReferenceEquals(CurrentQueue[startIdx + i], sorted[i]))
                {
                    CurrentQueue[startIdx + i] = sorted[i];
                }
            }

            if (CurrentTrack != null)
            {
                double nextBpm = (startIdx < CurrentQueue.Count) ? CurrentQueue[startIdx].Bpm : 0;
                _audioEngine.SetTrackBpmContext(CurrentTrack.Bpm, nextBpm);
            }
            if (startIdx < CurrentQueue.Count)
            {
                _audioEngine.PrewarmTrackAudioProfile(CurrentQueue[startIdx].FilePath);
            }
        }

        public Task<List<Track>> GetAllLibraryTracksAsync() => _dbService.GetAllTracksAsync();

        public int ApplyConstellationRouteToQueue(IReadOnlyList<Track> routeTracks, bool playFirstImmediately = false)
        {
            if (routeTracks == null || routeTracks.Count == 0) return 0;

            var orderedRoute = routeTracks
                .Where(t => t != null && !string.IsNullOrWhiteSpace(t.FilePath))
                .GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            if (orderedRoute.Count == 0) return 0;

            if (playFirstImmediately || CurrentTrack == null)
            {
                CurrentQueue = new ObservableCollection<Track>(orderedRoute);
                CurrentQueueIndex = 0;
                OnPropertyChanged(nameof(QueueCountText));
                if (orderedRoute.Count > 1)
                {
                    _audioEngine.PrewarmTrackAudioProfile(orderedRoute[1].FilePath);
                }
                _ = PlayTrackAsync(orderedRoute[0]);
                return orderedRoute.Count;
            }

            if (CurrentQueue == null)
                CurrentQueue = new ObservableCollection<Track>();

            if (CurrentQueueIndex < 0 || CurrentQueueIndex >= CurrentQueue.Count)
            {
                int foundIdx = CurrentQueue.IndexOf(CurrentTrack);
                if (foundIdx >= 0)
                {
                    CurrentQueueIndex = foundIdx;
                }
                else
                {
                    CurrentQueue.Clear();
                    CurrentQueue.Add(CurrentTrack);
                    CurrentQueueIndex = 0;
                }
            }

            while (CurrentQueue.Count > CurrentQueueIndex + 1)
            {
                CurrentQueue.RemoveAt(CurrentQueue.Count - 1);
            }

            int addedCount = 0;
            foreach (var track in orderedRoute)
            {
                if (string.Equals(track.FilePath, CurrentTrack.FilePath, StringComparison.OrdinalIgnoreCase))
                    continue;

                CurrentQueue.Add(track);
                addedCount++;
            }

            OnPropertyChanged(nameof(QueueCountText));

            if (addedCount > 0 && CurrentQueueIndex + 1 < CurrentQueue.Count)
            {
                var nextTrack = CurrentQueue[CurrentQueueIndex + 1];
                _audioEngine.SetTrackBpmContext(CurrentTrack.Bpm, nextTrack.Bpm);
                _audioEngine.PrewarmTrackAudioProfile(nextTrack.FilePath);
            }

            return addedCount;
        }

        public async Task PlayTrackAsync(Track track, List<Track>? contextQueue = null, bool isCrossfade = false, bool recordStats = true)
        {
            if (contextQueue != null)
            {
                CurrentQueue = new ObservableCollection<Track>(contextQueue);
                CurrentQueueIndex = contextQueue.IndexOf(track);
            }
            else if (!CurrentQueue.Contains(track))
            {
                CurrentQueue.Add(track);
                CurrentQueueIndex = CurrentQueue.IndexOf(track);
            }
            else
            {
                CurrentQueueIndex = CurrentQueue.IndexOf(track);
            }

            CurrentTrack = track;
            RecordAutomixHistory(track);

            double nextBpm = (CurrentQueue != null && CurrentQueueIndex >= 0 && CurrentQueueIndex + 1 < CurrentQueue.Count)
                ? CurrentQueue[CurrentQueueIndex + 1].Bpm
                : 0;
            _audioEngine.SetTrackBpmContext(track.Bpm, nextBpm);

            int myPlayGen = Interlocked.Increment(ref _playGeneration);
            Interlocked.Increment(ref _suppressSeekDepth);
            HarmonicAnalysisHelper.SetBackgroundAnalysisPaused(true);
            try
            {
                CurrentPositionSeconds = 0;
                TotalDurationSeconds = track.Duration.TotalSeconds > 0
                    ? track.Duration.TotalSeconds
                    : Math.Max(1.0, TotalDurationSeconds);

                if (IsKaraokeProcessing)
                {
                    _karaokeCts?.Cancel();
                    IsKaraokeProcessing = false;
                }

                string fileToPlay = track.FilePath;
                if (IsKaraokeActive)
                {
                    string? instPath = KaraokeService.GetInstrumentalPath(track);
                    if (!string.IsNullOrEmpty(instPath) && File.Exists(instPath))
                    {
                        fileToPlay = instPath;
                    }
                    else
                    {
                        IsKaraokeActive = false;
                    }
                }

                if (isCrossfade)
                {
                    await _audioEngine.LoadFileAsync(fileToPlay, isCrossfade: true);
                }
                else
                {
                    await _audioEngine.LoadAndPlayAsync(fileToPlay);
                }
                if (myPlayGen != _playGeneration) return;

                double loadedDurationSecs = _audioEngine.TotalDuration.TotalSeconds;
                double effectiveDurationSecs = track.Duration.TotalSeconds > 0
                    ? track.Duration.TotalSeconds
                    : loadedDurationSecs;
                if (effectiveDurationSecs > 0)
                {
                    TotalDurationSeconds = effectiveDurationSecs;
                }
                CurrentPositionSeconds = _audioEngine.CurrentPosition.TotalSeconds;
            }
            finally
            {
                HarmonicAnalysisHelper.SetBackgroundAnalysisPaused(false);
                Interlocked.Decrement(ref _suppressSeekDepth);
            }

            IsPlaying = true;
            _timer.Start();

            if ((track.BaseDecibels == null || Math.Abs(track.BaseDecibels.Value) < 0.01) &&
                Math.Abs(_audioEngine.CurrentNormalizationGainDb) >= 0.05f)
            {
                track.BaseDecibels = Math.Round(_audioEngine.CurrentNormalizationGainDb, 1);
            }
            UpdateCurrentTrackTechnicalInfo();

            double recordDurationSecs = TotalDurationSeconds > 0
                ? TotalDurationSeconds
                : _audioEngine.TotalDuration.TotalSeconds;

            _smtcService?.UpdateMetadata(track, true);
            if (recordStats)
            {
                _ = RecordPlayAndSyncKronatlAsync(track, recordDurationSecs);
                _homeVm?.OnTrackPlayedRealtime(track);
            }

            // Ordenar cola Automix en segundo plano después de iniciar la reproducción para evitar bloqueos al hacer clic
            bool deferredAutomix = false;
            if (contextQueue != null && IsHarmonicAutomix && CurrentQueue != null && CurrentQueueIndex >= 0 && CurrentQueueIndex + 1 < CurrentQueue.Count - 1)
            {
                int startIdxSnapshot = CurrentQueueIndex + 1;
                var upcomingSnapshot = CurrentQueue.Skip(startIdxSnapshot).ToList();
                deferredAutomix = true;

                _ = Task.Run(() =>
                {
                    var sorted = HarmonicAnalysisHelper.SortUpcomingQueueHarmonically(track, upcomingSnapshot);
                    _dispatcherQueue.TryEnqueue(() =>
                    {
                        if (myPlayGen != _playGeneration || !IsHarmonicAutomix || CurrentQueue == null)
                            return;

                        int applyStart = CurrentQueueIndex + 1;
                        for (int i = 0; i < sorted.Count && (applyStart + i) < CurrentQueue.Count; i++)
                        {
                            if (!ReferenceEquals(CurrentQueue[applyStart + i], sorted[i]))
                            {
                                CurrentQueue[applyStart + i] = sorted[i];
                            }
                        }

                        if (applyStart < CurrentQueue.Count)
                        {
                            var nextTrack = CurrentQueue[applyStart];
                            _audioEngine.SetTrackBpmContext(track.Bpm, nextTrack.Bpm);
                            _audioEngine.PrewarmTrackAudioProfile(nextTrack.FilePath);
                            if (IsKaraokeActive)
                            {
                                KaraokeService.PrioritizeTrack(nextTrack);
                            }
                        }
                    });
                });
            }

            // Proactively prioritize next Karaoke separation only when Karaoke Mode is active,
            // while always pre-warming audio normalization/ramp profile for instant Crossfade.
            if (IsKaraokeActive)
            {
                KaraokeService.PrioritizeTrack(track);
                if (!deferredAutomix && CurrentQueue != null && CurrentQueueIndex >= 0 && CurrentQueueIndex + 1 < CurrentQueue.Count)
                {
                    KaraokeService.PrioritizeTrack(CurrentQueue[CurrentQueueIndex + 1]);
                }
            }
            if (!deferredAutomix && CurrentQueue != null && CurrentQueueIndex >= 0 && CurrentQueueIndex + 1 < CurrentQueue.Count)
            {
                _audioEngine.PrewarmTrackAudioProfile(CurrentQueue[CurrentQueueIndex + 1].FilePath);
            }
        }

        private async Task RecordPlayAndSyncKronatlAsync(Track track, double listenedSeconds)
        {
            try
            {
                await _dbService.RecordTrackPlayAsync(track);
                await _kronatlService.RecordPlaybackSessionAsync(track, listenedSeconds, true);

                var allTracks = await _dbService.GetAllTracksAsync();
                bool playlistsUpdated = await _kronatlService.SyncSavedKronatlPlaylistsAsync(allTracks);
                if (playlistsUpdated)
                {
                    await LoadGlobalPlaylistsAsync();
                    if (_playlistsVm != null)
                    {
                        await _playlistsVm.LoadPlaylistsAsync();
                    }
                }
            }
            catch { }
        }

        public async Task PlayNextAsync(bool isCrossfade = false)
        {
            if (CurrentQueue == null || CurrentQueue.Count == 0)
            {
                // If queue is empty, pick a song from library (harmonic if Automix enabled, else random)
                var allLibTracks = await _dbService.GetAllTracksAsync();
                if (allLibTracks.Count > 0)
                {
                    Track? chosen = IsHarmonicAutomix
                        ? HarmonicAnalysisHelper.SelectBestHarmonicNextTrack(CurrentTrack, allLibTracks, _recentAutomixSet, allowTopTierVariety: true)
                        : null;
                    chosen ??= allLibTracks[Random.Shared.Next(allLibTracks.Count)];

                    CurrentQueue = new ObservableCollection<Track> { chosen };
                    CurrentQueueIndex = 0;
                    await PlayTrackAsync(chosen, isCrossfade: isCrossfade);
                }
                return;
            }

            if (IsShuffle)
            {
                if (IsHarmonicAutomix && CurrentQueue.Count > 1)
                {
                    var harmonicShuffle = HarmonicAnalysisHelper.SelectBestHarmonicNextTrack(
                        CurrentTrack, CurrentQueue, _recentAutomixSet, allowTopTierVariety: true);
                    if (harmonicShuffle != null)
                    {
                        int idx = CurrentQueue.IndexOf(harmonicShuffle);
                        if (idx >= 0) CurrentQueueIndex = idx;
                    }
                    else
                    {
                        CurrentQueueIndex = Random.Shared.Next(CurrentQueue.Count);
                    }
                }
                else
                {
                    CurrentQueueIndex = Random.Shared.Next(CurrentQueue.Count);
                }
            }
            else
            {
                // Infinite playback: when reaching the last song in an album/playlist/artist, pick next from library so music never stops
                if (CurrentQueueIndex + 1 >= CurrentQueue.Count)
                {
                    var allLibTracks = await _dbService.GetAllTracksAsync();
                    if (allLibTracks.Count > 0)
                    {
                        Track? nextTrackFromLib = null;
                        if (IsHarmonicAutomix)
                        {
                            nextTrackFromLib = HarmonicAnalysisHelper.SelectBestHarmonicNextTrack(
                                CurrentTrack, allLibTracks, _recentAutomixSet, allowTopTierVariety: true);
                        }

                        if (nextTrackFromLib == null)
                        {
                            var candidates = allLibTracks.Where(t => t.FilePath != CurrentTrack?.FilePath).ToList();
                            if (candidates.Count == 0) candidates = allLibTracks;
                            nextTrackFromLib = candidates[Random.Shared.Next(candidates.Count)];
                        }

                        CurrentQueue.Add(nextTrackFromLib);
                        CurrentQueueIndex = CurrentQueue.Count - 1;
                    }
                    else
                    {
                        CurrentQueueIndex = 0;
                    }
                }
                else
                {
                    if (IsHarmonicAutomix && CurrentQueueIndex + 1 < CurrentQueue.Count)
                    {
                        var upcomingCandidates = CurrentQueue.Skip(CurrentQueueIndex + 1).ToList();
                        var bestUpcoming = HarmonicAnalysisHelper.SelectBestHarmonicNextTrack(
                            CurrentTrack, upcomingCandidates, _recentAutomixSet, allowTopTierVariety: false);

                        if (bestUpcoming != null)
                        {
                            int bestIdx = CurrentQueue.IndexOf(bestUpcoming);
                            int nextSlot = CurrentQueueIndex + 1;
                            if (bestIdx > nextSlot)
                            {
                                CurrentQueue.Move(bestIdx, nextSlot);
                            }
                        }
                    }

                    CurrentQueueIndex++;
                }
            }

            if (CurrentQueueIndex >= 0 && CurrentQueueIndex < CurrentQueue.Count)
            {
                var nextTrack = CurrentQueue[CurrentQueueIndex];
                await PlayTrackAsync(nextTrack, isCrossfade: isCrossfade);
            }
        }

        public void AddTrackNext(Track track)
        {
            if (track == null) return;
            int insertIndex = CurrentQueueIndex >= 0 && CurrentQueueIndex < CurrentQueue.Count
                ? CurrentQueueIndex + 1
                : CurrentQueue.Count;
            CurrentQueue.Insert(insertIndex, track);
            if (insertIndex == CurrentQueueIndex + 1)
            {
                if (CurrentTrack != null)
                {
                    _audioEngine.SetTrackBpmContext(CurrentTrack.Bpm, track.Bpm);
                }
                _audioEngine.PrewarmTrackAudioProfile(track.FilePath);
            }
        }

        public void AddTrackToQueue(Track track)
        {
            if (track == null) return;
            CurrentQueue.Add(track);
            if (CurrentTrack == null)
            {
                _ = PlayTrackAsync(track);
            }
        }

        public void RemoveTrackFromQueue(Track track)
        {
            if (track == null) return;
            CurrentQueue.Remove(track);
            SyncQueueAfterReorder();
        }

        public void ClearQueue()
        {
            var cur = CurrentTrack;
            CurrentQueue.Clear();
            if (cur != null)
            {
                CurrentQueue.Add(cur);
                CurrentQueueIndex = 0;
            }
            else
            {
                CurrentQueueIndex = -1;
            }
        }

        public void SyncQueueAfterReorder()
        {
            if (CurrentTrack != null)
            {
                CurrentQueueIndex = CurrentQueue.IndexOf(CurrentTrack);
            }
            else
            {
                CurrentQueueIndex = -1;
            }
        }

        public async Task PlayPreviousAsync()
        {
            if (CurrentQueue == null || CurrentQueue.Count == 0) return;

            // If more than 3 seconds elapsed, restart current song
            if (CurrentPositionSeconds > 3.0 && CurrentTrack != null)
            {
                SeekTo(0);
                return;
            }

            CurrentQueueIndex--;
            if (CurrentQueueIndex < 0)
            {
                CurrentQueueIndex = CurrentQueue.Count - 1;
            }

            var prevTrack = CurrentQueue[CurrentQueueIndex];
            await PlayTrackAsync(prevTrack);
        }

        public void SeekTo(double seconds)
        {
            CurrentPositionSeconds = seconds;
            _audioEngine.SetPosition(TimeSpan.FromSeconds(seconds));
            if (IsLyricsVisible && CurrentLyricsLines.Count > 0)
            {
                UpdateActiveLyric();
            }
        }

        private async Task UpdateLikeStateAsync()
        {
            if (_currentTrack != null)
            {
                IsCurrentTrackLiked = await _dbService.IsTrackInPlaylistAsync("Yollotl", _currentTrack);
            }
            else
            {
                IsCurrentTrackLiked = false;
            }
        }

        public async Task ScanLibraryFolderAsync(string folderPath)
        {
            bool hadExistingLibrary = (await _dbService.GetAllTracksAsync()).Count > 0;
            if (!hadExistingLibrary)
            {
                IsScanning = true;
                ScanStatusText = "Buscando canciones...";
            }

            var progress = new Progress<(int current, int total, string file)>(p =>
            {
                if (!IsScanning) IsScanning = true;
                ScanStatusText = string.IsNullOrEmpty(p.file)
                    ? $"Finalizando ({p.total} canciones)..."
                    : $"Indexando ({p.current}/{p.total}): {p.file}";
            });

            var (_, hasChanges) = await _libService.ScanFolderWithStatusAsync(folderPath, progress);

            var settings = _settingsService.LoadSettings();
            if (!string.Equals(settings.MusicFolderPath, folderPath, StringComparison.OrdinalIgnoreCase))
            {
                settings.MusicFolderPath = folderPath;
                _settingsService.SaveSettings(settings);
            }

            IsScanning = false;
            ScanStatusText = string.Empty;

            if (hasChanges)
            {
                var refreshTasks = new List<Task> { LoadGlobalPlaylistsAsync() };
                if (_libraryVm != null) refreshTasks.Add(_libraryVm.LoadLibraryAsync());
                if (_homeVm != null) refreshTasks.Add(_homeVm.LoadSuggestionsAsync());
                if (_albumsVm != null) refreshTasks.Add(_albumsVm.LoadAlbumsAsync());
                if (_artistsVm != null) refreshTasks.Add(_artistsVm.LoadArtistsAsync());
                if (_playlistsVm != null) refreshTasks.Add(_playlistsVm.LoadPlaylistsAsync());
                await Task.WhenAll(refreshTasks);
            }

            _ = Task.Run(async () =>
            {
                var allTracks = await _dbService.GetAllTracksAsync();
                HarmonicAnalysisHelper.EnqueueTracksForAnalysis(allTracks, _dbService, _dispatcherQueue);
            });
        }

        public void NotifyArtistPhotoChanged(string artistName, string photoPath)
        {
            Helpers.ImageHelper.InvalidateCache(photoPath);
            _dispatcherQueue.TryEnqueue(() =>
            {
                _artistsVm?.NotifyArtistPhotoChanged(artistName, photoPath);
            });
        }

        public void NotifyLyricsChanged(Track track)
        {
            if (track == null) return;
            _dispatcherQueue.TryEnqueue(async () =>
            {
                if (IsSameTrackReference(CurrentTrack, track))
                {
                    await LoadLyricsForCurrentTrackAsync();
                }
            });
        }

        public void NotifyTrackMetadataChanged(Track updatedTrack, bool lyricsUpdated = false)
        {
            if (updatedTrack == null) return;
            NotifyTracksMetadataChanged(new[] { updatedTrack }, lyricsUpdated);
        }

        public void NotifyTracksMetadataChanged(IEnumerable<Track> updatedTracks, bool lyricsUpdated = false)
        {
            var updates = updatedTracks?.Where(t => t != null).ToList();
            if (updates == null || updates.Count == 0) return;

            foreach (var track in updates)
            {
                Helpers.ImageHelper.InvalidateCache(track.CoverImagePath);
            }

            _dispatcherQueue.TryEnqueue(async () =>
            {
                foreach (var updatedTrack in updates)
                {
                    // 1. CurrentTrack (Now Playing Bar, Overlay, Background Blur)
                    if (IsSameTrackReference(CurrentTrack, updatedTrack))
                    {
                        string? previousCover = CurrentTrack!.CoverImagePath;
                        if (!string.IsNullOrEmpty(previousCover) &&
                            !string.Equals(previousCover, updatedTrack.CoverImagePath, StringComparison.OrdinalIgnoreCase))
                        {
                            Helpers.ImageHelper.InvalidateCache(previousCover);
                        }
                        if (!string.IsNullOrEmpty(updatedTrack.CoverImagePath))
                        {
                            Helpers.ImageHelper.InvalidateCache(updatedTrack.CoverImagePath);
                        }

                        bool coverChanged = !string.IsNullOrEmpty(updatedTrack.CoverImagePath)
                            || !string.IsNullOrEmpty(previousCover);
                        ApplyTrackMetadata(CurrentTrack!, updatedTrack);

                        if (coverChanged)
                        {
                            await UpdateBlurredCoverAsync(CurrentTrack!);
                        }

                        OnPropertyChanged(nameof(CurrentTrack));
                        UpdateCurrentTrackTechnicalInfo();
                        _smtcService?.UpdateMetadata(CurrentTrack!, IsPlaying);

                        if (lyricsUpdated)
                        {
                            await LoadLyricsForCurrentTrackAsync();
                        }
                    }

                    // 2. Update in CurrentQueue
                    foreach (var qTrack in CurrentQueue)
                    {
                        if (IsSameTrackReference(qTrack, updatedTrack))
                        {
                            ApplyTrackMetadata(qTrack, updatedTrack);
                        }
                    }

                    // 3. Update Home ViewModel real-time
                    _homeVm?.NotifyTrackMetadataChanged(updatedTrack);
                }

                // 4. Reload other active/cached views once after all updates
                if (_libraryVm != null) await _libraryVm.LoadLibraryAsync();
                if (_albumsVm != null) await _albumsVm.LoadAlbumsAsync();
                if (_artistsVm != null) await _artistsVm.LoadArtistsAsync();
                if (_playlistsVm != null) await _playlistsVm.LoadPlaylistsAsync();
                if (_kronatlVm != null) await _kronatlVm.LoadSeasonsAsync(silent: true);

                // 5. If viewing detail views, refresh them too
                if (CurrentView is AlbumDetailViewModel adVm)
                {
                    await adVm.LoadAlbumDetailsAsync();
                    if (adVm.Tracks.Count == 0)
                    {
                        var targetUpdate = updates.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u.Album));
                        if (targetUpdate != null)
                        {
                            NavigateToAlbum(targetUpdate.Album, targetUpdate.AlbumArtist);
                        }
                        else
                        {
                            NavigateToAlbums();
                        }
                    }
                }
                else if (CurrentView is ArtistDetailViewModel artVm)
                {
                    await artVm.LoadArtistDetailsAsync();
                    if (artVm.TotalSongs == 0)
                    {
                        NavigateToArtists();
                    }
                }
                else if (CurrentView is PlaylistDetailViewModel pdVm)
                {
                    await pdVm.RefreshDetailsAsync();
                }
            });
        }

        private static bool IsSameTrackReference(Track? target, Track source)
        {
            if (target == null) return false;
            if (!string.IsNullOrEmpty(target.FilePath) && !string.IsNullOrEmpty(source.FilePath))
            {
                return target.FilePath.Equals(source.FilePath, StringComparison.OrdinalIgnoreCase);
            }
            return target.Id == source.Id;
        }

        private static void ApplyTrackMetadata(Track target, Track source)
        {
            target.Title = source.Title;
            target.Artist = source.Artist;
            target.AlbumArtist = source.AlbumArtist;
            target.Album = source.Album;
            target.Genre = source.Genre;
            target.Year = source.Year;
            target.TrackNumber = source.TrackNumber;
            target.Disc = source.Disc;
            target.ReleaseType = source.RawReleaseType;
            target.Bpm = source.Bpm;
            target.CamelotKey = source.CamelotKey;
            target.CoverImagePath = source.CoverImagePath;
            target.FileSize = source.FileSize;
            target.LastWriteTimeUtcTicks = source.LastWriteTimeUtcTicks;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

