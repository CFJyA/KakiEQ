using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace KakiEQ_WinUI.Helpers
{
    /// <summary>
    /// Provides 100% hit-test-safe XAML transitions, responsive full-width GridView column sizing,
    /// and GPU-accelerated Composition micro-interactions (hover elevation, border illumination, page entrance).
    /// </summary>
    public static class FluidAnimationHelper
    {
        // ====================================================================
        // 1. ATTACHED PROPERTY: IsFluidLayoutEnabled (Safe XAML Reposition Transitions)
        // ====================================================================
        public static readonly DependencyProperty IsFluidLayoutEnabledProperty =
            DependencyProperty.RegisterAttached(
                "IsFluidLayoutEnabled",
                typeof(bool),
                typeof(FluidAnimationHelper),
                new PropertyMetadata(false, OnIsFluidLayoutEnabledChanged));

        public static bool GetIsFluidLayoutEnabled(DependencyObject obj) =>
            (bool)obj.GetValue(IsFluidLayoutEnabledProperty);

        public static void SetIsFluidLayoutEnabled(DependencyObject obj, bool value) =>
            obj.SetValue(IsFluidLayoutEnabledProperty, value);

        private static void OnIsFluidLayoutEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement element && e.NewValue is bool enabled && enabled)
            {
                EnsureSafeRepositionTransition(element);
            }
        }

        // ====================================================================
        // 2. ATTACHED PROPERTY: EnableGridViewReflow (100% Full-Width Responsive Grid + Smooth Reflow)
        // ====================================================================
        public static readonly DependencyProperty EnableGridViewReflowProperty =
            DependencyProperty.RegisterAttached(
                "EnableGridViewReflow",
                typeof(bool),
                typeof(FluidAnimationHelper),
                new PropertyMetadata(false, OnEnableGridViewReflowChanged));

        public static bool GetEnableGridViewReflow(DependencyObject obj) =>
            (bool)obj.GetValue(EnableGridViewReflowProperty);

        public static void SetEnableGridViewReflow(DependencyObject obj, bool value) =>
            obj.SetValue(EnableGridViewReflowProperty, value);

        private static void OnEnableGridViewReflowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is GridView gridView && e.NewValue is bool enabled && enabled)
            {
                gridView.Loaded -= GridView_ResponsiveSizeChanged;
                gridView.Loaded += GridView_ResponsiveSizeChanged;
                gridView.SizeChanged -= GridView_ResponsiveSizeChanged;
                gridView.SizeChanged += GridView_ResponsiveSizeChanged;
            }
        }

        private static readonly DependencyProperty LastReflowWidthProperty =
            DependencyProperty.RegisterAttached("LastReflowWidth", typeof(double), typeof(FluidAnimationHelper), new PropertyMetadata(0.0));

        private static void GridView_ResponsiveSizeChanged(object sender, RoutedEventArgs e)
        {
            if (sender is GridView gridView && gridView.Visibility == Visibility.Visible)
            {
                double curW = gridView.ActualWidth;
                if (curW <= 100) return;

                double lastW = (double)gridView.GetValue(LastReflowWidthProperty);
                if (Math.Abs(curW - lastW) < 0.75 && e is SizeChangedEventArgs)
                    return;

                gridView.SetValue(LastReflowWidthProperty, curW);
                UpdateGridViewFullWidthItems(gridView);
            }
        }

        /// <summary>
        /// Dynamically adjusts ItemsWrapGrid.ItemWidth and ItemHeight so that cards always fill 100%
        /// of the horizontal space with zero wasted gap on the right while maintaining exact 1:1 square covers.
        /// </summary>
        public static void UpdateGridViewFullWidthItems(GridView gridView)
        {
            try
            {
                if (gridView.Visibility != Visibility.Visible || gridView.ActualWidth <= 100) return;
                if (gridView.ItemsPanelRoot is not ItemsWrapGrid wrapGrid) return;

                // Do not override fixed small side-grids (like AlbumDetailView's 330px "More by Artist" grid or ArtistDetailView's 145x200 tiles)
                if (!double.IsNaN(gridView.Width) && gridView.Width <= 400) return;
                if (gridView.Name == "ArtistAlbumsGridView") return;

                double availWidth = gridView.ActualWidth - gridView.Padding.Left - gridView.Padding.Right - 2.0;
                if (availWidth <= 120) return;

                string name = gridView.Name ?? string.Empty;
                bool isHomeGrid = name is "HistoryGridView" or "SuggestedGridView" or "FavoriteGridView";
                bool isArtistsGrid = name == "ArtistsGridView";

                int columns;
                if (isHomeGrid)
                {
                    // Home grids have up to 10 items: 10 columns on ultra-wide, 5 on standard desktop, 4/3/2 on narrower windows
                    if (availWidth >= 1420)
                        columns = 10;
                    else if (availWidth >= 760)
                        columns = 5;
                    else if (availWidth >= 560)
                        columns = 4;
                    else if (availWidth >= 380)
                        columns = 3;
                    else
                        columns = 2;
                }
                else if (isArtistsGrid)
                {
                    int minCols = availWidth < 290 ? 1 : (availWidth < 430 ? 2 : 3);
                    columns = Math.Max(minCols, (int)Math.Round(availWidth / 172.0));
                }
                else
                {
                    // Albums, Playlists: target ~172px per card, minimum 2 columns on very thin windows
                    int minCols = availWidth < 380 ? 2 : 3;
                    columns = Math.Max(minCols, (int)Math.Round(availWidth / 172.0));
                }

                double exactItemWidth = Math.Floor(availWidth / columns);
                if (exactItemWidth < 100) exactItemWidth = 100;

                // Outer Border Margin="5" (10px V, 10px H), cover Border Margin="1,1,1,0" (2px H, 1px top),
                // footer Row 1 Margin="1,0,1,1" (1px bottom) + explicit footer height:
                // Albums/Home = 52px -> ItemHeight = ItemWidth + 52 -> CoverWidth == CoverHeight == ItemWidth - 12 (strict 1:1)
                // Playlists   = 56px -> ItemHeight = ItemWidth + 56 -> CoverWidth == CoverHeight == ItemWidth - 12 (strict 1:1)
                double exactItemHeight;
                if (isArtistsGrid)
                {
                    exactItemHeight = Math.Clamp(Math.Floor(exactItemWidth + 24.0), 178.0, 212.0);
                }
                else if (name == "PlaylistsGridView")
                {
                    exactItemHeight = Math.Floor(exactItemWidth + 56.0);
                }
                else
                {
                    exactItemHeight = Math.Floor(exactItemWidth + 52.0);
                }

                if (Math.Abs(wrapGrid.ItemWidth - exactItemWidth) >= 1.0 ||
                    Math.Abs(wrapGrid.ItemHeight - exactItemHeight) >= 1.0)
                {
                    wrapGrid.ItemWidth = exactItemWidth;
                    wrapGrid.ItemHeight = exactItemHeight;
                }
            }
            catch { }
        }

        // ====================================================================
        // 3. ATTACHED PROPERTY: HoverMode ("Card", "Button", "Icon", "Fab", "Nav")
        // ====================================================================
        public static readonly DependencyProperty HoverModeProperty =
            DependencyProperty.RegisterAttached(
                "HoverMode",
                typeof(string),
                typeof(FluidAnimationHelper),
                new PropertyMetadata(null, OnHoverModeChanged));

        public static string? GetHoverMode(DependencyObject obj) =>
            (string?)obj.GetValue(HoverModeProperty);

        public static void SetHoverMode(DependencyObject obj, string? value) =>
            obj.SetValue(HoverModeProperty, value);

        private static void OnHoverModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement element && e.NewValue is string mode && !string.IsNullOrEmpty(mode))
            {
                AttachHoverBehavior(element, mode);
            }
        }

        private static void EnsureSafeRepositionTransition(FrameworkElement element)
        {
            // Keep generic inner Grids/Borders free of RepositionThemeTransition so scrolling
            // and layout passes remain 120 FPS stutter-free; GridView.ItemContainerTransitions
            // handles card reflow animations when maximizing/restoring the window.
        }

        private static readonly SolidColorBrush HoverCardBorderBrush =
            new(Windows.UI.Color.FromArgb(220, 187, 134, 252)); // #BB86FC glow

        private static readonly SolidColorBrush HoverNavBackgroundBrush =
            new(Windows.UI.Color.FromArgb(32, 187, 134, 252));

        private static readonly SolidColorBrush HoverIconBackgroundBrush =
            new(Windows.UI.Color.FromArgb(36, 187, 134, 252));

        private static readonly SolidColorBrush TransparentBrush =
            new(Microsoft.UI.Colors.Transparent);

        private static readonly DependencyProperty OriginalStrokeProperty =
            DependencyProperty.RegisterAttached("OriginalStroke", typeof(Brush), typeof(FluidAnimationHelper), new PropertyMetadata(null));

        private static readonly DependencyProperty OriginalStrokeThicknessProperty =
            DependencyProperty.RegisterAttached("OriginalStrokeThickness", typeof(double), typeof(FluidAnimationHelper), new PropertyMetadata(1.2));

        private static readonly DependencyProperty IsCurrentlyHoveredProperty =
            DependencyProperty.RegisterAttached("IsCurrentlyHovered", typeof(bool), typeof(FluidAnimationHelper), new PropertyMetadata(false));

        private static readonly DependencyProperty IsCurrentlyPressedProperty =
            DependencyProperty.RegisterAttached("IsCurrentlyPressed", typeof(bool), typeof(FluidAnimationHelper), new PropertyMetadata(false));

        private static readonly DependencyProperty IsHoverAttachedProperty =
            DependencyProperty.RegisterAttached("IsHoverAttached", typeof(bool), typeof(FluidAnimationHelper), new PropertyMetadata(false));

        private static readonly DependencyProperty AnimGenerationProperty =
            DependencyProperty.RegisterAttached("AnimGeneration", typeof(int), typeof(FluidAnimationHelper), new PropertyMetadata(0));

        private static readonly DependencyProperty IsTranslationPreparedProperty =
            DependencyProperty.RegisterAttached("IsTranslationPrepared", typeof(bool), typeof(FluidAnimationHelper), new PropertyMetadata(false));

        private static readonly DependencyProperty CachedBorderRectProperty =
            DependencyProperty.RegisterAttached("CachedBorderRect", typeof(Rectangle), typeof(FluidAnimationHelper), new PropertyMetadata(null));

        private static void EnsureTranslationPrepared(UIElement element)
        {
            if (!(bool)element.GetValue(IsTranslationPreparedProperty))
            {
                ElementCompositionPreview.SetIsTranslationEnabled(element, true);
                element.SetValue(IsTranslationPreparedProperty, true);
            }
        }

        private static int NextGeneration(DependencyObject element)
        {
            int next = (int)element.GetValue(AnimGenerationProperty) + 1;
            element.SetValue(AnimGenerationProperty, next);
            return next;
        }

        private static void AttachHoverBehavior(FrameworkElement element, string mode)
        {
            element.SetValue(HoverModeProperty, mode);
            if ((bool)element.GetValue(IsHoverAttachedProperty))
                return;

            element.SetValue(IsHoverAttachedProperty, true);

            void ApplyRestState()
            {
                string m = GetHoverMode(element) ?? "Button";
                bool hovered = (bool)element.GetValue(IsCurrentlyHoveredProperty);
                if (!hovered)
                {
                    AnimateTranslation(element, 0f, 0f, 150);
                    if (m is "Fab" or "Icon")
                    {
                        AnimateScale(element, 1.0f, 150);
                    }
                    else
                    {
                        AnimateScale(element, 1.0f, 140);
                    }
                    HighlightUniformBorder(element, false);
                    return;
                }

                if (m == "Card")
                {
                    AnimateTranslation(element, 0f, -2.5f, 150);
                    AnimateScale(element, 1.0f, 140);
                    HighlightUniformBorder(element, true);
                }
                else if (m == "Fab")
                {
                    AnimateTranslation(element, 0f, -1.5f, 130);
                    AnimateScale(element, 1.06f, 150);
                }
                else if (m == "Icon")
                {
                    HighlightUniformBorder(element, true);
                    AnimateScale(element, 1.07f, 130);
                }
                else if (m == "Nav")
                {
                    AnimateTranslation(element, 3.5f, 0f, 140);
                    AnimateScale(element, 1.0f, 130);
                }
                else
                {
                    AnimateTranslation(element, 0f, -1.2f, 130);
                    AnimateScale(element, 1.0f, 130);
                    HighlightUniformBorder(element, true);
                }
            }

            element.PointerEntered += (s, e) =>
            {
                string m = GetHoverMode(element) ?? "Button";
                element.SetValue(IsCurrentlyHoveredProperty, true);
                EnsureTranslationPrepared(element);

                if (m == "Icon" && element is Button btn && (btn.Background == null || (btn.Background is SolidColorBrush scb && scb.Color.A == 0)))
                {
                    btn.Background = HoverIconBackgroundBrush;
                }
                else if (m == "Nav" && element is Button navBtn && navBtn.Background is SolidColorBrush bgBrush && bgBrush.Color.A == 0)
                {
                    navBtn.Background = HoverNavBackgroundBrush;
                }

                ApplyRestState();
            };

            element.PointerPressed += (s, e) =>
            {
                if (!e.GetCurrentPoint(element).Properties.IsLeftButtonPressed) return;
                string m = GetHoverMode(element) ?? "Button";
                element.SetValue(IsCurrentlyPressedProperty, true);
                EnsureTranslationPrepared(element);

                float pressedScale = m switch
                {
                    "Fab" => 0.93f,
                    "Icon" => 0.90f,
                    "Card" => 0.985f,
                    _ => 0.97f
                };
                AnimateScale(element, pressedScale, 80);
            };

            element.PointerReleased += (s, e) =>
            {
                if (!(bool)element.GetValue(IsCurrentlyPressedProperty)) return;
                element.SetValue(IsCurrentlyPressedProperty, false);
                ApplyRestState();
            };

            void ResetHoverState()
            {
                element.SetValue(IsCurrentlyPressedProperty, false);
                if (!(bool)element.GetValue(IsCurrentlyHoveredProperty))
                {
                    AnimateScale(element, 1.0f, 130);
                    return;
                }

                element.SetValue(IsCurrentlyHoveredProperty, false);
                string m = GetHoverMode(element) ?? "Button";
                AnimateTranslation(element, 0f, 0f, 150);
                AnimateScale(element, 1.0f, 150);
                HighlightUniformBorder(element, false);

                if (m == "Icon" && element is Button btn && ReferenceEquals(btn.Background, HoverIconBackgroundBrush))
                {
                    btn.Background = TransparentBrush;
                }
                else if (m == "Nav" && element is Button navBtn && ReferenceEquals(navBtn.Background, HoverNavBackgroundBrush))
                {
                    navBtn.Background = TransparentBrush;
                }
            }

            element.PointerExited += (s, e) => ResetHoverState();
            element.PointerCanceled += (s, e) => ResetHoverState();
            element.PointerCaptureLost += (s, e) => ResetHoverState();
            element.Unloaded += (s, e) => ResetHoverState();
        }

        private static void HighlightUniformBorder(FrameworkElement root, bool isHovered)
        {
            try
            {
                var rect = root.GetValue(CachedBorderRectProperty) as Rectangle;
                if (rect == null)
                {
                    rect = FindUniformBorderRectangle(root);
                    if (rect != null)
                    {
                        root.SetValue(CachedBorderRectProperty, rect);
                    }
                }

                if (rect != null)
                {
                    if (isHovered)
                    {
                        if (root.DataContext is not Models.AlbumItem { IsSelected: true } &&
                            rect.GetValue(OriginalStrokeProperty) == null && rect.Stroke != null)
                        {
                            rect.SetValue(OriginalStrokeProperty, rect.Stroke);
                            rect.SetValue(OriginalStrokeThicknessProperty, rect.StrokeThickness);
                        }
                        rect.Stroke = HoverCardBorderBrush;
                        rect.StrokeThickness = root.DataContext is Models.AlbumItem { IsSelected: true } ? 2.1 : 1.65;
                    }
                    else
                    {
                        if (root.DataContext is Models.AlbumItem albumItem)
                        {
                            rect.Stroke = albumItem.CardBorderBrush;
                            rect.StrokeThickness = albumItem.CardBorderThickness;
                        }
                        else
                        {
                            if (!TryApplyThemeBorderBrush(rect))
                            {
                                if (rect.GetValue(OriginalStrokeProperty) is Brush origBrush)
                                {
                                    rect.Stroke = origBrush;
                                }
                                if (rect.GetValue(OriginalStrokeThicknessProperty) is double origThickness)
                                {
                                    rect.StrokeThickness = origThickness;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static bool TryApplyThemeBorderBrush(Rectangle rect)
        {
            try
            {
                string themeKey = rect.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
                if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out object? dictObj)
                    && dictObj is ResourceDictionary dict
                    && dict.TryGetValue("AppBorder", out object? val)
                    && val is Brush brush)
                {
                    rect.Stroke = brush;
                    if (rect.GetValue(OriginalStrokeThicknessProperty) is double origThickness)
                    {
                        rect.StrokeThickness = origThickness;
                    }
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static Rectangle? FindUniformBorderRectangle(DependencyObject parent)
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Rectangle rect && rect.Tag as string == "UniformBorderRect")
                {
                    return rect;
                }
                if (child is Grid or Border)
                {
                    var found = FindUniformBorderRectangle(child);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static void AnimateTranslation(UIElement element, float x, float y, int durationMs)
        {
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(element);
                var compositor = visual.Compositor;

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(1.0f, new Vector3(x, y, 0f), easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

                visual.StartAnimation("Translation", transAnim);
            }
            catch { }
        }

        /// <summary>
        /// Runs a fast, GPU-only composition settle animation on the active Page content when Maximizing or Restoring.
        /// </summary>
        public static void PlayWindowStateReflowAnimation(FrameworkElement? pageElement, bool isMaximized)
        {
            if (pageElement == null || pageElement.Visibility != Visibility.Visible) return;
            try
            {
                EnsureTranslationPrepared(pageElement);
                var visual = ElementCompositionPreview.GetElementVisual(pageElement);
                var compositor = visual.Compositor;

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, new Vector3(0f, isMaximized ? 6f : -4f, 0f));
                transAnim.InsertKeyFrame(1f, Vector3.Zero, easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(165);

                visual.StartAnimation("Translation", transAnim);
            }
            catch { }
        }

        private static void RefreshAllGridViews(DependencyObject parent)
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is GridView gv)
                {
                    UpdateGridViewFullWidthItems(gv);
                }
                else
                {
                    RefreshAllGridViews(child);
                }
            }
        }

        /// <summary>
        /// Toggles a persistently mounted Page between active (visible & interactive) and collapsed
        /// (excluded from all Measure/Arrange/SizeChanged passes while keeping its instance in memory).
        /// </summary>
        public static void SetPageActiveState(FrameworkElement? page, bool isActive, bool animateEntrance = true)
        {
            if (page == null) return;
            try
            {
                EnsureTranslationPrepared(page);
                var visual = ElementCompositionPreview.GetElementVisual(page);

                if (!isActive)
                {
                    page.IsHitTestVisible = false;
                    Canvas.SetZIndex(page, 0);
                    visual.StopAnimation("Opacity");
                    visual.StopAnimation("Translation");
                    visual.StopAnimation("Scale");
                    visual.Scale = Vector3.One;
                    visual.Opacity = 0f;
                    page.Visibility = Visibility.Collapsed;
                    return;
                }

                page.Visibility = Visibility.Visible;
                page.IsHitTestVisible = true;
                Canvas.SetZIndex(page, 10);
                page.Opacity = 1.0;
                RefreshAllGridViews(page);

                if (!animateEntrance)
                {
                    visual.StopAnimation("Opacity");
                    visual.StopAnimation("Translation");
                    visual.StopAnimation("Scale");
                    visual.Scale = Vector3.One;
                    visual.Opacity = 1.0f;
                    return;
                }

                PlayPageEntranceAnimation(page);
            }
            catch { }
        }

        /// <summary>
        /// Runs a fast, modern fade + vertical glide + subtle scale animation when a Page is navigated to.
        /// </summary>
        public static void PlayPageEntranceAnimation(FrameworkElement? page)
        {
            if (page == null) return;
            try
            {
                page.Opacity = 1.0;
                EnsureTranslationPrepared(page);
                var visual = ElementCompositionPreview.GetElementVisual(page);
                var compositor = visual.Compositor;

                float w = (float)(page.ActualWidth > 0 ? page.ActualWidth : 900);
                float h = (float)(page.ActualHeight > 0 ? page.ActualHeight : 600);
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.35f, 0f);

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, new Vector3(0f, 14f, 0f));
                transAnim.InsertKeyFrame(1f, Vector3.Zero, easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(220);

                var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                scaleAnim.InsertKeyFrame(0f, new Vector3(0.986f, 0.986f, 1f));
                scaleAnim.InsertKeyFrame(1f, Vector3.One, easing);
                scaleAnim.Duration = TimeSpan.FromMilliseconds(220);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 0.0f);
                opacityAnim.InsertKeyFrame(1f, 1.0f, easing);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(185);

                visual.StartAnimation("Translation", transAnim);
                visual.StartAnimation("Scale", scaleAnim);
                visual.StartAnimation("Opacity", opacityAnim);
            }
            catch { }
        }

        public static void AnimateSidebarToggle(FrameworkElement? sidebar, bool isExpanded)
        {
            if (sidebar == null || !isExpanded) return;
            try
            {
                EnsureTranslationPrepared(sidebar);
                var visual = ElementCompositionPreview.GetElementVisual(sidebar);
                var compositor = visual.Compositor;

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, new Vector3(-16f, 0f, 0f));
                transAnim.InsertKeyFrame(1f, Vector3.Zero, easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(210);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 0.4f);
                opacityAnim.InsertKeyFrame(1f, 1.0f, easing);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(180);

                visual.StartAnimation("Translation", transAnim);
                visual.StartAnimation("Opacity", opacityAnim);
            }
            catch { }
        }

        public static void AnimateCoverSwap(FrameworkElement? coverContainer)
        {
            if (coverContainer == null) return;
            try
            {
                EnsureTranslationPrepared(coverContainer);
                var visual = ElementCompositionPreview.GetElementVisual(coverContainer);
                var compositor = visual.Compositor;

                float w = (float)(coverContainer.ActualWidth > 0 ? coverContainer.ActualWidth : 48);
                float h = (float)(coverContainer.ActualHeight > 0 ? coverContainer.ActualHeight : 48);
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.18f, 1.15f),
                    new Vector2(0.32f, 1.0f));

                var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                scaleAnim.InsertKeyFrame(0f, new Vector3(0.92f, 0.92f, 1f));
                scaleAnim.InsertKeyFrame(1f, Vector3.One, easing);
                scaleAnim.Duration = TimeSpan.FromMilliseconds(260);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 0.45f);
                opacityAnim.InsertKeyFrame(1f, 1f, easing);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(210);

                visual.StartAnimation("Scale", scaleAnim);
                visual.StartAnimation("Opacity", opacityAnim);
            }
            catch { }
        }

        public static void AnimatePlayStatePulse(FrameworkElement? fabButton, bool isPlaying)
        {
            if (fabButton == null) return;
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(fabButton);
                var compositor = visual.Compositor;

                float w = (float)(fabButton.ActualWidth > 0 ? fabButton.ActualWidth : 44);
                float h = (float)(fabButton.ActualHeight > 0 ? fabButton.ActualHeight : 44);
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                float peak = isPlaying ? 1.10f : 0.94f;
                var pulseAnim = compositor.CreateVector3KeyFrameAnimation();
                pulseAnim.InsertKeyFrame(0.0f, Vector3.One);
                pulseAnim.InsertKeyFrame(0.42f, new Vector3(peak, peak, 1f), easing);
                pulseAnim.InsertKeyFrame(1.0f, Vector3.One, easing);
                pulseAnim.Duration = TimeSpan.FromMilliseconds(240);

                visual.StartAnimation("Scale", pulseAnim);
            }
            catch { }
        }

        public static void AnimatePopIn(FrameworkElement? element)
        {
            if (element == null) return;
            try
            {
                EnsureTranslationPrepared(element);
                var visual = ElementCompositionPreview.GetElementVisual(element);
                var compositor = visual.Compositor;

                float w = (float)(element.ActualWidth > 0 ? element.ActualWidth : 160);
                float h = (float)(element.ActualHeight > 0 ? element.ActualHeight : 160);
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.18f, 1.15f),
                    new Vector2(0.32f, 1.0f));

                var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                scaleAnim.InsertKeyFrame(0f, new Vector3(0.88f, 0.88f, 1f));
                scaleAnim.InsertKeyFrame(1f, Vector3.One, easing);
                scaleAnim.Duration = TimeSpan.FromMilliseconds(260);

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, new Vector3(0f, 14f, 0f));
                transAnim.InsertKeyFrame(1f, Vector3.Zero, easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(240);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 0f);
                opacityAnim.InsertKeyFrame(1f, 1f, easing);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(200);

                visual.StartAnimation("Scale", scaleAnim);
                visual.StartAnimation("Translation", transAnim);
                visual.StartAnimation("Opacity", opacityAnim);
            }
            catch { }
        }

        public static void AnimateToastShow(FrameworkElement? toast)
        {
            if (toast == null) return;
            try
            {
                toast.Opacity = 1.0;
                EnsureTranslationPrepared(toast);
                var visual = ElementCompositionPreview.GetElementVisual(toast);
                var compositor = visual.Compositor;

                float w = (float)(toast.ActualWidth > 0 ? toast.ActualWidth : 240);
                float h = (float)(toast.ActualHeight > 0 ? toast.ActualHeight : 44);
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);

                var springEase = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.18f, 1.18f),
                    new Vector2(0.32f, 1.0f));

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, new Vector3(0f, 24f, 0f));
                transAnim.InsertKeyFrame(1f, Vector3.Zero, springEase);
                transAnim.Duration = TimeSpan.FromMilliseconds(240);

                var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                scaleAnim.InsertKeyFrame(0f, new Vector3(0.92f, 0.92f, 1f));
                scaleAnim.InsertKeyFrame(1f, Vector3.One, springEase);
                scaleAnim.Duration = TimeSpan.FromMilliseconds(240);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 0f);
                opacityAnim.InsertKeyFrame(1f, 1f, springEase);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(180);

                visual.StartAnimation("Translation", transAnim);
                visual.StartAnimation("Scale", scaleAnim);
                visual.StartAnimation("Opacity", opacityAnim);
            }
            catch
            {
                toast.Opacity = 1.0;
            }
        }

        public static async System.Threading.Tasks.Task AnimateToastHideAsync(FrameworkElement? toast, int durationMs = 190)
        {
            if (toast == null) return;
            try
            {
                EnsureTranslationPrepared(toast);
                var visual = ElementCompositionPreview.GetElementVisual(toast);
                var compositor = visual.Compositor;

                var easeOut = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.32f, 0f),
                    new Vector2(0.67f, 0f));

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(1f, new Vector3(0f, 14f, 0f), easeOut);
                transAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(1f, 0f, easeOut);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

                visual.StartAnimation("Translation", transAnim);
                visual.StartAnimation("Opacity", opacityAnim);

                await System.Threading.Tasks.Task.Delay(durationMs);
            }
            catch { }
        }

        private static void AnimateScale(FrameworkElement element, float targetScale, int durationMs)
        {
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(element);
                var compositor = visual.Compositor;

                float w = (float)(element.ActualWidth > 0 ? element.ActualWidth : 40);
                float h = (float)(element.ActualHeight > 0 ? element.ActualHeight : 40);
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                scaleAnim.InsertKeyFrame(1.0f, new Vector3(targetScale, targetScale, 1.0f), easing);
                scaleAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

                visual.StartAnimation("Scale", scaleAnim);
            }
            catch { }
        }

        // ====================================================================
        // 4. OVERLAY ENTRANCE & EXIT ANIMATIONS (NowPlaying & Kronatl Codex)
        // ====================================================================
        public static void AnimateOverlayOpen(FrameworkElement? overlay)
        {
            if (overlay == null) return;
            try
            {
                NextGeneration(overlay);
                overlay.Visibility = Visibility.Visible;
                overlay.IsHitTestVisible = true;
                overlay.Opacity = 1.0;

                EnsureTranslationPrepared(overlay);
                var visual = ElementCompositionPreview.GetElementVisual(overlay);
                var compositor = visual.Compositor;

                float w = (float)(overlay.ActualWidth > 0 ? overlay.ActualWidth : 1000);
                float h = (float)(overlay.ActualHeight > 0 ? overlay.ActualHeight : 700);
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, new Vector3(0f, 34f, 0f));
                transAnim.InsertKeyFrame(1f, Vector3.Zero, easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(245);

                var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                scaleAnim.InsertKeyFrame(0f, new Vector3(0.975f, 0.975f, 1f));
                scaleAnim.InsertKeyFrame(1f, Vector3.One, easing);
                scaleAnim.Duration = TimeSpan.FromMilliseconds(245);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 0f);
                opacityAnim.InsertKeyFrame(1f, 1f, easing);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(210);

                visual.StartAnimation("Translation", transAnim);
                visual.StartAnimation("Scale", scaleAnim);
                visual.StartAnimation("Opacity", opacityAnim);
            }
            catch
            {
                overlay.Visibility = Visibility.Visible;
                overlay.IsHitTestVisible = true;
            }
        }

        public static async System.Threading.Tasks.Task AnimateOverlayCloseAsync(FrameworkElement? overlay, int durationMs = 175)
        {
            if (overlay == null || overlay.Visibility == Visibility.Collapsed)
                return;

            try
            {
                int myGen = NextGeneration(overlay);
                overlay.IsHitTestVisible = false;
                EnsureTranslationPrepared(overlay);
                var visual = ElementCompositionPreview.GetElementVisual(overlay);
                var compositor = visual.Compositor;

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.32f, 0f),
                    new Vector2(0.67f, 0f));

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, Vector3.Zero);
                transAnim.InsertKeyFrame(1f, new Vector3(0f, 28f, 0f), easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 1f);
                opacityAnim.InsertKeyFrame(1f, 0f, easing);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

                visual.StartAnimation("Translation", transAnim);
                visual.StartAnimation("Opacity", opacityAnim);

                await System.Threading.Tasks.Task.Delay(durationMs);

                if (myGen == (int)overlay.GetValue(AnimGenerationProperty) && !overlay.IsHitTestVisible)
                {
                    overlay.Visibility = Visibility.Collapsed;
                    visual.StopAnimation("Translation");
                    visual.StopAnimation("Opacity");
                    visual.Opacity = 1f;
                }
            }
            catch
            {
                overlay.Visibility = Visibility.Collapsed;
            }
        }

        // ====================================================================
        // 5. QUEUE DRAWER & SIDEBAR SMOOTH SLIDE TRANSITIONS
        // ====================================================================
        public static async void AnimateDrawerToggle(FrameworkElement? drawer, bool isOpen)
        {
            if (drawer == null) return;
            try
            {
                int myGen = NextGeneration(drawer);
                EnsureTranslationPrepared(drawer);
                var visual = ElementCompositionPreview.GetElementVisual(drawer);
                var compositor = visual.Compositor;

                if (isOpen)
                {
                    drawer.Visibility = Visibility.Visible;
                    drawer.IsHitTestVisible = true;
                    drawer.Opacity = 1.0;

                    var easing = compositor.CreateCubicBezierEasingFunction(
                        new Vector2(0.16f, 1.0f),
                        new Vector2(0.3f, 1.0f));

                    var transAnim = compositor.CreateVector3KeyFrameAnimation();
                    transAnim.InsertKeyFrame(0f, new Vector3(44f, 0f, 0f));
                    transAnim.InsertKeyFrame(1f, Vector3.Zero, easing);
                    transAnim.Duration = TimeSpan.FromMilliseconds(220);

                    var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                    opacityAnim.InsertKeyFrame(0f, 0f);
                    opacityAnim.InsertKeyFrame(1f, 1f, easing);
                    opacityAnim.Duration = TimeSpan.FromMilliseconds(185);

                    visual.StartAnimation("Translation", transAnim);
                    visual.StartAnimation("Opacity", opacityAnim);
                }
                else
                {
                    if (drawer.Visibility == Visibility.Collapsed) return;

                    drawer.IsHitTestVisible = false;
                    var easing = compositor.CreateCubicBezierEasingFunction(
                        new Vector2(0.32f, 0f),
                        new Vector2(0.67f, 0f));

                    var transAnim = compositor.CreateVector3KeyFrameAnimation();
                    transAnim.InsertKeyFrame(0f, Vector3.Zero);
                    transAnim.InsertKeyFrame(1f, new Vector3(36f, 0f, 0f), easing);
                    transAnim.Duration = TimeSpan.FromMilliseconds(155);

                    var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                    opacityAnim.InsertKeyFrame(0f, 1f);
                    opacityAnim.InsertKeyFrame(1f, 0f, easing);
                    opacityAnim.Duration = TimeSpan.FromMilliseconds(145);

                    visual.StartAnimation("Translation", transAnim);
                    visual.StartAnimation("Opacity", opacityAnim);

                    await System.Threading.Tasks.Task.Delay(155);

                    if (myGen == (int)drawer.GetValue(AnimGenerationProperty) && !drawer.IsHitTestVisible)
                    {
                        drawer.Visibility = Visibility.Collapsed;
                        visual.StopAnimation("Translation");
                        visual.StopAnimation("Opacity");
                        visual.Opacity = 1f;
                    }
                }
            }
            catch
            {
                drawer.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // ====================================================================
        // 6. APPLE MUSIC-STYLE LRC LYRIC LINE FOCUS & SCALE
        // ====================================================================
        public static void AnimateLyricLineFocus(FrameworkElement? container, bool isActive)
        {
            if (container == null) return;
            try
            {
                ElementCompositionPreview.SetIsTranslationEnabled(container, true);
                var visual = ElementCompositionPreview.GetElementVisual(container);
                var compositor = visual.Compositor;

                float h = (float)(container.ActualHeight > 0 ? container.ActualHeight : 48);
                visual.CenterPoint = new Vector3(24f, h * 0.5f, 0f);

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                float targetScale = isActive ? 1.032f : 1.0f;
                float targetX = isActive ? 6f : 0f;

                var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                scaleAnim.InsertKeyFrame(1f, new Vector3(targetScale, targetScale, 1f), easing);
                scaleAnim.Duration = TimeSpan.FromMilliseconds(240);

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(1f, new Vector3(targetX, 0f, 0f), easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(240);

                visual.StartAnimation("Scale", scaleAnim);
                visual.StartAnimation("Translation", transAnim);
            }
            catch { }
        }

        // ====================================================================
        // 7. KRONATL CODEX SLIDE & AMBIENT PARTICLE ANIMATIONS
        // ====================================================================
        public static void AnimateSlideContentEntrance(FrameworkElement? slideElement, int direction)
        {
            if (slideElement == null) return;
            try
            {
                ElementCompositionPreview.SetIsTranslationEnabled(slideElement, true);
                var visual = ElementCompositionPreview.GetElementVisual(slideElement);
                var compositor = visual.Compositor;

                float w = (float)(slideElement.ActualWidth > 0 ? slideElement.ActualWidth : 900);
                float h = (float)(slideElement.ActualHeight > 0 ? slideElement.ActualHeight : 500);
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);

                var easing = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.3f, 1.0f));

                float startX = direction >= 0 ? 28f : -28f;

                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, new Vector3(startX, 10f, 0f));
                transAnim.InsertKeyFrame(1f, Vector3.Zero, easing);
                transAnim.Duration = TimeSpan.FromMilliseconds(280);

                var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                scaleAnim.InsertKeyFrame(0f, new Vector3(0.975f, 0.975f, 1f));
                scaleAnim.InsertKeyFrame(1f, Vector3.One, easing);
                scaleAnim.Duration = TimeSpan.FromMilliseconds(280);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 0.15f);
                opacityAnim.InsertKeyFrame(1f, 1f, easing);
                opacityAnim.Duration = TimeSpan.FromMilliseconds(240);

                visual.StartAnimation("Translation", transAnim);
                visual.StartAnimation("Scale", scaleAnim);
                visual.StartAnimation("Opacity", opacityAnim);
            }
            catch { }
        }

        public static void StartAmbientParticleFloat(
            FrameworkElement? topParticles,
            FrameworkElement? bottomParticles,
            FrameworkElement? pulseRing)
        {
            try
            {
                if (topParticles != null)
                {
                    ElementCompositionPreview.SetIsTranslationEnabled(topParticles, true);
                    var topVisual = ElementCompositionPreview.GetElementVisual(topParticles);
                    var comp = topVisual.Compositor;

                    var driftTop = comp.CreateVector3KeyFrameAnimation();
                    driftTop.InsertKeyFrame(0.0f, Vector3.Zero);
                    driftTop.InsertKeyFrame(0.35f, new Vector3(14f, 6f, 0f));
                    driftTop.InsertKeyFrame(0.70f, new Vector3(-12f, 3f, 0f));
                    driftTop.InsertKeyFrame(1.0f, Vector3.Zero);
                    driftTop.Duration = TimeSpan.FromSeconds(9.0);
                    driftTop.IterationBehavior = AnimationIterationBehavior.Forever;
                    topVisual.StartAnimation("Translation", driftTop);
                }

                if (bottomParticles != null)
                {
                    ElementCompositionPreview.SetIsTranslationEnabled(bottomParticles, true);
                    var botVisual = ElementCompositionPreview.GetElementVisual(bottomParticles);
                    var comp = botVisual.Compositor;

                    var driftBot = comp.CreateVector3KeyFrameAnimation();
                    driftBot.InsertKeyFrame(0.0f, Vector3.Zero);
                    driftBot.InsertKeyFrame(0.35f, new Vector3(-14f, -6f, 0f));
                    driftBot.InsertKeyFrame(0.70f, new Vector3(12f, -3f, 0f));
                    driftBot.InsertKeyFrame(1.0f, Vector3.Zero);
                    driftBot.Duration = TimeSpan.FromSeconds(10.5);
                    driftBot.IterationBehavior = AnimationIterationBehavior.Forever;
                    botVisual.StartAnimation("Translation", driftBot);
                }

                if (pulseRing != null)
                {
                    var ringVisual = ElementCompositionPreview.GetElementVisual(pulseRing);
                    var comp = ringVisual.Compositor;
                    ringVisual.CenterPoint = new Vector3(105f, 105f, 0f);

                    var pulseScale = comp.CreateVector3KeyFrameAnimation();
                    pulseScale.InsertKeyFrame(0.0f, Vector3.One);
                    pulseScale.InsertKeyFrame(0.5f, new Vector3(1.055f, 1.055f, 1f));
                    pulseScale.InsertKeyFrame(1.0f, Vector3.One);
                    pulseScale.Duration = TimeSpan.FromSeconds(3.6);
                    pulseScale.IterationBehavior = AnimationIterationBehavior.Forever;
                    ringVisual.StartAnimation("Scale", pulseScale);
                }
            }
            catch { }
        }

        public static void StopAmbientParticleFloat(
            FrameworkElement? topParticles,
            FrameworkElement? bottomParticles,
            FrameworkElement? pulseRing)
        {
            try
            {
                if (topParticles != null)
                {
                    var v = ElementCompositionPreview.GetElementVisual(topParticles);
                    v.StopAnimation("Translation");
                }
                if (bottomParticles != null)
                {
                    var v = ElementCompositionPreview.GetElementVisual(bottomParticles);
                    v.StopAnimation("Translation");
                }
                if (pulseRing != null)
                {
                    var v = ElementCompositionPreview.GetElementVisual(pulseRing);
                    v.StopAnimation("Scale");
                    v.Scale = Vector3.One;
                }
            }
            catch { }
        }
    }
}
