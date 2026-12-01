using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using KakiEQ_WinUI.Helpers;
using KakiEQ_WinUI.Models;
using KakiEQ_WinUI.ViewModels;

namespace KakiEQ_WinUI.Views
{
    public sealed partial class AlbumsView : Page
    {
        public AlbumsViewModel? ViewModel => (DataContext as AlbumsViewModel) ?? MainViewModel.Instance?.AlbumsVm;

        public AlbumsView()
        {
            if (MainViewModel.Instance != null)
            {
                DataContext = MainViewModel.Instance.AlbumsVm;
            }
            InitializeComponent();
            DataContextChanged += (s, e) =>
            {
                Bindings?.Update();
                UpdateFilterButtonsVisuals();
            };
            ActualThemeChanged += (s, e) => UpdateFilterButtonsVisuals();
            Loaded += (s, e) => UpdateFilterButtonsVisuals();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is AlbumsViewModel vm && DataContext != vm)
            {
                DataContext = vm;
                Bindings?.Update();
            }
            UpdateFilterButtonsVisuals();
            FluidAnimationHelper.PlayPageEntranceAnimation(this);
        }

        private void Album_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is AlbumItem album)
            {
                MainViewModel.Instance?.NavigateToAlbum(album.Title, album.Artist);
            }
        }

        private void BtnFilterAll_Click(object sender, RoutedEventArgs e)
        {
            ViewModel?.FilterAllCommand.Execute(null);
            UpdateFilterButtonsVisuals();
        }

        private void BtnFilterSingle_Click(object sender, RoutedEventArgs e)
        {
            ViewModel?.FilterSingleCommand.Execute(null);
            UpdateFilterButtonsVisuals();
        }

        private void BtnFilterEp_Click(object sender, RoutedEventArgs e)
        {
            ViewModel?.FilterEpCommand.Execute(null);
            UpdateFilterButtonsVisuals();
        }

        private void BtnFilterAlbum_Click(object sender, RoutedEventArgs e)
        {
            ViewModel?.FilterAlbumCommand.Execute(null);
            UpdateFilterButtonsVisuals();
        }

        private void UpdateFilterButtonsVisuals()
        {
            if (ViewModel == null) return;

            ApplyFilterButtonStyle(BtnFilterAll, ViewModel.IsFilterAll);
            ApplyFilterButtonStyle(BtnFilterSingle, ViewModel.IsFilterSingle);
            ApplyFilterButtonStyle(BtnFilterEp, ViewModel.IsFilterEp);
            ApplyFilterButtonStyle(BtnFilterAlbum, ViewModel.IsFilterAlbum);
        }

        private Brush? ResolveThemeBrush(string key)
        {
            string themeKey = ActualTheme == ElementTheme.Light ? "Light" : "Dark";
            if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out object? dictObj)
                && dictObj is ResourceDictionary dict
                && dict.TryGetValue(key, out object? val)
                && val is Brush b)
            {
                return b;
            }
            if (Application.Current.Resources.TryGetValue(key, out object? fallback) && fallback is Brush fb)
            {
                return fb;
            }
            return null;
        }

        private void ApplyFilterButtonStyle(Button? btn, bool isActive)
        {
            if (btn == null) return;

            if (isActive)
            {
                Brush accentBrush = ResolveThemeBrush("AppAccent")
                    ?? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 187, 134, 252));
                btn.Background = accentBrush;
                btn.BorderBrush = accentBrush;

                var fgBrush = ActualTheme == ElementTheme.Light
                    ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255))
                    : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 18, 18, 18));
                if (btn.Content is StackPanel sp)
                {
                    foreach (var child in sp.Children)
                    {
                        if (child is TextBlock tb) tb.Foreground = fgBrush;
                        if (child is FontIcon fi) fi.Foreground = fgBrush;
                    }
                }
            }
            else
            {
                if (ResolveThemeBrush("AppSurfaceElevated") is Brush elevatedBrush)
                    btn.Background = elevatedBrush;

                if (ResolveThemeBrush("AppBorder") is Brush borderBrush)
                    btn.BorderBrush = borderBrush;

                if (ResolveThemeBrush("AppTextSecondary") is Brush textSecBrush)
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

        private void AlbumsHeaderGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (AlbumsSearchCountPanel == null) return;
            if (e.NewSize.Width < 680)
            {
                Grid.SetRow(AlbumsSearchCountPanel, 1);
                Grid.SetColumn(AlbumsSearchCountPanel, 0);
                Grid.SetColumnSpan(AlbumsSearchCountPanel, 2);
                AlbumsSearchCountPanel.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                Grid.SetRow(AlbumsSearchCountPanel, 0);
                Grid.SetColumn(AlbumsSearchCountPanel, 1);
                Grid.SetColumnSpan(AlbumsSearchCountPanel, 1);
                AlbumsSearchCountPanel.HorizontalAlignment = HorizontalAlignment.Right;
            }
        }
    }
}
