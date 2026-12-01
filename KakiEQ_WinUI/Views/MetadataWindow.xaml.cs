using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Storage.Pickers;
using WinRT.Interop;
using ManagedBass;
using KakiEQ_WinUI.Models;
using KakiEQ_WinUI.Services.Audio;
using KakiEQ_WinUI.ViewModels;

namespace KakiEQ_WinUI.Views
{
    public sealed partial class MetadataWindow : Window
    {
        private List<Track> _allTracks = new();
        private Track? _selectedTrack;
        private string? _pendingNewCoverPath;
        private string? _loadedLyrics;
        private AppWindow? _appWindow;
        public bool AllowClose { get; set; } = false;

        // Album mode batch editing fields
        private bool _isAlbumMode = false;
        private List<AlbumItem> _allAlbumItems = new();
        private AlbumItem? _selectedAlbum;
        private string? _pendingNewAlbumCoverPath;

        // LRC Preview playback fields
        private int _lrcStream = 0;
        private DispatcherQueueTimer? _lrcTimer;
        private List<LrcLine> _activeLrcLines = new();
        private ContentDialog? _activeDialog;
        private CancellationTokenSource? _harmonicBatchCts;
        private CancellationTokenSource? _trackLoadCts;
        private bool _isHarmonicBatchRunning = false;
        private bool _isSelectedTrackTagsLoaded = false;
        private string _loadedYear = string.Empty;
        private string _loadedTrackNum = string.Empty;
        private string _loadedDisc = string.Empty;
        private string _loadedGenre = string.Empty;
        private string _loadedComposer = string.Empty;
        private string _loadedAlbumArtist = string.Empty;
        private string _loadedReleaseType = string.Empty;
        private double _loadedBpm = 0;
        private string _loadedCamelot = string.Empty;

        public MetadataWindow(Track? trackToSelect = null)
        {
            InitializeComponent();

            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBarBorder);

            ConfigureWindow();
            UpdateModeTabVisuals();
            this.Closed += (s, e) =>
            {
                StopLrcPlayback();
                _harmonicBatchCts?.Cancel();
                _trackLoadCts?.Cancel();
            };
        }

        public void ShowWindow(Track? trackToSelect = null)
        {
            var vm = MainViewModel.Instance;
            if (vm != null && Content is FrameworkElement fe)
            {
                fe.RequestedTheme = vm.IsLightTheme ? ElementTheme.Light : ElementTheme.Dark;
            }

            if (trackToSelect != null && _isAlbumMode)
            {
                _isAlbumMode = false;
                UpdateModeTabVisuals();
                AlbumsContainerGrid.Visibility = Visibility.Collapsed;
                TracksContainerGrid.Visibility = Visibility.Visible;
                SyncLeftPanelVisibility();
            }

            if (trackToSelect != null && !string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
            }

            _appWindow?.Show();
            Activate();
            if (Content is FrameworkElement rootEl)
            {
                Helpers.FluidAnimationHelper.PlayPageEntranceAnimation(rootEl);
            }

            // Ejecutar en prioridad Normal inmediatamente tras mostrar el frame para apertura instantánea a 120 FPS
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                _ = LoadTracksAsync(trackToSelect);
            });
        }

        private void ConfigureWindow()
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            WindowId windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            _appWindow = AppWindow.GetFromWindowId(windowId);
            if (_appWindow != null)
            {
                _appWindow.Resize(new SizeInt32(1100, 740));
                _appWindow.Closing += (s, args) =>
                {
                    if (!AllowClose)
                    {
                        args.Cancel = true;
                        StopLrcPlayback();
                        if (LrcGeneratorOverlay != null) LrcGeneratorOverlay.Visibility = Visibility.Collapsed;
                        try { _activeDialog?.Hide(); } catch { }
                        _appWindow.Hide();
                    }
                };
                
                string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Kaki_Oficial_Blanco.ico");
                if (File.Exists(iconPath))
                {
                    _appWindow.SetIcon(iconPath);
                }

                var titleBar = _appWindow.TitleBar;
                if (titleBar != null)
                {
                    titleBar.ButtonBackgroundColor = Colors.Transparent;
                    titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
                }
            }

            // Sync theme
            var vm = MainViewModel.Instance;
            if (vm != null && Content is FrameworkElement fe)
            {
                fe.RequestedTheme = vm.IsLightTheme ? ElementTheme.Light : ElementTheme.Dark;
            }
        }

        private async Task LoadTracksAsync(Track? initialTrack = null)
        {
            if (_isHarmonicBatchRunning && _allTracks.Count > 0)
            {
                if (initialTrack != null && !_isAlbumMode)
                {
                    var match = _allTracks.FirstOrDefault(t => t.FilePath.Equals(initialTrack.FilePath, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        TracksListView.SelectedItem = match;
                        TracksListView.ScrollIntoView(match);
                    }
                }
                return;
            }

            var vm = MainViewModel.Instance;
            if (vm != null)
            {
                // Reuse in-memory tracks if already loaded, otherwise query SQLite on background thread
                if (vm.LibraryVm.AllTracks.Count > 0)
                {
                    _allTracks = vm.LibraryVm.AllTracks.ToList();
                }
                else
                {
                    _allTracks = await Task.Run(() => vm.DbService.GetAllTracksAsync());
                }

                // Assign display indexes without redundant PropertyChanged notifications
                for (int i = 0; i < _allTracks.Count; i++)
                {
                    if (_allTracks[i].DisplayIndex != i + 1)
                    {
                        _allTracks[i].DisplayIndex = i + 1;
                    }
                }

                BuildAlbumItemsList();

                if (_isAlbumMode)
                {
                    FilterAndDisplayAlbums();
                    if (_selectedAlbum == null && _allAlbumItems.Count > 0)
                    {
                        AlbumsListView.SelectedIndex = 0;
                    }
                    else if (_selectedAlbum != null)
                    {
                        AlbumsListView.SelectedItem = _selectedAlbum;
                        AlbumsListView.ScrollIntoView(_selectedAlbum);
                        LoadAlbumDetails(_selectedAlbum);
                    }
                }
                else
                {
                    FilterAndDisplayTracks();

                    if (initialTrack != null)
                    {
                        var match = _allTracks.FirstOrDefault(t => t.FilePath.Equals(initialTrack.FilePath, StringComparison.OrdinalIgnoreCase));
                        if (match != null)
                        {
                            TracksListView.SelectedItem = match;
                            TracksListView.ScrollIntoView(match);
                        }
                    }
                    else if (_selectedTrack != null)
                    {
                        var match = _allTracks.FirstOrDefault(t => t.FilePath.Equals(_selectedTrack.FilePath, StringComparison.OrdinalIgnoreCase));
                        if (match != null)
                        {
                            TracksListView.SelectedItem = match;
                            LoadTrackDetails(match);
                        }
                    }
                    else if (TracksListView.SelectedItem == null && _allTracks.Count > 0)
                    {
                        TracksListView.SelectedIndex = 0;
                    }
                }

                _ = RefreshLibraryMissingMetadataStateAsync();
            }
        }

        private void BuildAlbumItemsList()
        {
            _allAlbumItems = Helpers.AlbumHelper.BuildAlbumItems(_allTracks);
            ResyncSelectedAlbumAfterRebuild();
        }

        private void ResyncSelectedAlbumAfterRebuild()
        {
            if (_selectedAlbum == null) return;

            var refreshed = Helpers.AlbumHelper.FindAlbumItem(_allAlbumItems, _selectedAlbum.Title, _selectedAlbum.Artist);
            if (refreshed != null)
            {
                _selectedAlbum = refreshed;
            }
            else
            {
                _selectedAlbum = null;
            }
        }

        private void TabSongsMode_Click(object sender, RoutedEventArgs e)
        {
            SwitchToMode(false);
        }

        private void TabAlbumsMode_Click(object sender, RoutedEventArgs e)
        {
            SwitchToMode(true);
        }

        private void SwitchToMode(bool albumMode)
        {
            _isAlbumMode = albumMode;
            _pendingNewCoverPath = null;
            _pendingNewAlbumCoverPath = null;
            UpdateModeTabVisuals();
            SyncLeftPanelVisibility();

            if (_isAlbumMode)
            {
                TracksContainerGrid.Visibility = Visibility.Collapsed;
                AlbumsContainerGrid.Visibility = Visibility.Visible;
                Helpers.FluidAnimationHelper.PlayPageEntranceAnimation(AlbumsContainerGrid);

                FilterAndDisplayAlbums();

                if (_selectedAlbum == null && _allAlbumItems.Count > 0)
                {
                    AlbumsListView.SelectedIndex = 0;
                }
                else if (_selectedAlbum != null)
                {
                    AlbumsListView.SelectedItem = _selectedAlbum;
                    AlbumsListView.ScrollIntoView(_selectedAlbum);
                    LoadAlbumDetails(_selectedAlbum);
                }
            }
            else
            {
                AlbumsContainerGrid.Visibility = Visibility.Collapsed;
                TracksContainerGrid.Visibility = Visibility.Visible;
                Helpers.FluidAnimationHelper.PlayPageEntranceAnimation(TracksContainerGrid);

                FilterAndDisplayTracks();

                if (_selectedTrack == null && _allTracks.Count > 0)
                {
                    TracksListView.SelectedIndex = 0;
                }
                else if (_selectedTrack != null)
                {
                    TracksListView.SelectedItem = _selectedTrack;
                    TracksListView.ScrollIntoView(_selectedTrack);
                    LoadTrackDetails(_selectedTrack);
                }
            }
        }

        private void SyncLeftPanelVisibility(bool isEditingTrack = false, bool isEditingAlbum = false)
        {
            if (_isAlbumMode)
            {
                ReadOnlyPanel.Visibility = Visibility.Collapsed;
                EditModePanel.Visibility = Visibility.Collapsed;
                AlbumReadOnlyPanel.Visibility = isEditingAlbum ? Visibility.Collapsed : Visibility.Visible;
                AlbumEditModePanel.Visibility = isEditingAlbum ? Visibility.Visible : Visibility.Collapsed;
                ChangeCoverButton.Visibility = isEditingAlbum ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                AlbumReadOnlyPanel.Visibility = Visibility.Collapsed;
                AlbumEditModePanel.Visibility = Visibility.Collapsed;
                ReadOnlyPanel.Visibility = isEditingTrack ? Visibility.Collapsed : Visibility.Visible;
                EditModePanel.Visibility = isEditingTrack ? Visibility.Visible : Visibility.Collapsed;
                ChangeCoverButton.Visibility = isEditingTrack ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void UpdateModeTabVisuals()
        {
            ApplyTabButtonStyle(TabSongsModeBtn, !_isAlbumMode);
            ApplyTabButtonStyle(TabAlbumsModeBtn, _isAlbumMode);
        }

        private void ApplyTabButtonStyle(Button? btn, bool isActive)
        {
            if (btn == null) return;
            if (isActive)
            {
                if (Application.Current.Resources.TryGetValue("AppAccent", out object? accent) && accent is Microsoft.UI.Xaml.Media.Brush accentBrush)
                {
                    btn.Background = accentBrush;
                }
                else
                {
                    btn.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 187, 134, 252));
                }

                var darkBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 18, 18, 18));
                if (btn.Content is StackPanel sp)
                {
                    foreach (var child in sp.Children)
                    {
                        if (child is TextBlock tb) tb.Foreground = darkBrush;
                        if (child is FontIcon fi) fi.Foreground = darkBrush;
                    }
                }
            }
            else
            {
                btn.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.Transparent);
                if (Application.Current.Resources.TryGetValue("AppTextSecondary", out object? textSec) && textSec is Microsoft.UI.Xaml.Media.Brush textSecBrush)
                {
                    if (btn.Content is StackPanel sp)
                    {
                        foreach (var child in sp.Children)
                        {
                            if (child is TextBlock tb) tb.Foreground = textSecBrush;
                            if (child is FontIcon fi) fi.Foreground = textSecBrush;
                        }
                    }
                }
            }
        }

        private void FilterAndDisplayTracks(bool forceListRefresh = false)
        {
            string query = SearchBox.Text?.Trim() ?? string.Empty;
            List<Track> filtered;

            if (string.IsNullOrEmpty(query))
            {
                filtered = _allTracks;
            }
            else
            {
                filtered = _allTracks.Where(t =>
                    (t.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                    (t.Artist?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                    (t.Album?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                    (!string.IsNullOrEmpty(t.FilePath) && Path.GetFileName(t.FilePath).Contains(query, StringComparison.OrdinalIgnoreCase))
                ).ToList();
            }

            if (forceListRefresh && ReferenceEquals(TracksListView.ItemsSource, filtered))
            {
                TracksListView.ItemsSource = null;
            }
            TracksListView.ItemsSource = filtered;
            FileCountLabel.Text = $"{filtered.Count} canciones";
        }

        private void FilterAndDisplayAlbums(bool forceListRefresh = false)
        {
            string query = SearchBox.Text?.Trim() ?? string.Empty;
            List<AlbumItem> filtered;

            if (string.IsNullOrEmpty(query))
            {
                filtered = _allAlbumItems;
            }
            else
            {
                filtered = _allAlbumItems.Where(a =>
                    (a.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                    (a.Artist?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                    (a.ReleaseType?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                ).ToList();
            }

            if (forceListRefresh && ReferenceEquals(AlbumsListView.ItemsSource, filtered))
            {
                AlbumsListView.ItemsSource = null;
            }
            AlbumsListView.ItemsSource = filtered;
            FileCountLabel.Text = $"{filtered.Count} {(filtered.Count == 1 ? "álbum" : "álbumes")}";
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isAlbumMode)
            {
                FilterAndDisplayAlbums();
            }
            else
            {
                FilterAndDisplayTracks();
            }
        }

        private void TracksListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TracksListView.SelectedItem is Track track)
            {
                LoadTrackDetails(track);
            }
            else if (!_isAlbumMode && TracksListView.Items.Count == 0)
            {
                ClearTrackDisplay();
            }
        }

        private void ClearTrackDisplay()
        {
            _trackLoadCts?.Cancel();
            _selectedTrack = null;
            _isSelectedTrackTagsLoaded = false;
            _loadedLyrics = null;
            _loadedYear = _loadedTrackNum = _loadedDisc = _loadedGenre = _loadedComposer = _loadedAlbumArtist = _loadedCamelot = _loadedReleaseType = string.Empty;
            _loadedBpm = 0;
            EditLyricsBox.Text = string.Empty;
            LrcRawTextBox.Text = string.Empty;
            _activeLrcLines = new List<LrcLine>();
            LrcLinesListView.ItemsSource = null;
            CancelEdit();
            CoverImageDisplay.Source = null;
            DisplayTitleText.Text = "Sin resultados";
            DisplayArtistText.Text = "-";
            DisplayAlbumText.Text = "-";
            DisplayPathText.Text = "-";
            DisplayYearText.Text = "-";
            DisplayTrackNumberText.Text = "-";
            DisplayDiscText.Text = "-";
            DisplayGenreText.Text = "-";
            DisplayReleaseTypeText.Text = "-";
            DisplayHarmonicText.Text = "-";
            DisplayComposerText.Text = "-";
            DisplayAlbumArtistText.Text = "-";
            DisplayLyricsStatusText.Text = "Sin letra sincronizada";
            CamelotTopBadge.Visibility = Visibility.Collapsed;
            EmbedMissingMetadataButton.Visibility = Visibility.Collapsed;
        }

        private void LoadTrackDetails(Track track)
        {
            var prevCts = _trackLoadCts;
            _trackLoadCts = new CancellationTokenSource();
            try { prevCts?.Cancel(); } catch { }
            try { prevCts?.Dispose(); } catch { }
            var ct = _trackLoadCts.Token;

            _selectedTrack = track;
            if (_isAlbumMode) return;

            _pendingNewCoverPath = null;
            _isSelectedTrackTagsLoaded = false;
            _loadedLyrics = null;
            EditLyricsBox.Text = string.Empty;
            LrcRawTextBox.Text = string.Empty;
            _activeLrcLines = new List<LrcLine>();
            LrcLinesListView.ItemsSource = null;

            CancelEdit();

            DisplayTitleText.Text = track.Title;
            DisplayArtistText.Text = track.Artist;
            DisplayAlbumText.Text = track.Album;
            DisplayPathText.Text = track.FilePath;

            // Sincronizar de inmediato en memoria para evitar campos vacíos o valores de la pista anterior
            _loadedYear = track.Year > 0 ? track.Year.ToString() : string.Empty;
            _loadedTrackNum = track.TrackNumber > 0 ? track.TrackNumber.ToString() : string.Empty;
            _loadedDisc = !string.IsNullOrWhiteSpace(track.Disc) ? track.Disc : string.Empty;
            _loadedGenre = (!string.IsNullOrWhiteSpace(track.Genre) && !track.Genre.Equals("Unknown Genre", StringComparison.OrdinalIgnoreCase))
                ? track.Genre
                : string.Empty;
            _loadedAlbumArtist = !string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.AlbumArtist : string.Empty;
            _loadedComposer = string.Empty;
            _loadedBpm = track.Bpm;
            _loadedCamelot = track.CamelotKey ?? string.Empty;
            _loadedReleaseType = track.ReleaseTypeFormatted;

            DisplayYearText.Text = !string.IsNullOrEmpty(_loadedYear) ? _loadedYear : "-";
            DisplayTrackNumberText.Text = !string.IsNullOrEmpty(_loadedTrackNum) ? _loadedTrackNum : "-";
            DisplayDiscText.Text = !string.IsNullOrEmpty(_loadedDisc) ? _loadedDisc : "-";
            DisplayReleaseTypeText.Text = _loadedReleaseType;
            DisplayGenreText.Text = !string.IsNullOrEmpty(_loadedGenre) ? _loadedGenre : "-";
            DisplayAlbumArtistText.Text = !string.IsNullOrEmpty(_loadedAlbumArtist) ? _loadedAlbumArtist : "-";
            DisplayComposerText.Text = "-";

            string initialNormKey = Helpers.CamelotColorConverter.NormalizeCamelotKey(track.CamelotKey);
            UpdateHarmonicUiDisplay(track.Bpm, initialNormKey, track.HasUnembeddedMetadata);
            EmbedMissingMetadataButton.Visibility = track.HasUnembeddedMetadata ? Visibility.Visible : Visibility.Collapsed;

            string ext = Path.GetExtension(track.FilePath).TrimStart('.').ToUpperInvariant();
            FormatText.Text = ext;
            DisplayLyricsStatusText.Text = "Cargando letra...";

            // Fast non-blocking cover preview from cached cover file if available
            string? coverPath = track.CoverImagePath;
            bool hasCachedCover = !string.IsNullOrEmpty(coverPath) && File.Exists(coverPath);
            if (hasCachedCover && coverPath != null)
            {
                try
                {
                    CoverImageDisplay.Source = Helpers.ImageHelper.LoadBitmapSync(coverPath);
                }
                catch
                {
                    CoverImageDisplay.Source = null;
                }
            }
            else
            {
                CoverImageDisplay.Source = null;
            }

            // Lectura única y ligera en segundo plano para la pista seleccionada (cancelable al cambiar rápido)
            string filePath = track.FilePath;
            _ = Task.Run(async () =>
            {
                if (ct.IsCancellationRequested) return;

                string titleVal = track.Title;
                string artistVal = track.Artist;
                string albumVal = track.Album;
                string releaseTypeVal = track.ReleaseTypeFormatted;
                string yearVal = _loadedYear;
                string trackNumVal = _loadedTrackNum;
                string discVal = _loadedDisc;
                string genreVal = _loadedGenre;
                string composerVal = string.Empty;
                string albumArtistVal = _loadedAlbumArtist;
                string tagTypesText = "ID3v2 / Metadata";
                double detectedBpm = track.Bpm;
                string detectedCamelot = track.CamelotKey ?? string.Empty;
                double fileTagBpm = 0;
                string fileTagCamelot = string.Empty;
                bool hasMissingInFile = track.HasUnembeddedMetadata;
                byte[]? embeddedCoverBytes = null;

                try
                {
                    if (File.Exists(filePath))
                    {
                        using var tfile = TagLib.File.Create(filePath);
                        if (ct.IsCancellationRequested) return;
                        var tag = tfile.Tag;

                        if (!string.IsNullOrWhiteSpace(tag.Title))
                            titleVal = tag.Title.Trim();
                        string extractedArtists = Helpers.ArtistHelper.GetArtistsFromTag(tag);
                        if (!string.IsNullOrWhiteSpace(extractedArtists) && !extractedArtists.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase))
                            artistVal = extractedArtists;
                        if (!string.IsNullOrWhiteSpace(tag.Album))
                            albumVal = tag.Album.Trim();
                        string tagRelType = Helpers.ReleaseTypeHelper.GetReleaseTypeFromTag(tfile);
                        if (!string.IsNullOrEmpty(tagRelType))
                            releaseTypeVal = tagRelType;

                        if (tag.Year > 0) yearVal = tag.Year.ToString();
                        if (tag.Track > 0) trackNumVal = tag.Track.ToString();

                        string extractedDisc = Helpers.DiscMetadataHelper.GetDiscFromTag(tfile);
                        if (!string.IsNullOrWhiteSpace(extractedDisc))
                            discVal = extractedDisc;

                        if (!string.IsNullOrWhiteSpace(tag.FirstGenre))
                            genreVal = tag.FirstGenre.Trim();

                        composerVal = string.IsNullOrWhiteSpace(tag.FirstComposer) ? string.Empty : tag.FirstComposer.Trim();

                        string fileAlbumArtist = Helpers.ArtistHelper.GetAlbumArtistsFromFile(tfile);
                        if (!string.IsNullOrWhiteSpace(fileAlbumArtist))
                            albumArtistVal = fileAlbumArtist;

                        tagTypesText = tfile.TagTypes.ToString().Replace(", ", " • ");

                        var (tagBpm, tagKey) = Helpers.HarmonicAnalysisHelper.ExtractHarmonicMetadataFromTag(tfile);
                        fileTagBpm = tagBpm;
                        fileTagCamelot = tagKey;

                        bool preferDbHarmonic = track.HasUnembeddedMetadata && (track.Bpm > 0 || !string.IsNullOrEmpty(track.CamelotKey));
                        if (!preferDbHarmonic)
                        {
                            if (tagBpm > 0) detectedBpm = tagBpm;
                            if (!string.IsNullOrEmpty(tagKey)) detectedCamelot = tagKey;
                        }

                        hasMissingInFile = HasDatabaseMetadataMissingInFile(track, tfile);

                        if (!hasCachedCover && tag.Pictures.Length > 0)
                        {
                            embeddedCoverBytes = Helpers.ImageHelper.EnsureDisplayableBytes(tag.Pictures[0].Data.Data);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error reading tags: {ex.Message}");
                }

                if (ct.IsCancellationRequested) return;
                var lrc = await LrcService.LoadRawLrcForTrackAsync(track);
                if (ct.IsCancellationRequested) return;

                // Actualizar inmediatamente la interfaz con las etiquetas leídas (sin esperar DSP)
                DispatcherQueue.TryEnqueue(async () =>
                {
                    if (ct.IsCancellationRequested || _isAlbumMode || !ReferenceEquals(_selectedTrack, track))
                        return;

                    track.HasUnembeddedMetadata = hasMissingInFile;
                    if (detectedBpm > 0) track.Bpm = detectedBpm;
                    if (!string.IsNullOrEmpty(detectedCamelot)) track.CamelotKey = detectedCamelot;

                    _loadedYear = yearVal;
                    _loadedTrackNum = trackNumVal;
                    _loadedDisc = discVal;
                    _loadedGenre = genreVal;
                    _loadedComposer = composerVal;
                    _loadedAlbumArtist = albumArtistVal;
                    _loadedBpm = detectedBpm;
                    _loadedCamelot = detectedCamelot ?? string.Empty;
                    _loadedReleaseType = releaseTypeVal;
                    _loadedLyrics = lrc;
                    _isSelectedTrackTagsLoaded = true;

                    DisplayTitleText.Text = titleVal;
                    DisplayArtistText.Text = artistVal;
                    DisplayAlbumText.Text = albumVal;
                    DisplayReleaseTypeText.Text = releaseTypeVal;
                    DisplayYearText.Text = !string.IsNullOrEmpty(yearVal) ? yearVal : "-";
                    DisplayTrackNumberText.Text = !string.IsNullOrEmpty(trackNumVal) ? trackNumVal : "-";
                    DisplayDiscText.Text = !string.IsNullOrEmpty(discVal) ? discVal : "-";
                    DisplayGenreText.Text = !string.IsNullOrEmpty(genreVal) ? genreVal : "-";
                    DisplayComposerText.Text = !string.IsNullOrEmpty(composerVal) ? composerVal : "-";
                    DisplayAlbumArtistText.Text = !string.IsNullOrEmpty(albumArtistVal) ? albumArtistVal : "-";
                    TagTypeText.Text = tagTypesText;

                    // Si el usuario abrió Modo Edición antes de terminar esta carga, completar campos aún vacíos
                    if (EditModePanel.Visibility == Visibility.Visible)
                    {
                        if (string.IsNullOrEmpty(EditComposerBox.Text) && !string.IsNullOrEmpty(composerVal))
                            EditComposerBox.Text = composerVal;
                        if (string.IsNullOrEmpty(EditAlbumArtistBox.Text) && !string.IsNullOrEmpty(albumArtistVal))
                            EditAlbumArtistBox.Text = albumArtistVal;
                        if (string.IsNullOrEmpty(EditDiscBox.Text) && !string.IsNullOrEmpty(discVal))
                            EditDiscBox.Text = discVal;
                        if (string.IsNullOrEmpty(EditGenreBox.Text) && !string.IsNullOrEmpty(genreVal))
                            EditGenreBox.Text = genreVal;
                        if (string.IsNullOrEmpty(EditYearBox.Text) && !string.IsNullOrEmpty(yearVal))
                            EditYearBox.Text = yearVal;
                        if (string.IsNullOrEmpty(EditTrackBox.Text) && !string.IsNullOrEmpty(trackNumVal))
                            EditTrackBox.Text = trackNumVal;
                        if (string.IsNullOrEmpty(EditLyricsBox.Text) && !string.IsNullOrEmpty(lrc))
                            EditLyricsBox.Text = lrc;
                    }

                    string normKey = Helpers.CamelotColorConverter.NormalizeCamelotKey(detectedCamelot);
                    bool harmonicOnlyInDb = (detectedBpm > 0 && (fileTagBpm <= 0 || Math.Abs(detectedBpm - fileTagBpm) >= 1.0))
                                         || (!string.IsNullOrEmpty(normKey) && (string.IsNullOrEmpty(fileTagCamelot) || !string.Equals(normKey, fileTagCamelot, StringComparison.OrdinalIgnoreCase)));
                    UpdateHarmonicUiDisplay(detectedBpm, normKey, harmonicOnlyInDb);
                    EmbedMissingMetadataButton.Visibility = hasMissingInFile ? Visibility.Visible : Visibility.Collapsed;
                    _ = RefreshLibraryMissingMetadataStateAsync();

                    if (!string.IsNullOrWhiteSpace(lrc))
                    {
                        DisplayLyricsStatusText.Text = (lrc.Contains("[") && lrc.Contains("]"))
                            ? "Letra sincronizada (LRC)"
                            : "Letra disponible (Texto plano)";
                    }
                    else
                    {
                        DisplayLyricsStatusText.Text = "Sin letra sincronizada";
                    }

                    if (!hasCachedCover && embeddedCoverBytes != null && embeddedCoverBytes.Length > 0)
                    {
                        try
                        {
                            using var ms = new MemoryStream(embeddedCoverBytes);
                            var bitmap = new BitmapImage();
                            await bitmap.SetSourceAsync(ms.AsRandomAccessStream());
                            if (!ct.IsCancellationRequested && ReferenceEquals(_selectedTrack, track))
                            {
                                CoverImageDisplay.Source = bitmap;
                            }
                        }
                        catch { }
                    }
                });

                if (ct.IsCancellationRequested) return;

                // Si aún faltan BPM o Clave Camelot, calcularlos con DSP de forma diferida sin mutar Track fuera del hilo UI
                if (detectedBpm <= 0 || string.IsNullOrEmpty(detectedCamelot))
                {
                    var (dspBpm, dspKey, hasUnembeddedDiff) = Helpers.HarmonicAnalysisHelper.ComputeTrackHarmonicSync(track);
                    if (ct.IsCancellationRequested) return;
                    if (detectedBpm <= 0 && dspBpm > 0) detectedBpm = dspBpm;
                    if (string.IsNullOrEmpty(detectedCamelot) && !string.IsNullOrEmpty(dspKey)) detectedCamelot = dspKey;

                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (detectedBpm > 0) track.Bpm = detectedBpm;
                        if (!string.IsNullOrEmpty(detectedCamelot)) track.CamelotKey = detectedCamelot;
                        if (hasUnembeddedDiff || detectedBpm > 0 || !string.IsNullOrEmpty(detectedCamelot))
                        {
                            track.HasUnembeddedMetadata = true;
                        }

                        var vm = MainViewModel.Instance;
                        if (vm != null && (detectedBpm > 0 || !string.IsNullOrEmpty(detectedCamelot)))
                        {
                            _ = vm.DbService.SaveHarmonicDataBatchAsync(new[] { track });
                        }

                        if (!ct.IsCancellationRequested && !_isAlbumMode && ReferenceEquals(_selectedTrack, track))
                        {
                            _loadedBpm = detectedBpm;
                            _loadedCamelot = detectedCamelot ?? string.Empty;
                            string normKey = Helpers.CamelotColorConverter.NormalizeCamelotKey(detectedCamelot);
                            UpdateHarmonicUiDisplay(detectedBpm, normKey, track.HasUnembeddedMetadata);
                            EmbedMissingMetadataButton.Visibility = track.HasUnembeddedMetadata ? Visibility.Visible : Visibility.Collapsed;
                        }
                        _ = RefreshLibraryMissingMetadataStateAsync();
                    });
                }
            });
        }

        private void UpdateHarmonicUiDisplay(double bpm, string normKey, bool isOnlyInDb)
        {
            string dbSuffix = isOnlyInDb ? " (Solo en BD)" : string.Empty;

            if (!string.IsNullOrEmpty(normKey) && bpm > 0)
                DisplayHarmonicText.Text = $"{normKey} • {bpm:0} BPM{dbSuffix}";
            else if (!string.IsNullOrEmpty(normKey))
                DisplayHarmonicText.Text = $"{normKey}{dbSuffix}";
            else if (bpm > 0)
                DisplayHarmonicText.Text = $"{bpm:0} BPM{dbSuffix}";
            else
                DisplayHarmonicText.Text = "-";

            if (!string.IsNullOrEmpty(normKey))
            {
                CamelotTopBadge.Background = Helpers.CamelotColorConverter.GetBackgroundBrush(normKey);
                CamelotTopBadgeText.Foreground = Helpers.CamelotColorConverter.GetForegroundBrush(normKey);
                CamelotTopBadgeText.Text = normKey;
                CamelotTopBadge.Visibility = Visibility.Visible;
            }
            else
            {
                CamelotTopBadge.Visibility = Visibility.Collapsed;
            }
        }

        private void EnsureTrackTagsLoadedSynchronouslyForEdit(Track track)
        {
            if (_isSelectedTrackTagsLoaded || track == null || string.IsNullOrWhiteSpace(track.FilePath) || !File.Exists(track.FilePath))
                return;

            try
            {
                using var tfile = TagLib.File.Create(track.FilePath);
                var tag = tfile.Tag;
                if (tag.Year > 0 && string.IsNullOrEmpty(_loadedYear)) _loadedYear = tag.Year.ToString();
                if (tag.Track > 0 && string.IsNullOrEmpty(_loadedTrackNum)) _loadedTrackNum = tag.Track.ToString();

                string discVal = Helpers.DiscMetadataHelper.GetDiscFromTag(tfile);
                if (!string.IsNullOrEmpty(discVal)) _loadedDisc = discVal;

                if (!string.IsNullOrWhiteSpace(tag.FirstGenre)) _loadedGenre = tag.FirstGenre.Trim();
                if (!string.IsNullOrWhiteSpace(tag.FirstComposer)) _loadedComposer = tag.FirstComposer.Trim();

                string fileAlbumArtist = Helpers.ArtistHelper.GetAlbumArtistsFromFile(tfile);
                if (!string.IsNullOrWhiteSpace(fileAlbumArtist)) _loadedAlbumArtist = fileAlbumArtist;

                string relType = Helpers.ReleaseTypeHelper.GetReleaseTypeFromTag(tfile);
                if (!string.IsNullOrEmpty(relType)) _loadedReleaseType = relType;

                if (string.IsNullOrEmpty(_loadedLyrics))
                {
                    if (!string.IsNullOrWhiteSpace(tag.Lyrics))
                    {
                        _loadedLyrics = tag.Lyrics;
                    }
                    else
                    {
                        string extLrc = Path.ChangeExtension(track.FilePath, ".lrc");
                        if (File.Exists(extLrc))
                        {
                            string t = File.ReadAllText(extLrc);
                            if (!string.IsNullOrWhiteSpace(t)) _loadedLyrics = t;
                        }
                        else
                        {
                            string cacheLrc = LrcService.GetTrackLrcCachePath(track);
                            if (File.Exists(cacheLrc))
                            {
                                string t = File.ReadAllText(cacheLrc);
                                if (!string.IsNullOrWhiteSpace(t)) _loadedLyrics = t;
                            }
                        }
                    }
                }
                _isSelectedTrackTagsLoaded = true;
            }
            catch { }
        }

        private void StartEditMode_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedTrack == null) return;
            _isAlbumMode = false;
            EnsureTrackTagsLoadedSynchronouslyForEdit(_selectedTrack);
            SyncLeftPanelVisibility(isEditingTrack: true);

            EditTitleBox.Text = _selectedTrack.Title ?? string.Empty;
            EditArtistBox.Text = (_selectedTrack.Artist is null or "Unknown Artist" or "Desconocido") ? string.Empty : _selectedTrack.Artist;
            EditAlbumBox.Text = (_selectedTrack.Album is null or "Unknown Album" or "Desconocido") ? string.Empty : _selectedTrack.Album;
            EditYearBox.Text = _loadedYear;
            EditTrackBox.Text = _loadedTrackNum;
            EditGenreBox.Text = _loadedGenre;
            EditDiscBox.Text = _loadedDisc;
            EditBpmBox.Text = _selectedTrack.Bpm > 0 ? $"{_selectedTrack.Bpm:0}" : (_loadedBpm > 0 ? $"{_loadedBpm:0}" : string.Empty);
            string camelotVal = !string.IsNullOrEmpty(_selectedTrack.CamelotKey) ? _selectedTrack.CamelotKey : _loadedCamelot;
            EditCamelotBox.Text = camelotVal;
            EditAlbumArtistBox.Text = _loadedAlbumArtist;
            EditComposerBox.Text = _loadedComposer;
            EditLyricsBox.Text = _loadedLyrics ?? string.Empty;

            string curRel = !string.IsNullOrEmpty(_loadedReleaseType) ? _loadedReleaseType : _selectedTrack.ReleaseTypeFormatted;
            EditReleaseTypeBox.SelectedItem = null;
            foreach (ComboBoxItem item in EditReleaseTypeBox.Items)
            {
                if (string.Equals(item.Content?.ToString(), curRel, StringComparison.OrdinalIgnoreCase))
                {
                    EditReleaseTypeBox.SelectedItem = item;
                    break;
                }
            }
            if (EditReleaseTypeBox.SelectedItem == null && EditReleaseTypeBox.Items.Count > 0)
            {
                EditReleaseTypeBox.SelectedIndex = 0;
            }
        }

        private void CancelEdit_Click(object sender, RoutedEventArgs e)
        {
            CancelEdit();
            if (_selectedTrack != null) LoadTrackDetails(_selectedTrack);
        }

        private void CancelEdit()
        {
            bool hadPendingCover = !string.IsNullOrEmpty(_pendingNewCoverPath);
            _pendingNewCoverPath = null;
            EditLyricsBox.Text = string.Empty;
            if (hadPendingCover && !_isAlbumMode && _selectedTrack != null)
            {
                string? coverPath = _selectedTrack.CoverImagePath;
                CoverImageDisplay.Source = !string.IsNullOrEmpty(coverPath) && File.Exists(coverPath)
                    ? Helpers.ImageHelper.LoadBitmapSync(coverPath)
                    : null;
            }
            SyncLeftPanelVisibility(isEditingTrack: false, isEditingAlbum: false);
        }

        private async void ChangeCover_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".bmp");
            picker.FileTypeFilter.Add(".jxl");

            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                if (_isAlbumMode)
                {
                    _pendingNewAlbumCoverPath = file.Path;
                }
                else
                {
                    _pendingNewCoverPath = file.Path;
                }
                CoverImageDisplay.Source = Helpers.ImageHelper.LoadBitmapSync(file.Path);
            }
        }

        private async void SaveMetadata_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedTrack == null || !File.Exists(_selectedTrack.FilePath)) return;

            try
            {
                string filePath = _selectedTrack.FilePath;
                string parsedReleaseType = (EditReleaseTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString()
                                        ?? Helpers.ReleaseTypeHelper.TypeAlbum;

                string rawArtistInput = EditArtistBox.Text.Trim();
                var splitPerformers = string.IsNullOrWhiteSpace(rawArtistInput)
                    ? new List<string>()
                    : Helpers.ArtistHelper.SplitArtists(rawArtistInput)
                        .Where(a => !a.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                string normalizedTagPerformers = string.Join("; ", splitPerformers);
                string dbPerformers = splitPerformers.Count > 0 ? normalizedTagPerformers : "Unknown Artist";

                string rawAlbumInput = EditAlbumBox.Text.Trim();
                string normalizedTagAlbum = rawAlbumInput.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : rawAlbumInput;
                string dbAlbumTitle = string.IsNullOrEmpty(normalizedTagAlbum) ? "Unknown Album" : normalizedTagAlbum;

                string normAlbumArtist = string.Empty;
                var splitAlbumArtists = string.IsNullOrWhiteSpace(EditAlbumArtistBox.Text)
                    ? new List<string>()
                    : Helpers.ArtistHelper.SplitArtists(EditAlbumArtistBox.Text.Trim())
                        .Where(a => !a.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                if (splitAlbumArtists.Count > 0)
                {
                    normAlbumArtist = string.Join("; ", splitAlbumArtists);
                }

                bool albumOrArtistChanged =
                    !string.Equals(_selectedTrack.Album?.Trim() ?? string.Empty, dbAlbumTitle, StringComparison.Ordinal) ||
                    !string.Equals(_selectedTrack.AlbumArtist?.Trim() ?? string.Empty, normAlbumArtist, StringComparison.Ordinal) ||
                    !string.Equals(_selectedTrack.Artist?.Trim() ?? string.Empty, dbPerformers, StringComparison.Ordinal);

                string editTitle = EditTitleBox.Text.Trim();
                string editYearText = EditYearBox.Text.Trim();
                string editTrackText = EditTrackBox.Text.Trim();
                string editDiscText = EditDiscBox.Text;
                string editBpmText = EditBpmBox.Text.Trim();
                string editCamelotText = EditCamelotBox.Text.Trim();
                string editGenreText = EditGenreBox.Text.Trim();
                string editComposerText = EditComposerBox.Text.Trim();
                string trimmedLyrics = (EditLyricsBox.Text ?? string.Empty).Trim();
                string? pendingCover = _pendingNewCoverPath;
                string? oldCoverPath = _selectedTrack.CoverImagePath;
                double existingBpm = _selectedTrack.Bpm;
                string existingCamelot = _selectedTrack.CamelotKey;
                var trackRef = _selectedTrack;

                uint parsedYear = 0;
                bool hasValidYear = !string.IsNullOrEmpty(editYearText) && uint.TryParse(editYearText, out parsedYear);

                uint parsedTrackNum = 0;
                bool hasValidTrack = false;
                if (!string.IsNullOrEmpty(editTrackText))
                {
                    string numPart = editTrackText.Split('/')[0].Trim();
                    hasValidTrack = uint.TryParse(numPart, out parsedTrackNum);
                }

                double finalBpm = existingBpm;
                if (string.IsNullOrEmpty(editBpmText))
                {
                    finalBpm = 0;
                }
                else if (double.TryParse(editBpmText.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double userBpm) && userBpm > 0)
                {
                    finalBpm = Math.Round(userBpm);
                }

                string finalCamelot = string.IsNullOrEmpty(editCamelotText)
                    ? string.Empty
                    : Helpers.HarmonicAnalysisHelper.MapKeyToCamelot(editCamelotText);
                if (!string.IsNullOrEmpty(editCamelotText) && string.IsNullOrEmpty(finalCamelot))
                {
                    finalCamelot = existingCamelot;
                }

                StopLrcPlayback();

                var (savedCoverPath, newFileSize, newWriteTicks) = await ExecuteWithPlaybackFileUnlockedAsync(new[] { filePath }, () =>
                {
                    string? updatedCoverOut = null;
                    using var tfile = TagLib.File.Create(filePath);
                    bool isFlac = filePath.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) || tfile is TagLib.Flac.File;

                    byte[]? preservedFlacPicBytes = null;
                    string preservedFlacPicMime = "image/jpeg";
                    if (isFlac && string.IsNullOrEmpty(pendingCover) && tfile.Tag.Pictures.Length > 0)
                    {
                        preservedFlacPicBytes = tfile.Tag.Pictures[0].Data.Data;
                        preservedFlacPicMime = tfile.Tag.Pictures[0].MimeType ?? "image/jpeg";
                    }

                    if (isFlac)
                    {
                        // Ensure no illegal ID3 tags on FLAC file
                        tfile.RemoveTags(TagLib.TagTypes.Id3v1 | TagLib.TagTypes.Id3v2);

                        if (tfile.GetTag(TagLib.TagTypes.Xiph, true) is TagLib.Ogg.XiphComment xiph)
                        {
                            xiph.SetField("ALBUM", normalizedTagAlbum);
                            if (splitAlbumArtists.Count > 0)
                            {
                                xiph.SetField("ALBUMARTIST", normAlbumArtist);
                                xiph.SetField("ALBUM ARTIST", normAlbumArtist);
                            }
                            else
                            {
                                xiph.RemoveField("ALBUMARTIST");
                                xiph.RemoveField("ALBUM ARTIST");
                            }
                        }

                        if (tfile.Tag.Pictures.Length == 0 && preservedFlacPicBytes != null && preservedFlacPicBytes.Length > 0)
                        {
                            tfile.Tag.Pictures = new TagLib.IPicture[]
                            {
                                new TagLib.Picture(new TagLib.ByteVector(preservedFlacPicBytes)) { MimeType = preservedFlacPicMime }
                            };
                        }
                    }

                    // Ensure ID3v2 container is initialized first for RIFF/WAV before writing Disc/AlbumArtists
                    Helpers.ReleaseTypeHelper.SetReleaseTypeInTag(tfile, parsedReleaseType);

                    tfile.Tag.Title = editTitle;
                    tfile.Tag.Performers = splitPerformers.Count > 0 ? splitPerformers.ToArray() : Array.Empty<string>();
                    tfile.Tag.Album = normalizedTagAlbum;
                    tfile.Tag.AlbumArtists = splitAlbumArtists.Count > 0 ? splitAlbumArtists.ToArray() : Array.Empty<string>();

                    if (string.IsNullOrEmpty(editYearText))
                        tfile.Tag.Year = 0;
                    else if (hasValidYear)
                        tfile.Tag.Year = parsedYear;

                    if (string.IsNullOrEmpty(editTrackText))
                        tfile.Tag.Track = 0;
                    else if (hasValidTrack)
                        tfile.Tag.Track = parsedTrackNum;

                    Helpers.DiscMetadataHelper.SetDiscInTag(tfile, editDiscText);
                    Helpers.HarmonicAnalysisHelper.WriteHarmonicMetadataToTag(tfile, finalBpm, finalCamelot);

                    tfile.Tag.Genres = !string.IsNullOrEmpty(editGenreText) ? new[] { editGenreText } : Array.Empty<string>();
                    tfile.Tag.Composers = !string.IsNullOrEmpty(editComposerText) ? new[] { editComposerText } : Array.Empty<string>();
                    tfile.Tag.Lyrics = trimmedLyrics;

                    string effectiveCoverArtist = !string.IsNullOrWhiteSpace(normAlbumArtist) ? normAlbumArtist : dbPerformers;

                    // Embed new picture if picked
                    if (!string.IsNullOrEmpty(pendingCover) && File.Exists(pendingCover))
                    {
                        var pic = new TagLib.Picture(pendingCover);
                        tfile.Tag.Pictures = new TagLib.IPicture[] { pic };

                        string cachedPath = BuildTimestampedCoverCachePath(effectiveCoverArtist, dbAlbumTitle, pendingCover);
                        try
                        {
                            File.Copy(pendingCover, cachedPath, true);
                            updatedCoverOut = cachedPath;
                            SyncDeterministicCoverCache(effectiveCoverArtist, dbAlbumTitle, File.ReadAllBytes(pendingCover));
                        }
                        catch { }
                    }
                    else if (albumOrArtistChanged && tfile.Tag.Pictures.Length > 0)
                    {
                        string cachedPath = BuildTimestampedCoverCachePath(effectiveCoverArtist, dbAlbumTitle, ".jpg");
                        try
                        {
                            var picBytes = Helpers.ImageHelper.EnsureDisplayableBytes(tfile.Tag.Pictures[0].Data.Data);
                            if (picBytes != null && picBytes.Length > 0)
                            {
                                File.WriteAllBytes(cachedPath, picBytes);
                                updatedCoverOut = cachedPath;
                                SyncDeterministicCoverCache(effectiveCoverArtist, dbAlbumTitle, picBytes);
                            }
                        }
                        catch { }
                    }

                    if (isFlac)
                    {
                        tfile.RemoveTags(TagLib.TagTypes.Id3v1 | TagLib.TagTypes.Id3v2);
                    }

                    tfile.Save();

                    long fs = 0;
                    long wt = 0;
                    try
                    {
                        var fi = new FileInfo(filePath);
                        if (fi.Exists)
                        {
                            fs = fi.Length;
                            wt = fi.LastWriteTimeUtc.Ticks;
                        }
                    }
                    catch { }

                    return (updatedCoverOut, fs, wt);
                });

                // Update in-memory track object strictly on UI thread AFTER save succeeds
                if (!string.IsNullOrEmpty(oldCoverPath)) Helpers.ImageHelper.InvalidateCache(oldCoverPath);

                _selectedTrack.Title = string.IsNullOrEmpty(editTitle) ? Path.GetFileNameWithoutExtension(filePath) : editTitle;
                _selectedTrack.Artist = dbPerformers;
                _selectedTrack.AlbumArtist = normAlbumArtist;
                _selectedTrack.Album = dbAlbumTitle;
                _selectedTrack.ReleaseType = parsedReleaseType;
                if (string.IsNullOrEmpty(editTrackText)) _selectedTrack.TrackNumber = 0;
                else if (hasValidTrack) _selectedTrack.TrackNumber = (int)parsedTrackNum;
                _selectedTrack.Disc = Helpers.DiscMetadataHelper.NormalizeSavedDiscValue(editDiscText);
                if (string.IsNullOrEmpty(editYearText)) _selectedTrack.Year = 0;
                else if (hasValidYear) _selectedTrack.Year = (int)parsedYear;
                _selectedTrack.Genre = editGenreText;
                _selectedTrack.Bpm = finalBpm;
                _selectedTrack.CamelotKey = finalCamelot;
                _selectedTrack.HasUnembeddedMetadata = false;
                if (!string.IsNullOrEmpty(savedCoverPath))
                {
                    Helpers.ImageHelper.InvalidateCache(savedCoverPath);
                    _selectedTrack.CoverImagePath = savedCoverPath;
                }
                if (newFileSize > 0) _selectedTrack.FileSize = newFileSize;
                if (newWriteTicks > 0) _selectedTrack.LastWriteTimeUtcTicks = newWriteTicks;

                // Update LRC cache AFTER Title & Artist are updated, without re-opening the locked audio file
                bool lyricsChanged = !string.Equals(_loadedLyrics?.Trim() ?? string.Empty, trimmedLyrics, StringComparison.Ordinal);
                if (!string.IsNullOrEmpty(trimmedLyrics))
                {
                    await LrcService.SaveLrcForTrackAsync(_selectedTrack, trimmedLyrics, embedIntoFile: false);
                    _loadedLyrics = trimmedLyrics;
                }
                else
                {
                    await LrcService.DeleteLrcForTrackAsync(_selectedTrack, clearEmbeddedTag: false);
                    _loadedLyrics = null;
                }

                // Save to database & broadcast real-time update to all app views
                var vm = MainViewModel.Instance;
                if (vm != null)
                {
                    var librarySet = new HashSet<string>(
                        vm.LibraryVm.AllTracks.Select(t => t.FilePath),
                        StringComparer.OrdinalIgnoreCase);
                    if (librarySet.Contains(filePath))
                    {
                        var tracksToPersist = _allTracks.Where(t => librarySet.Contains(t.FilePath)).ToList();
                        await vm.DbService.InsertTracksAsync(tracksToPersist);
                    }
                    vm.NotifyTrackMetadataChanged(_selectedTrack, lyricsUpdated: lyricsChanged || !string.IsNullOrEmpty(trimmedLyrics));
                }

                BuildAlbumItemsList();
                if (_isAlbumMode)
                {
                    FilterAndDisplayAlbums(forceListRefresh: true);
                    if (_selectedAlbum != null)
                    {
                        AlbumsListView.SelectedItem = _selectedAlbum;
                        LoadAlbumDetails(_selectedAlbum);
                    }
                }
                else
                {
                    CancelEdit();
                    FilterAndDisplayTracks(forceListRefresh: true);
                    TracksListView.SelectedItem = _selectedTrack;
                    LoadTrackDetails(_selectedTrack);
                }
                _ = RefreshLibraryMissingMetadataStateAsync();

                ShowInfoDialog("¡Metadatos Guardados!", "Los metadatos y la portada han sido incrustados exitosamente dentro del archivo.");
            }
            catch (Exception ex)
            {
                ShowInfoDialog("Error al guardar", $"No se pudieron escribir los cambios en el archivo: {ex.Message}");
            }
        }

        // ==========================================
        // ÁLBUMES: SELECCIÓN Y EDICIÓN MASIVA
        // ==========================================

        private void AlbumsListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (AlbumsListView.SelectedItem is AlbumItem album)
            {
                LoadAlbumDetails(album);
            }
        }

        private void LoadAlbumDetails(AlbumItem album)
        {
            _selectedAlbum = album;
            if (!_isAlbumMode) return;

            _pendingNewAlbumCoverPath = null;
            CancelAlbumEdit();

            AlbumDisplayTitleText.Text = album.Title;
            AlbumDisplayArtistText.Text = album.Artist;
            AlbumDisplayReleaseTypeText.Text = album.ReleaseType;
            AlbumDisplayReleaseTypeBadgeText.Text = album.ReleaseType.ToUpperInvariant();
            AlbumDisplayTracksCountText.Text = album.TrackCountFormatted;
            AlbumDisplayTracksCountBadgeText.Text = album.TrackCountFormatted;

            AlbumTracksSummaryListView.ItemsSource = album.Tracks;

            string? coverPath = album.CoverImagePath;
            if (!string.IsNullOrEmpty(coverPath) && File.Exists(coverPath))
            {
                try
                {
                    CoverImageDisplay.Source = new BitmapImage(new Uri(coverPath));
                }
                catch
                {
                    CoverImageDisplay.Source = null;
                }
            }
            else
            {
                CoverImageDisplay.Source = null;
            }
        }

        private void StartAlbumEditMode_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedAlbum == null) return;
            _isAlbumMode = true;
            SyncLeftPanelVisibility(isEditingAlbum: true);

            EditAlbumGroupTitleBox.Text = (_selectedAlbum.Title is null or "Unknown Album" or "Desconocido")
                ? string.Empty
                : _selectedAlbum.Title;
            EditAlbumGroupArtistBox.Text = (_selectedAlbum.Artist is null or "Unknown Artist" or "Desconocido")
                ? string.Empty
                : _selectedAlbum.Artist;

            string curType = _selectedAlbum.ReleaseType;
            EditAlbumGroupTypeBox.SelectedItem = null;
            foreach (ComboBoxItem item in EditAlbumGroupTypeBox.Items)
            {
                if (string.Equals(item.Content?.ToString(), curType, StringComparison.OrdinalIgnoreCase))
                {
                    EditAlbumGroupTypeBox.SelectedItem = item;
                    break;
                }
            }
            if (EditAlbumGroupTypeBox.SelectedItem == null && EditAlbumGroupTypeBox.Items.Count > 0)
            {
                EditAlbumGroupTypeBox.SelectedIndex = 0;
            }
        }

        private void CancelAlbumEdit_Click(object sender, RoutedEventArgs e)
        {
            CancelAlbumEdit();
        }

        private void CancelAlbumEdit()
        {
            _pendingNewAlbumCoverPath = null;
            SyncLeftPanelVisibility(isEditingTrack: false, isEditingAlbum: false);
            if (_isAlbumMode && _selectedAlbum != null)
            {
                string? coverPath = _selectedAlbum.CoverImagePath;
                if (!string.IsNullOrEmpty(coverPath) && File.Exists(coverPath))
                {
                    CoverImageDisplay.Source = Helpers.ImageHelper.LoadBitmapSync(coverPath);
                }
                else
                {
                    CoverImageDisplay.Source = null;
                }
            }
        }

        private async void SaveAlbumMetadata_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedAlbum == null || _selectedAlbum.Tracks.Count == 0) return;

            string newTitle = EditAlbumGroupTitleBox.Text.Trim();
            string rawArtist = EditAlbumGroupArtistBox.Text.Trim();
            string newType = (EditAlbumGroupTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString()
                          ?? Helpers.ReleaseTypeHelper.TypeAlbum;

            if (string.IsNullOrWhiteSpace(newTitle))
            {
                ShowInfoDialog("Nombre requerido", "El álbum debe tener un nombre válido.");
                return;
            }

            var tracksToUpdate = _selectedAlbum.Tracks.ToList();
            string? pendingCover = _pendingNewAlbumCoverPath;

            var splitArtists = string.IsNullOrWhiteSpace(rawArtist)
                ? new List<string>()
                : Helpers.ArtistHelper.SplitArtists(rawArtist)
                    .Where(a => !a.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase) && !a.Equals("Desconocido", StringComparison.OrdinalIgnoreCase))
                    .ToList();
            string normalizedArtist = splitArtists.Count > 0 ? string.Join("; ", splitArtists) : string.Empty;
            string? oldAlbumCover = _selectedAlbum.CoverImagePath;

            try
            {
                string? cachedNewCoverPath = null;
                byte[]? pendingCoverBytes = null;
                if (!string.IsNullOrEmpty(pendingCover) && File.Exists(pendingCover))
                {
                    string effectiveArtist = !string.IsNullOrWhiteSpace(normalizedArtist) ? normalizedArtist : _selectedAlbum.Artist;
                    cachedNewCoverPath = BuildTimestampedCoverCachePath(effectiveArtist, newTitle, pendingCover);
                    File.Copy(pendingCover, cachedNewCoverPath, true);
                    pendingCoverBytes = Helpers.ImageHelper.EnsureDisplayableBytes(File.ReadAllBytes(pendingCover));
                    if (pendingCoverBytes != null && pendingCoverBytes.Length > 0)
                    {
                        SyncDeterministicCoverCache(effectiveArtist, newTitle, pendingCoverBytes);
                    }
                }

                StopLrcPlayback();

                var saveResult = await ExecuteWithPlaybackFileUnlockedAsync(tracksToUpdate.Select(t => t.FilePath), () =>
                {
                    var fileStats = new Dictionary<Track, (long FileSize, long WriteTicks)>();
                    int okCount = 0;
                    int errCount = 0;
                    string? firstErr = null;

                    foreach (var track in tracksToUpdate)
                    {
                        if (!File.Exists(track.FilePath)) continue;

                        try
                        {
                            using var tfile = TagLib.File.Create(track.FilePath);
                            bool isFlac = track.FilePath.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) || tfile is TagLib.Flac.File;

                            byte[]? preservedFlacPicBytes = null;
                            string preservedFlacPicMime = "image/jpeg";
                            if (isFlac && string.IsNullOrEmpty(pendingCover) && tfile.Tag.Pictures.Length > 0)
                            {
                                preservedFlacPicBytes = tfile.Tag.Pictures[0].Data.Data;
                                preservedFlacPicMime = tfile.Tag.Pictures[0].MimeType ?? "image/jpeg";
                            }

                            if (isFlac)
                            {
                                // Remove any invalid ID3 headers so Windows Explorer reads the fLaC stream correctly
                                tfile.RemoveTags(TagLib.TagTypes.Id3v1 | TagLib.TagTypes.Id3v2);

                                if (tfile.GetTag(TagLib.TagTypes.Xiph, true) is TagLib.Ogg.XiphComment xiph)
                                {
                                    xiph.SetField("ALBUM", newTitle);
                                    if (splitArtists.Count > 0)
                                    {
                                        xiph.SetField("ALBUMARTIST", normalizedArtist);
                                        xiph.SetField("ALBUM ARTIST", normalizedArtist);
                                    }
                                    else
                                    {
                                        xiph.RemoveField("ALBUMARTIST");
                                        xiph.RemoveField("ALBUM ARTIST");
                                    }
                                }

                                if (tfile.Tag.Pictures.Length == 0 && preservedFlacPicBytes != null && preservedFlacPicBytes.Length > 0)
                                {
                                    tfile.Tag.Pictures = new TagLib.IPicture[]
                                    {
                                        new TagLib.Picture(new TagLib.ByteVector(preservedFlacPicBytes)) { MimeType = preservedFlacPicMime }
                                    };
                                }
                            }

                            // Ensure ID3v2 exists for RIFF/WAV before writing AlbumArtists
                            Helpers.ReleaseTypeHelper.SetReleaseTypeInTag(tfile, newType);

                            tfile.Tag.Album = newTitle;
                            tfile.Tag.AlbumArtists = splitArtists.Count > 0 ? splitArtists.ToArray() : Array.Empty<string>();

                            if (!string.IsNullOrEmpty(pendingCover) && File.Exists(pendingCover))
                            {
                                var pic = new TagLib.Picture(pendingCover);
                                tfile.Tag.Pictures = new TagLib.IPicture[] { pic };
                            }

                            if (isFlac)
                            {
                                tfile.RemoveTags(TagLib.TagTypes.Id3v1 | TagLib.TagTypes.Id3v2);
                            }

                            tfile.Save();
                            okCount++;

                            var fi = new FileInfo(track.FilePath);
                            if (fi.Exists)
                            {
                                fileStats[track] = (fi.Length, fi.LastWriteTimeUtc.Ticks);
                            }
                        }
                        catch (Exception ex)
                        {
                            errCount++;
                            firstErr ??= ex.Message;
                            Debug.WriteLine($"Error updating track {track.FilePath}: {ex.Message}");
                        }
                    }
                    return (fileStats, okCount, errCount, firstErr);
                });

                // Apply in-memory updates strictly on UI thread
                if (!string.IsNullOrEmpty(oldAlbumCover)) Helpers.ImageHelper.InvalidateCache(oldAlbumCover);
                if (!string.IsNullOrEmpty(cachedNewCoverPath)) Helpers.ImageHelper.InvalidateCache(cachedNewCoverPath);

                var updatedTracks = new List<Track>();
                foreach (var kvp in saveResult.fileStats)
                {
                    var track = kvp.Key;
                    track.Album = newTitle;
                    track.AlbumArtist = normalizedArtist;
                    track.ReleaseType = newType;
                    if (cachedNewCoverPath != null) track.CoverImagePath = cachedNewCoverPath;
                    if (kvp.Value.FileSize > 0) track.FileSize = kvp.Value.FileSize;
                    if (kvp.Value.WriteTicks > 0) track.LastWriteTimeUtcTicks = kvp.Value.WriteTicks;
                    track.HasUnembeddedMetadata = false;
                    updatedTracks.Add(track);
                }

                // Update selected album object cleanly
                _selectedAlbum.Title = newTitle;
                if (!string.IsNullOrWhiteSpace(normalizedArtist)) _selectedAlbum.Artist = normalizedArtist;
                _selectedAlbum.ReleaseType = newType;
                if (cachedNewCoverPath != null) _selectedAlbum.CoverImagePath = cachedNewCoverPath;

                // Save database and notify
                var vm = MainViewModel.Instance;
                if (vm != null)
                {
                    await vm.DbService.InsertTracksAsync(_allTracks);
                    if (updatedTracks.Count > 0)
                    {
                        vm.NotifyTracksMetadataChanged(updatedTracks);
                    }
                }

                BuildAlbumItemsList();
                FilterAndDisplayAlbums(forceListRefresh: true);
                if (_selectedAlbum != null && AlbumsListView.Items.Contains(_selectedAlbum))
                {
                    AlbumsListView.SelectedItem = _selectedAlbum;
                }
                CancelAlbumEdit();
                if (_selectedAlbum != null)
                {
                    LoadAlbumDetails(_selectedAlbum);
                }

                if (saveResult.errCount > 0)
                {
                    ShowInfoDialog("Álbum actualizado parcialmente",
                        $"Se actualizaron {saveResult.okCount} pista(s) y fallaron {saveResult.errCount} pista(s) ({saveResult.firstErr}).");
                }
                else
                {
                    ShowInfoDialog("¡Álbum Actualizado!",
                        $"Se han guardado e incrustado exitosamente los cambios (carátula, nombre, artista y tipo '{newType}') en las {saveResult.okCount} canciones del álbum.");
                }
            }
            catch (Exception ex)
            {
                ShowInfoDialog("Error al guardar álbum", $"Ocurrió un error al actualizar los archivos: {ex.Message}");
            }
        }

        private static string BuildTimestampedCoverCachePath(string artistName, string albumTitle, string sourceFilePath)
        {
            var cacheFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KakiEQ", "Covers");
            Directory.CreateDirectory(cacheFolder);
            string safeKey = $"{artistName.Trim()}_{albumTitle.Trim()}_{DateTime.Now.Ticks}";
            using var md5 = System.Security.Cryptography.MD5.Create();
            string hashFileName = Convert.ToHexString(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(safeKey))).ToLowerInvariant();
            string ext = Path.GetExtension(sourceFilePath);
            if (string.IsNullOrEmpty(ext)) ext = ".jpg";
            return Path.Combine(cacheFolder, $"{hashFileName}{ext}");
        }

        private static void SyncDeterministicCoverCache(string artistName, string albumTitle, byte[] rawBytes)
        {
            try
            {
                byte[] dispBytes = Helpers.ImageHelper.EnsureDisplayableBytes(rawBytes);
                if (dispBytes == null || dispBytes.Length == 0) return;

                var cacheFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KakiEQ", "Covers");
                Directory.CreateDirectory(cacheFolder);
                string safeKey = $"{(artistName ?? string.Empty).Trim()}_{(albumTitle ?? string.Empty).Trim()}";
                using var md5 = System.Security.Cryptography.MD5.Create();
                string hashFileName = Convert.ToHexString(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(safeKey))).ToLowerInvariant();
                string deterministicPath = Path.Combine(cacheFolder, $"{hashFileName}.jpg");
                File.WriteAllBytes(deterministicPath, dispBytes);
                Helpers.ImageHelper.InvalidateCache(deterministicPath);
            }
            catch { }
        }

        /// <summary>
        /// Verifica si existen datos en el objeto Track (Base de Datos) que aún no están escritos en las etiquetas físicas del archivo.
        /// </summary>
        private static bool HasDatabaseMetadataMissingInFile(Track track, TagLib.File tfile)
        {
            if (track == null || tfile?.Tag == null) return false;

            var (tagBpm, tagKey) = Helpers.HarmonicAnalysisHelper.ExtractHarmonicMetadataFromTag(tfile);
            string dbKey = Helpers.CamelotColorConverter.NormalizeCamelotKey(track.CamelotKey);

            // 1. BPM presente en BD pero ausente en el archivo (o actualizado por re-análisis pendiente de incrustar)
            if (track.Bpm > 0 && (tagBpm <= 0 || (track.HasUnembeddedMetadata && Math.Abs(tagBpm - track.Bpm) >= 1.0)))
                return true;

            // 2. Clave Camelot presente en BD pero ausente en el archivo (o actualizada por re-análisis pendiente de incrustar)
            if (!string.IsNullOrEmpty(dbKey) && (string.IsNullOrEmpty(tagKey) || (track.HasUnembeddedMetadata && !string.Equals(tagKey, dbKey, StringComparison.OrdinalIgnoreCase))))
                return true;

            // 3. Disco presente en BD pero ausente en el archivo
            string fileDisc = Helpers.DiscMetadataHelper.GetDiscFromTag(tfile);
            if (!string.IsNullOrWhiteSpace(track.Disc) && string.IsNullOrWhiteSpace(fileDisc))
                return true;

            // 4. Año, Número de pista o Género presentes en BD pero ausentes en el archivo
            if (track.Year > 0 && tfile.Tag.Year == 0)
                return true;

            if (track.TrackNumber > 0 && tfile.Tag.Track == 0)
                return true;

            if (!string.IsNullOrWhiteSpace(track.Genre) &&
                !track.Genre.Equals("Unknown Genre", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(tfile.Tag.FirstGenre))
                return true;

            return false;
        }

        /// <summary>
        /// Incrusta únicamente los metadatos que existen en la Base de Datos pero faltan en el archivo físico, sin sobrescribir etiquetas existentes.
        /// </summary>
        private static bool TryEmbedMissingMetadataIntoFile(Track track)
        {
            if (track == null || string.IsNullOrWhiteSpace(track.FilePath) || !File.Exists(track.FilePath))
                return false;

            using var tfile = TagLib.File.Create(track.FilePath);
            if (!HasDatabaseMetadataMissingInFile(track, tfile))
                return false;

            var (tagBpm, tagKey) = Helpers.HarmonicAnalysisHelper.ExtractHarmonicMetadataFromTag(tfile);
            string dbKey = Helpers.CamelotColorConverter.NormalizeCamelotKey(track.CamelotKey);
            bool needWriteBpm = track.Bpm > 0 && (tagBpm <= 0 || (track.HasUnembeddedMetadata && Math.Abs(tagBpm - track.Bpm) >= 1.0));
            bool needWriteKey = !string.IsNullOrEmpty(dbKey) && (string.IsNullOrEmpty(tagKey) || (track.HasUnembeddedMetadata && !string.Equals(tagKey, dbKey, StringComparison.OrdinalIgnoreCase)));

            double bpmToWrite = needWriteBpm ? track.Bpm : tagBpm;
            string keyToWrite = needWriteKey ? dbKey : tagKey;

            if (needWriteBpm || needWriteKey)
            {
                Helpers.HarmonicAnalysisHelper.WriteHarmonicMetadataToTag(tfile, bpmToWrite, keyToWrite);
            }

            string fileDisc = Helpers.DiscMetadataHelper.GetDiscFromTag(tfile);
            if (!string.IsNullOrWhiteSpace(track.Disc) && string.IsNullOrWhiteSpace(fileDisc))
            {
                Helpers.DiscMetadataHelper.SetDiscInTag(tfile, track.Disc);
            }

            if (track.Year > 0 && tfile.Tag.Year == 0)
            {
                tfile.Tag.Year = (uint)track.Year;
            }

            if (track.TrackNumber > 0 && tfile.Tag.Track == 0)
            {
                tfile.Tag.Track = (uint)track.TrackNumber;
            }

            if (!string.IsNullOrWhiteSpace(track.Genre) &&
                !track.Genre.Equals("Unknown Genre", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(tfile.Tag.FirstGenre))
            {
                tfile.Tag.Genres = new[] { track.Genre.Trim() };
            }

            if (string.IsNullOrWhiteSpace(tfile.Tag.Title) && !string.IsNullOrWhiteSpace(track.Title))
            {
                tfile.Tag.Title = track.Title.Trim();
            }

            if ((tfile.Tag.Performers == null || tfile.Tag.Performers.Length == 0) &&
                !string.IsNullOrWhiteSpace(track.Artist) &&
                !track.Artist.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase))
            {
                tfile.Tag.Performers = Helpers.ArtistHelper.SplitArtists(track.Artist).ToArray();
            }

            if (string.IsNullOrWhiteSpace(tfile.Tag.Album) &&
                !string.IsNullOrWhiteSpace(track.Album) &&
                !track.Album.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase))
            {
                tfile.Tag.Album = track.Album.Trim();
            }

            bool isFlac = track.FilePath.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) || tfile is TagLib.Flac.File;
            if (isFlac)
            {
                tfile.RemoveTags(TagLib.TagTypes.Id3v1 | TagLib.TagTypes.Id3v2);
                if (tfile.GetTag(TagLib.TagTypes.Xiph, true) is TagLib.Ogg.XiphComment xiph)
                {
                    if (!string.IsNullOrWhiteSpace(track.Album) && !track.Album.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase))
                    {
                        xiph.SetField("ALBUM", track.Album.Trim());
                    }
                    if (!string.IsNullOrWhiteSpace(track.AlbumArtist))
                    {
                        xiph.SetField("ALBUMARTIST", track.AlbumArtist.Trim());
                        xiph.SetField("ALBUM ARTIST", track.AlbumArtist.Trim());
                    }
                }
            }

            tfile.Save();
            track.HasUnembeddedMetadata = false;
            return true;
        }

        private Task RefreshLibraryMissingMetadataStateAsync()
        {
            // Evaluación 100% en memoria (0ms, cero lecturas de disco al abrir la ventana)
            int missingCount = 0;
            for (int i = 0; i < _allTracks.Count; i++)
            {
                if (_allTracks[i].HasUnembeddedMetadata)
                {
                    missingCount++;
                }
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                if (missingCount > 0)
                {
                    EmbedAllMissingToolbarText.Text = missingCount > 1
                        ? $"Incrustar Metadatos Faltantes ({missingCount})"
                        : "Incrustar Metadatos Faltantes";
                    EmbedAllMissingToolbarButton.Visibility = Visibility.Visible;
                }
                else
                {
                    EmbedAllMissingToolbarButton.Visibility = Visibility.Collapsed;
                }
            });

            return Task.CompletedTask;
        }

        /// <summary>
        /// Si el archivo de audio que se va a modificar está actualmente abierto en BassAudioEngine,
        /// transfiere temporalmente la reproducción a memoria RAM (sin pausar ni cortar el audio),
        /// escribe las etiquetas en el disco y vuelve a vincular el stream físico.
        /// </summary>
        private static async Task<T> ExecuteWithPlaybackFileUnlockedAsync<T>(IEnumerable<string> targetPaths, Func<T> writeAction)
        {
            var vm = MainViewModel.Instance;
            string? activePath = vm?.CurrentTrack?.FilePath;
            bool switchedToMemory = false;

            Helpers.HarmonicAnalysisHelper.SetBackgroundAnalysisPaused(true);

            if (vm != null && !vm.IsKaraokeActive && !string.IsNullOrWhiteSpace(activePath) && File.Exists(activePath))
            {
                bool matchesActive = targetPaths.Any(p => !string.IsNullOrWhiteSpace(p) && p.Equals(activePath, StringComparison.OrdinalIgnoreCase));
                if (matchesActive)
                {
                    try
                    {
                        byte[] ramBuffer = await Task.Run(() => File.ReadAllBytes(activePath));
                        switchedToMemory = await vm.AudioEngine.SwitchStreamFromMemoryAsync(ramBuffer);
                    }
                    catch { }
                }
            }

            try
            {
                return await Task.Run(writeAction);
            }
            finally
            {
                try
                {
                    if (switchedToMemory && vm != null &&
                        string.Equals(vm.CurrentTrack?.FilePath, activePath, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(activePath) && File.Exists(activePath))
                    {
                        await vm.AudioEngine.SwitchStreamPreservingPositionAsync(activePath);
                    }
                }
                catch { }
                finally
                {
                    Helpers.HarmonicAnalysisHelper.SetBackgroundAnalysisPaused(false);
                }
            }
        }

        private async void EmbedMissingMetadata_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedTrack == null || !File.Exists(_selectedTrack.FilePath)) return;

            var track = _selectedTrack;
            EmbedMissingMetadataButton.IsEnabled = false;
            StopLrcPlayback();

            try
            {
                bool embedded = await ExecuteWithPlaybackFileUnlockedAsync(
                    new[] { track.FilePath },
                    () => TryEmbedMissingMetadataIntoFile(track));

                if (embedded)
                {
                    var vm = MainViewModel.Instance;
                    if (vm != null)
                    {
                        await vm.DbService.InsertTracksAsync(_allTracks);
                        vm.NotifyTrackMetadataChanged(track);
                    }

                    EmbedMissingMetadataButton.Visibility = Visibility.Collapsed;
                    if (_isAlbumMode)
                    {
                        if (_selectedAlbum != null) LoadAlbumDetails(_selectedAlbum);
                    }
                    else
                    {
                        LoadTrackDetails(track);
                    }
                    _ = RefreshLibraryMissingMetadataStateAsync();

                    ShowInfoDialog("¡Metadatos Incrustados!",
                        "Los datos registrados en la Base de Datos (como BPM y Clave Armónica Camelot) se han incrustado directamente en las etiquetas del archivo de audio.");
                }
                else
                {
                    EmbedMissingMetadataButton.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                ShowInfoDialog("Error al incrustar metadatos",
                    $"No se pudieron incrustar los metadatos en el archivo (verifica que no esté en uso por otro proceso): {ex.Message}");
            }
            finally
            {
                EmbedMissingMetadataButton.IsEnabled = true;
            }
        }

        private async void EmbedAllMissingMetadata_Click(object sender, RoutedEventArgs e)
        {
            var snapshot = _allTracks.Where(t => t.HasUnembeddedMetadata).ToList();
            if (snapshot.Count == 0)
            {
                snapshot = _allTracks.ToList();
            }
            if (snapshot.Count == 0) return;

            EmbedAllMissingToolbarButton.IsEnabled = false;
            ReanalyzeAllHarmonicButton.IsEnabled = false;
            EmbedAllMissingToolbarText.Text = "Incrustando metadatos...";
            StopLrcPlayback();

            try
            {
                var modifiedTracks = new List<Track>();
                var (embeddedCount, failedCount) = await ExecuteWithPlaybackFileUnlockedAsync(
                    snapshot.Select(t => t.FilePath),
                    () =>
                    {
                        int ok = 0;
                        int fail = 0;
                        foreach (var t in snapshot)
                        {
                            try
                            {
                                if (!string.IsNullOrWhiteSpace(t.FilePath) && File.Exists(t.FilePath))
                                {
                                    if (TryEmbedMissingMetadataIntoFile(t))
                                    {
                                        ok++;
                                        modifiedTracks.Add(t);
                                    }
                                }
                            }
                            catch
                            {
                                fail++;
                            }
                        }
                        return (ok, fail);
                    });

                var vm = MainViewModel.Instance;
                if (vm != null)
                {
                    await vm.DbService.InsertTracksAsync(_allTracks);
                    if (modifiedTracks.Count > 0)
                    {
                        vm.NotifyTracksMetadataChanged(modifiedTracks);
                    }
                }

                BuildAlbumItemsList();
                if (_isAlbumMode)
                {
                    FilterAndDisplayAlbums();
                    if (_selectedAlbum != null)
                    {
                        LoadAlbumDetails(_selectedAlbum);
                    }
                    else
                    {
                        SyncLeftPanelVisibility();
                    }
                }
                else if (_selectedTrack != null)
                {
                    LoadTrackDetails(_selectedTrack);
                }

                await RefreshLibraryMissingMetadataStateAsync();

                string msg = failedCount > 0
                    ? $"Se incrustaron exitosamente los metadatos faltantes (BPM, Clave Camelot, etc.) en {embeddedCount} archivo(s). ({failedCount} archivo(s) omitidos por estar bloqueados)."
                    : $"Se incrustaron exitosamente los metadatos faltantes (BPM, Clave Camelot, etc.) en {embeddedCount} archivo(s) de audio.";

                ShowInfoDialog("¡Metadatos Faltantes Incrustados!", msg);
            }
            finally
            {
                EmbedAllMissingToolbarButton.IsEnabled = true;
                ReanalyzeAllHarmonicButton.IsEnabled = true;
            }
        }

        private async void ReanalyzeSingleHarmonic_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedTrack == null || string.IsNullOrWhiteSpace(_selectedTrack.FilePath) || !File.Exists(_selectedTrack.FilePath))
                return;

            var track = _selectedTrack;
            double oldBpm = track.Bpm;
            string oldKey = Helpers.CamelotColorConverter.NormalizeCamelotKey(track.CamelotKey);

            ReanalyzeSingleHarmonicButton.IsEnabled = false;
            ReanalyzeSingleHarmonicText.Text = "Analizando audio (DSP)...";

            try
            {
                var (newBpm, newKey, hasUnembeddedDiff) = await Task.Run(() =>
                    Helpers.HarmonicAnalysisHelper.ComputeTrackHarmonicSync(track, forceDsp: true));

                // Mutar Track estrictamente en el hilo UI para no disparar INotifyPropertyChanged desde otro hilo
                if (newBpm > 0) track.Bpm = newBpm;
                if (!string.IsNullOrEmpty(newKey)) track.CamelotKey = newKey;
                if (hasUnembeddedDiff) track.HasUnembeddedMetadata = true;

                var vm = MainViewModel.Instance;
                if (vm != null)
                {
                    await vm.DbService.InsertTracksAsync(_allTracks);
                    vm.NotifyTrackMetadataChanged(track);
                    if (vm.CurrentTrack == track)
                    {
                        vm.UpdateCurrentTrackTechnicalInfo();
                    }
                }

                LoadTrackDetails(track);
                await RefreshLibraryMissingMetadataStateAsync();

                string oldKeyStr = string.IsNullOrEmpty(oldKey) ? "-" : oldKey;
                string newKeyStr = string.IsNullOrEmpty(newKey) ? "-" : newKey;
                string pendingNote = track.HasUnembeddedMetadata
                    ? "\n\nPulsa 'Incrustar Metadatos Faltantes' para escribir estos valores corregidos directamente en el archivo físico."
                    : "\n\nLas etiquetas del archivo físico ya coinciden con este análisis.";

                ShowInfoDialog("¡Re-análisis DSP Completado!",
                    $"Anterior: {oldBpm:0} BPM | Clave {oldKeyStr}\nNuevo (Offline DSP): {newBpm:0} BPM | Clave {newKeyStr}{pendingNote}");
            }
            catch (Exception ex)
            {
                ShowInfoDialog("Error en análisis DSP", $"No se pudo analizar el audio: {ex.Message}");
            }
            finally
            {
                ReanalyzeSingleHarmonicText.Text = "Reanalizar BPM / Clave (DSP)";
                ReanalyzeSingleHarmonicButton.IsEnabled = true;
            }
        }

        private async void ReanalyzeAllHarmonic_Click(object sender, RoutedEventArgs e)
        {
            if (_isHarmonicBatchRunning)
            {
                _harmonicBatchCts?.Cancel();
                ReanalyzeAllHarmonicButton.IsEnabled = false;
                ReanalyzeAllHarmonicText.Text = "Deteniendo...";
                return;
            }

            var targets = _allTracks
                .Where(t => t != null && !t.IsDiscHeader && !string.IsNullOrWhiteSpace(t.FilePath) && File.Exists(t.FilePath))
                .ToList();

            if (targets.Count == 0) return;

            _isHarmonicBatchRunning = true;
            _harmonicBatchCts?.Dispose();
            _harmonicBatchCts = new CancellationTokenSource();
            var ct = _harmonicBatchCts.Token;

            ReanalyzeSingleHarmonicButton.IsEnabled = false;
            EmbedAllMissingToolbarButton.IsEnabled = false;
            ReanalyzeAllHarmonicText.Text = $"Detener (0/{targets.Count})";

            int processed = 0;
            int changedCount = 0;
            int failedCount = 0;
            var changedTracks = new ConcurrentBag<Track>();
            var uiQueue = new ConcurrentQueue<(Track track, double bpm, string key, bool hasUnembedded)>();
            var vm = MainViewModel.Instance;
            int parallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

            int lastSavedCount = 0;
            Task activeDbSaveTask = Task.CompletedTask;
            Exception? unexpectedError = null;

            void DrainUiUpdates(bool allowDbCheckpoint)
            {
                while (uiQueue.TryDequeue(out var item))
                {
                    if (item.bpm > 0) item.track.Bpm = item.bpm;
                    if (!string.IsNullOrEmpty(item.key)) item.track.CamelotKey = item.key;
                    if (item.hasUnembedded) item.track.HasUnembeddedMetadata = true;
                }

                int done = Volatile.Read(ref processed);
                if (_isHarmonicBatchRunning && !ct.IsCancellationRequested)
                {
                    ReanalyzeAllHarmonicText.Text = $"Detener ({done}/{targets.Count})";
                }

                if (allowDbCheckpoint && vm != null && done - lastSavedCount >= 100 && activeDbSaveTask.IsCompleted)
                {
                    lastSavedCount = done;
                    var snapshot = _allTracks.ToList();
                    activeDbSaveTask = Task.Run(async () =>
                    {
                        try { await vm.DbService.InsertTracksAsync(snapshot); } catch { }
                    });
                }
            }

            var uiTimer = DispatcherQueue.CreateTimer();
            uiTimer.Interval = TimeSpan.FromMilliseconds(180);
            uiTimer.Tick += (_, _) => DrainUiUpdates(allowDbCheckpoint: true);
            uiTimer.Start();

            try
            {
                Helpers.HarmonicAnalysisHelper.SetBackgroundAnalysisPaused(true);
                await Task.Run(async () =>
                {
                    await Parallel.ForEachAsync(
                        targets,
                        new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct },
                        (track, token) =>
                        {
                            try
                            {
                                token.ThrowIfCancellationRequested();

                                double prevBpm = track.Bpm;
                                string prevKey = Helpers.CamelotColorConverter.NormalizeCamelotKey(track.CamelotKey);

                                var (newBpm, newKey, hasUnembeddedDiff) =
                                    Helpers.HarmonicAnalysisHelper.ComputeTrackHarmonicSync(track, forceDsp: true);

                                bool changed = Math.Abs(prevBpm - newBpm) >= 0.5
                                            || !string.Equals(prevKey, newKey, StringComparison.OrdinalIgnoreCase)
                                            || hasUnembeddedDiff;

                                if (changed)
                                {
                                    Interlocked.Increment(ref changedCount);
                                    changedTracks.Add(track);
                                }

                                uiQueue.Enqueue((track, newBpm, newKey, hasUnembeddedDiff));
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch
                            {
                                Interlocked.Increment(ref failedCount);
                            }
                            finally
                            {
                                Interlocked.Increment(ref processed);
                            }

                            return ValueTask.CompletedTask;
                        });
                });
            }
            catch (OperationCanceledException)
            {
                // Cancelación limpia solicitada por el usuario o cierre de ventana
            }
            catch (Exception ex)
            {
                unexpectedError = ex;
            }
            finally
            {
                Helpers.HarmonicAnalysisHelper.SetBackgroundAnalysisPaused(false);
                uiTimer.Stop();
                try { await activeDbSaveTask; } catch { }

                // Aplicar el lote final estrictamente en el hilo UI antes de persistir
                DrainUiUpdates(allowDbCheckpoint: false);

                if (vm != null)
                {
                    try { await vm.DbService.InsertTracksAsync(_allTracks); } catch { }
                    var modifiedList = changedTracks.ToList();
                    if (modifiedList.Count > 0)
                    {
                        vm.NotifyTracksMetadataChanged(modifiedList);
                        if (vm.CurrentTrack != null && modifiedList.Contains(vm.CurrentTrack))
                        {
                            vm.UpdateCurrentTrackTechnicalInfo();
                        }
                    }
                }

                _isHarmonicBatchRunning = false;
                ReanalyzeAllHarmonicText.Text = "Reanalizar BPM / Clave";
                ReanalyzeAllHarmonicButton.IsEnabled = true;
                ReanalyzeSingleHarmonicButton.IsEnabled = true;
                EmbedAllMissingToolbarButton.IsEnabled = true;

                if (_isAlbumMode && _selectedAlbum != null)
                {
                    LoadAlbumDetails(_selectedAlbum);
                }
                else if (!_isAlbumMode && _selectedTrack != null)
                {
                    LoadTrackDetails(_selectedTrack);
                }

                await RefreshLibraryMissingMetadataStateAsync();

                int pendingEmbeds = _allTracks.Count(t => t.HasUnembeddedMetadata);
                bool wasCancelled = ct.IsCancellationRequested;
                string title = unexpectedError != null
                    ? "Re-análisis DSP Interrumpido"
                    : (wasCancelled ? "Re-análisis DSP Detenido" : "¡Re-análisis DSP Completado!");

                string summary = $"Se analizaron {processed} de {targets.Count} pistas con el motor DSP offline ({changedCount} actualizadas).";
                if (failedCount > 0)
                {
                    summary += $"\n({failedCount} archivo(s) omitidos por no poder decodificarse).";
                }
                if (unexpectedError != null)
                {
                    summary += $"\nDetalle: {unexpectedError.Message}";
                }
                summary += "\n\n";
                summary += pendingEmbeds > 0
                    ? $"Hay {pendingEmbeds} archivo(s) con datos nuevos o corregidos listos para guardarse en disco. Pulsa 'Incrustar Metadatos Faltantes ({pendingEmbeds})' en la barra superior cuando quieras escribirlos en tus archivos."
                    : "Todos los archivos físicos ya coinciden con el análisis DSP.";

                try
                {
                    if (Content?.XamlRoot != null)
                    {
                        ShowInfoDialog(title, summary);
                    }
                }
                catch { }
            }
        }

        private async void OpenExternalFile_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.SuggestedStartLocation = PickerLocationId.MusicLibrary;
            picker.FileTypeFilter.Add(".mp3");
            picker.FileTypeFilter.Add(".flac");
            picker.FileTypeFilter.Add(".wav");
            picker.FileTypeFilter.Add(".m4a");
            picker.FileTypeFilter.Add(".aac");
            picker.FileTypeFilter.Add(".ogg");
            picker.FileTypeFilter.Add(".opus");

            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                if (_isAlbumMode)
                {
                    SwitchToMode(false);
                }

                var existing = _allTracks.FirstOrDefault(t => t.FilePath.Equals(file.Path, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    TracksListView.SelectedItem = existing;
                    TracksListView.ScrollIntoView(existing);
                }
                else
                {
                    // Read embedded tags for external file before displaying
                    string extTitle = Path.GetFileNameWithoutExtension(file.Path);
                    string extArtist = "Desconocido";
                    string extAlbum = "Desconocido";
                    string extAlbumArtist = string.Empty;
                    string extGenre = string.Empty;
                    int extYear = 0;
                    int extTrack = 0;
                    string extDisc = string.Empty;
                    string extRelType = Helpers.ReleaseTypeHelper.TypeAlbum;
                    double extBpm = 0;
                    string extCamelot = string.Empty;

                    await Task.Run(() =>
                    {
                        try
                        {
                            using var tf = TagLib.File.Create(file.Path);
                            if (!string.IsNullOrWhiteSpace(tf.Tag.Title)) extTitle = tf.Tag.Title.Trim();
                            string a = Helpers.ArtistHelper.GetArtistsFromTag(tf.Tag);
                            if (!string.IsNullOrWhiteSpace(a) && !a.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)) extArtist = a;
                            if (!string.IsNullOrWhiteSpace(tf.Tag.Album)) extAlbum = tf.Tag.Album.Trim();
                            extAlbumArtist = Helpers.ArtistHelper.GetAlbumArtistsFromFile(tf);
                            if (!string.IsNullOrWhiteSpace(tf.Tag.FirstGenre)) extGenre = tf.Tag.FirstGenre.Trim();
                            if (tf.Tag.Year > 0) extYear = (int)tf.Tag.Year;
                            if (tf.Tag.Track > 0) extTrack = (int)tf.Tag.Track;
                            extDisc = Helpers.DiscMetadataHelper.GetDiscFromTag(tf);
                            string rt = Helpers.ReleaseTypeHelper.GetReleaseTypeFromTag(tf);
                            if (!string.IsNullOrEmpty(rt)) extRelType = rt;
                            var (b, k) = Helpers.HarmonicAnalysisHelper.ExtractHarmonicMetadataFromTag(tf);
                            extBpm = b;
                            extCamelot = k;
                        }
                        catch { }
                    });

                    var newTrack = new Track
                    {
                        Id = _allTracks.Count + 1,
                        FilePath = file.Path,
                        Title = extTitle,
                        Artist = extArtist,
                        AlbumArtist = extAlbumArtist,
                        Album = extAlbum,
                        Genre = extGenre,
                        Year = extYear,
                        TrackNumber = extTrack,
                        Disc = extDisc,
                        ReleaseType = extRelType,
                        Bpm = extBpm,
                        CamelotKey = extCamelot,
                        DisplayIndex = _allTracks.Count + 1
                    };
                    _allTracks.Insert(0, newTrack);
                    FilterAndDisplayTracks(forceListRefresh: true);
                    TracksListView.SelectedItem = newTrack;
                    TracksListView.ScrollIntoView(newTrack);
                }
            }
        }

        private void OpenInExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedTrack != null && File.Exists(_selectedTrack.FilePath))
            {
                try
                {
                    Process.Start("explorer.exe", $"/select,\"{_selectedTrack.FilePath}\"");
                }
                catch { }
            }
        }

        private async void ShowInfoDialog(string title, string content)
        {
            ContentDialog? dialog = null;
            try
            {
                if (this.Content?.XamlRoot == null) return;

                try
                {
                    _activeDialog?.Hide();
                }
                catch { }

                var rootTheme = (this.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Dark;
                dialog = new ContentDialog
                {
                    Title = title,
                    Content = content,
                    CloseButtonText = "Entendido",
                    RequestedTheme = rootTheme,
                    XamlRoot = this.Content.XamlRoot
                };
                _activeDialog = dialog;
                await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MetadataWindow] ShowInfoDialog skipped: {ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_activeDialog, dialog))
                {
                    _activeDialog = null;
                }
            }
        }

        private async void OpenLrcEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedTrack == null) return;
            var track = _selectedTrack;

            LrcTrackInfoText.Text = $"{track.Title} • {track.Artist}";

            string lyricsText;
            if (EditModePanel.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(EditLyricsBox.Text))
            {
                lyricsText = EditLyricsBox.Text;
            }
            else
            {
                lyricsText = _loadedLyrics ?? await LrcService.LoadRawLrcForTrackAsync(track) ?? string.Empty;
                if (!ReferenceEquals(_selectedTrack, track)) return;
            }

            LrcRawTextBox.Text = lyricsText;
            _activeLrcLines = new List<LrcLine>();
            LrcLinesListView.ItemsSource = null;

            InitializeLrcAudio();

            if (lyricsText.Contains("[") && lyricsText.Contains("]"))
            {
                var parsed = LrcService.Parse(lyricsText);
                if (parsed.Count > 0)
                {
                    _activeLrcLines = parsed;
                    LrcLinesListView.ItemsSource = _activeLrcLines;
                    LrcRawView.Visibility = Visibility.Collapsed;
                    LrcSyncView.Visibility = Visibility.Visible;
                }
                else
                {
                    LrcRawView.Visibility = Visibility.Visible;
                    LrcSyncView.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                LrcRawView.Visibility = Visibility.Visible;
                LrcSyncView.Visibility = Visibility.Collapsed;
            }

            LrcGeneratorOverlay.Visibility = Visibility.Visible;
        }

        private void CloseLrcEditor_Click(object sender, RoutedEventArgs e)
        {
            StopLrcPlayback();
            LrcGeneratorOverlay.Visibility = Visibility.Collapsed;
        }

        private void LrcGeneratorOverlay_PreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (LrcGeneratorOverlay.Visibility == Visibility.Visible &&
                LrcSyncView.Visibility == Visibility.Visible &&
                e.Key == Windows.System.VirtualKey.Space)
            {
                LrcStampCurrentLine_Click(sender, e);
                e.Handled = true;
            }
        }

        private void InitializeLrcAudio()
        {
            StopLrcPlayback();

            if (_selectedTrack == null || !File.Exists(_selectedTrack.FilePath)) return;

            try
            {
                _lrcStream = Bass.CreateStream(_selectedTrack.FilePath, 0, 0, BassFlags.Float);
                if (_lrcStream == 0) _lrcStream = Bass.CreateStream(_selectedTrack.FilePath, 0, 0, BassFlags.Default);
                if (_lrcStream != 0)
                {
                    long totalBytes = Bass.ChannelGetLength(_lrcStream, PositionFlags.Bytes);
                    double totalSecs = Bass.ChannelBytes2Seconds(_lrcStream, totalBytes);
                    LrcProgressSlider.Maximum = totalSecs > 0 ? totalSecs : 100;
                    LrcProgressSlider.Value = 0;

                    var totalSpan = TimeSpan.FromSeconds(totalSecs);
                    LrcTotalTimeText.Text = $"{((int)totalSpan.TotalMinutes):D2}:{totalSpan.Seconds:D2}.{(totalSpan.Milliseconds / 10):D2}";
                    LrcCurrentTimeText.Text = "00:00.00";
                    LrcPlayPauseIcon.Glyph = "\uE768";

                    _lrcTimer = this.DispatcherQueue.CreateTimer();
                    _lrcTimer.Interval = TimeSpan.FromMilliseconds(60);
                    _lrcTimer.Tick += (s, e) =>
                    {
                        if (_lrcStream != 0 && Bass.ChannelIsActive(_lrcStream) == PlaybackState.Playing)
                        {
                            long posBytes = Bass.ChannelGetPosition(_lrcStream, PositionFlags.Bytes);
                            double posSecs = Bass.ChannelBytes2Seconds(_lrcStream, posBytes);
                            LrcProgressSlider.Value = posSecs;
                            var posSpan = TimeSpan.FromSeconds(posSecs);
                            LrcCurrentTimeText.Text = $"{((int)posSpan.TotalMinutes):D2}:{posSpan.Seconds:D2}.{(posSpan.Milliseconds / 10):D2}";

                            if (_activeLrcLines.Count > 0)
                            {
                                int activeIdx = LrcService.FindActiveIndex(_activeLrcLines, posSpan);
                                for (int i = 0; i < _activeLrcLines.Count; i++)
                                {
                                    _activeLrcLines[i].IsActive = (i == activeIdx);
                                }
                            }
                        }
                    };
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error initializing preview audio: {ex.Message}");
            }
        }

        private void StopLrcPlayback()
        {
            _lrcTimer?.Stop();
            _lrcTimer = null;
            if (_lrcStream != 0)
            {
                Bass.ChannelStop(_lrcStream);
                Bass.StreamFree(_lrcStream);
                _lrcStream = 0;
            }
            if (LrcPlayPauseIcon != null) LrcPlayPauseIcon.Glyph = "\uE768";
        }

        private void LrcPlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (_lrcStream == 0) return;

            if (Bass.ChannelIsActive(_lrcStream) == PlaybackState.Playing)
            {
                Bass.ChannelPause(_lrcStream);
                LrcPlayPauseIcon.Glyph = "\uE768";
                _lrcTimer?.Stop();
            }
            else
            {
                Bass.ChannelPlay(_lrcStream);
                LrcPlayPauseIcon.Glyph = "\uE769";
                _lrcTimer?.Start();
            }
        }

        private void LrcProgressSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (_lrcStream != 0 && Math.Abs(e.NewValue - Bass.ChannelBytes2Seconds(_lrcStream, Bass.ChannelGetPosition(_lrcStream, PositionFlags.Bytes))) > 1.0)
            {
                long targetBytes = Bass.ChannelSeconds2Bytes(_lrcStream, e.NewValue);
                Bass.ChannelSetPosition(_lrcStream, targetBytes);
            }
        }

        private static bool IsLrcMetadataHeaderLine(string line)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(line, @"^\[(ti|ar|al|by|au|length|offset|re|ve):.*\]$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private void LrcStartSync_Click(object sender, RoutedEventArgs e)
        {
            string raw = LrcRawTextBox.Text ?? string.Empty;
            var lines = raw.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
                           .Select(l => l.Trim())
                           .Where(l => !string.IsNullOrEmpty(l) && !IsLrcMetadataHeaderLine(l))
                           .ToList();

            if (lines.Count == 0)
            {
                ShowInfoDialog("Letra vacía", "Por favor pega la letra de la canción antes de comenzar a marcar tiempos.");
                return;
            }

            _activeLrcLines = new List<LrcLine>();
            foreach (var lineText in lines)
            {
                var parsedList = LrcService.Parse(lineText);
                if (parsedList.Count > 0)
                {
                    foreach (var p in parsedList)
                    {
                        _activeLrcLines.Add(p);
                    }
                }
                else
                {
                    _activeLrcLines.Add(new LrcLine
                    {
                        Timestamp = TimeSpan.Zero,
                        Text = lineText
                    });
                }
            }

            LrcLinesListView.ItemsSource = null;
            LrcLinesListView.ItemsSource = _activeLrcLines;
            if (_activeLrcLines.Count > 0)
            {
                LrcLinesListView.SelectedIndex = 0;
            }

            LrcRawView.Visibility = Visibility.Collapsed;
            LrcSyncView.Visibility = Visibility.Visible;

            if (_lrcStream != 0 && Bass.ChannelIsActive(_lrcStream) != PlaybackState.Playing)
            {
                Bass.ChannelPlay(_lrcStream);
                LrcPlayPauseIcon.Glyph = "\uE769";
                _lrcTimer?.Start();
            }
        }

        private void LrcBackToRaw_Click(object sender, RoutedEventArgs e)
        {
            LrcSyncView.Visibility = Visibility.Collapsed;
            LrcRawView.Visibility = Visibility.Visible;
        }

        private void LrcStampCurrentLine_Click(object sender, RoutedEventArgs e)
        {
            if (_activeLrcLines == null || _activeLrcLines.Count == 0) return;

            int idx = LrcLinesListView.SelectedIndex;
            if (idx < 0) idx = 0;

            if (idx >= 0 && idx < _activeLrcLines.Count)
            {
                TimeSpan curPos = TimeSpan.Zero;
                if (_lrcStream != 0)
                {
                    long posBytes = Bass.ChannelGetPosition(_lrcStream, PositionFlags.Bytes);
                    double posSecs = Bass.ChannelBytes2Seconds(_lrcStream, posBytes);
                    curPos = TimeSpan.FromSeconds(posSecs);
                }

                _activeLrcLines[idx].Timestamp = curPos;

                int nextIdx = idx + 1;
                if (nextIdx < _activeLrcLines.Count)
                {
                    LrcLinesListView.SelectedIndex = nextIdx;
                    LrcLinesListView.ScrollIntoView(_activeLrcLines[nextIdx]);
                }
                else
                {
                    LrcLinesListView.SelectedIndex = _activeLrcLines.Count - 1;
                }
            }
        }

        private void LrcStampSingleLine_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is LrcLine line)
            {
                if (_lrcStream != 0)
                {
                    long posBytes = Bass.ChannelGetPosition(_lrcStream, PositionFlags.Bytes);
                    double posSecs = Bass.ChannelBytes2Seconds(_lrcStream, posBytes);
                    line.Timestamp = TimeSpan.FromSeconds(posSecs);
                }
            }
        }

        private void LrcLine_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is LrcLine line && line.Timestamp > TimeSpan.Zero)
            {
                if (_lrcStream != 0)
                {
                    long targetBytes = Bass.ChannelSeconds2Bytes(_lrcStream, line.Timestamp.TotalSeconds);
                    Bass.ChannelSetPosition(_lrcStream, targetBytes);
                }
            }
        }

        private async void SaveLrc_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedTrack == null) return;
            var track = _selectedTrack;

            string finalLrc;
            if (LrcSyncView.Visibility == Visibility.Visible && _activeLrcLines.Count > 0)
            {
                finalLrc = LrcService.Format(_activeLrcLines, track.Title, track.Artist, track.Album);
            }
            else
            {
                finalLrc = LrcRawTextBox.Text ?? string.Empty;
            }

            StopLrcPlayback();

            if (!string.IsNullOrWhiteSpace(finalLrc))
            {
                string trimmedLrc = finalLrc.Trim();
                if (File.Exists(track.FilePath))
                {
                    try
                    {
                        var (fs, wt) = await ExecuteWithPlaybackFileUnlockedAsync(new[] { track.FilePath }, () =>
                        {
                            using var tfile = TagLib.File.Create(track.FilePath);
                            bool isFlac = track.FilePath.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) || tfile is TagLib.Flac.File;
                            if (isFlac) tfile.RemoveTags(TagLib.TagTypes.Id3v1 | TagLib.TagTypes.Id3v2);
                            tfile.Tag.Lyrics = trimmedLrc;
                            if (isFlac) tfile.RemoveTags(TagLib.TagTypes.Id3v1 | TagLib.TagTypes.Id3v2);
                            tfile.Save();
                            var fi = new FileInfo(track.FilePath);
                            return fi.Exists ? (fi.Length, fi.LastWriteTimeUtc.Ticks) : (0L, 0L);
                        });
                        if (fs > 0) track.FileSize = fs;
                        if (wt > 0) track.LastWriteTimeUtcTicks = wt;
                    }
                    catch { }
                }

                await LrcService.SaveLrcForTrackAsync(track, trimmedLrc, embedIntoFile: false);
                if (ReferenceEquals(_selectedTrack, track))
                {
                    _loadedLyrics = trimmedLrc;
                    if (EditModePanel.Visibility == Visibility.Visible)
                    {
                        EditLyricsBox.Text = trimmedLrc;
                    }
                    DisplayLyricsStatusText.Text = (trimmedLrc.Contains("[") && trimmedLrc.Contains("]"))
                        ? "Letra sincronizada (LRC)"
                        : "Letra disponible (Texto plano)";
                }
                MainViewModel.Instance?.NotifyLyricsChanged(track);
            }

            LrcGeneratorOverlay.Visibility = Visibility.Collapsed;
            ShowInfoDialog("LRC Guardado", "La letra sincronizada con marcas de tiempo se ha generado y guardado correctamente.");
        }

        private void MetadataWorkspaceGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double w = e.NewSize.Width;
            double h = e.NewSize.Height;
            if (w <= 0) return;

            if (LrcGeneratorOverlay != null)
            {
                LrcGeneratorOverlay.Padding = w < 640 ? new Thickness(12) : new Thickness(32);
            }

            if (w < 720)
            {
                MetadataWorkspaceGrid.Padding = new Thickness(12, 10, 12, 12);
                MetaLeftCol.Width = new GridLength(1, GridUnitType.Star);
                MetaSepCol.Width = new GridLength(0);
                MetaRightCol.Width = new GridLength(0);

                Grid.SetRow(LeftMetadataScrollViewer, 0);
                Grid.SetRowSpan(LeftMetadataScrollViewer, 1);
                Grid.SetColumn(LeftMetadataScrollViewer, 0);
                LeftMetadataScrollViewer.MaxHeight = h > 200 ? Math.Max(220, h * 0.44) : 300;
                LeftMetadataScrollViewer.Padding = new Thickness(0);

                MetadataVerticalSeparator.Visibility = Visibility.Collapsed;

                Grid.SetRow(RightMetadataPanelGrid, 2);
                Grid.SetRowSpan(RightMetadataPanelGrid, 1);
                Grid.SetColumn(RightMetadataPanelGrid, 0);
                RightMetadataPanelGrid.Margin = new Thickness(0, 10, 0, 0);

                CoverArtBorder.Width = 170;
                CoverArtBorder.Height = 170;
            }
            else
            {
                bool isCompactSide = w < 960;
                MetadataWorkspaceGrid.Padding = isCompactSide ? new Thickness(14, 12, 14, 12) : new Thickness(24, 18, 24, 18);
                double leftW = isCompactSide ? 268 : 360;
                double coverSize = isCompactSide ? 236 : 320;

                MetaLeftCol.Width = new GridLength(leftW);
                MetaSepCol.Width = GridLength.Auto;
                MetaRightCol.Width = new GridLength(1, GridUnitType.Star);

                Grid.SetRow(LeftMetadataScrollViewer, 0);
                Grid.SetRowSpan(LeftMetadataScrollViewer, 3);
                Grid.SetColumn(LeftMetadataScrollViewer, 0);
                LeftMetadataScrollViewer.MaxHeight = double.PositiveInfinity;
                LeftMetadataScrollViewer.Padding = new Thickness(0, 0, 12, 0);

                MetadataVerticalSeparator.Visibility = Visibility.Visible;

                Grid.SetRow(RightMetadataPanelGrid, 0);
                Grid.SetRowSpan(RightMetadataPanelGrid, 3);
                Grid.SetColumn(RightMetadataPanelGrid, 2);
                RightMetadataPanelGrid.Margin = new Thickness(0);

                CoverArtBorder.Width = coverSize;
                CoverArtBorder.Height = coverSize;
            }
        }
    }
}
