using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using MessageBox = System.Windows.MessageBox;
using Path = System.IO.Path;
using WpfButton = System.Windows.Controls.Button;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;
using WpfRectangle = System.Windows.Shapes.Rectangle;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace SteamMhConfigTool;

public partial class ImageEditorWindow : Window
{
    private sealed class RegionItem
    {
        public int Index { get; init; }
        public ViewportScrim Scrim { get; init; } = null!;
        public string DisplayText
        {
            get
            {
                string shapeLabel = Scrim.shape == "ellipse" ? "椭圆" : "矩形";
                string anchorLabel = Scrim.anchor switch
                {
                    "left" => "靠左",
                    "right" => "靠右",
                    "top" => "靠顶",
                    "bottom" => "靠底",
                    "center" => "居中",
                    _ => "等比"
                };
                return $"{Scrim.name}（{shapeLabel}·{anchorLabel}·{Scrim.opacity}%）";
            }
        }
    }

    private enum EditorMode { Scrim, Move, Crop }
    private enum DragMode { None, Move, Resize, DrawNew, PanImage }

    private sealed record EditorSnapshot(ImageEditRecipe Recipe, List<ViewportScrim> Scrims, int SelectedIndex);

    private const int MaxUndoEntries = 60;
    private static readonly string[] AnchorTags = ["percent", "left", "right", "top", "bottom", "center"];

    private readonly string _effectiveSourcePath = "";
    private readonly string _backgroundsDir;
    private readonly string _pageTag;
    private readonly string? _steamDir;
    private readonly string? _themeRootDir;
    private readonly string _bgPosition;
    private readonly bool _isRaster;
    private readonly bool _isVideo;
    private readonly string _videoPath = "";
    private readonly Bitmap? _sourceBitmap;
    private readonly string _initialRecipeJson = "";
    private BitmapImage? _transparentGuide;
    private CancellationTokenSource? _guideCts;
    private bool _guideLoading;
    private ImageEditRecipe _recipe = new();
    private List<ViewportScrim> _scrims = new();
    private readonly DispatcherTimer _renderTimer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    private readonly DispatcherTimer _historyCommitTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly List<EditorSnapshot> _undoStack = new();
    private readonly List<EditorSnapshot> _redoStack = new();
    private EditorSnapshot? _pendingSliderSnapshot;
    private EditorSnapshot? _dragPreSnapshot;
    private bool _spacePanHeld;
    private EditorMode _mode = EditorMode.Scrim;
    private bool _syncing;
    private int _selectedIndex = -1;
    private double _aspectRatio; // 0 = free
    private bool _videoFailed;

    // Current rendered media box and Steam viewport box inside OverlayCanvas
    private Rect _imageRect = Rect.Empty;
    private Rect _viewportRect = Rect.Empty;
    private Bitmap? _lastPreview;

    // Interactive drag state
    private DragMode _dragMode = DragMode.None;
    private string _dragHandle = "";
    private WpfPoint _dragStart;
    private Rect _dragStartNorm;
    private double _dragStartOffsetX;
    private double _dragStartOffsetY;

    public string? SavedFileName { get; private set; }
    public bool ImagePixelsModified { get; private set; }
    public List<ViewportScrim> SavedPageScrims { get; private set; } = new();
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    public ImageEditorWindow(string? backgroundPath, string packDir, string pageTag,
        BitmapImage? transparentGuide = null, string? steamDir = null, string bgPosition = "center center",
        List<ViewportScrim>? pageScrims = null, string? themeRootDir = null)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 24);
        _backgroundsDir = Path.Combine(packDir, "backgrounds");
        _pageTag = string.IsNullOrWhiteSpace(pageTag) ? "main" : pageTag.ToLowerInvariant();
        _steamDir = steamDir;
        _themeRootDir = themeRootDir;
        _bgPosition = string.IsNullOrWhiteSpace(bgPosition) ? "center center" : bgPosition;
        _transparentGuide = transparentGuide;
        _scrims = pageScrims?.Select(s => s.Clone()).ToList() ?? new();

        string ext = string.IsNullOrEmpty(backgroundPath) ? "" : Path.GetExtension(backgroundPath).ToLowerInvariant();
        _isRaster = !string.IsNullOrEmpty(backgroundPath) && File.Exists(backgroundPath) &&
            ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif";
        _isVideo = !string.IsNullOrEmpty(backgroundPath) && File.Exists(backgroundPath) &&
            PackExporter.VideoExts.Contains(ext);

        if (_isRaster)
        {
            (_effectiveSourcePath, _recipe) = ImageEditorEngine.LoadForEdit(backgroundPath!, _backgroundsDir);
            _sourceBitmap = ImageEditorEngine.LoadBitmapCopy(_effectiveSourcePath);
            // Migrate legacy baked-in ImageScrimRegion list into responsive ViewportScrims when none are stored yet.
            if (pageScrims == null && _scrims.Count == 0 && _recipe.regions.Count > 0)
            {
                var (dw, dh) = DefaultViewportRefSize();
                _scrims = _recipe.regions.Select(r => new ViewportScrim
                {
                    name = r.name, shape = r.shape, anchor = "percent",
                    x = r.x, y = r.y, w = r.w, h = r.h, refW = dw, refH = dh,
                    colorHex = r.colorHex, opacity = r.opacity,
                    cornerRadiusPx = r.cornerRadiusPx, featherPx = r.featherPx, backdropBlurPx = r.backdropBlurPx
                }).ToList();
                _recipe.regions.Clear();
            }
            _initialRecipeJson = JsonSerializer.Serialize(_recipe);
        }
        else if (_isVideo)
        {
            _videoPath = backgroundPath!;
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewVideo.Visibility = Visibility.Visible;
            try
            {
                PreviewVideo.Source = new Uri(_videoPath, UriKind.Absolute);
                PreviewVideo.Play();
            }
            catch
            {
                _videoFailed = true;
                PreviewVideo.Visibility = Visibility.Collapsed;
                DefaultBackdropBorder.Visibility = Visibility.Visible;
                TxtMediaBadge.Text = $"[动态视频] {Path.GetFileName(_videoPath)}（由 Steam 原生硬解，在此编辑窗口自适应遮罩）";
            }
            DisableImagePixelTools("当前为动态视频背景，仅支持编辑窗口自适应遮罩、Steam 界面参考与导出 PSD");
        }
        else
        {
            PreviewImage.Visibility = Visibility.Collapsed;
            DefaultBackdropBorder.Visibility = Visibility.Visible;
            TxtMediaBadge.Text = !string.IsNullOrEmpty(backgroundPath) && ext == ".svg"
                ? $"[矢量背景] {Path.GetFileName(backgroundPath)}（在此编辑窗口自适应遮罩）"
                : "默认背景 · 可直接拖拽添加随窗口缩放的压暗/毛玻璃遮罩";
            DisableImagePixelTools("当前为矢量图或默认背景，仅支持编辑窗口自适应遮罩、Steam 界面参考与导出 PSD");
        }

        if (_transparentGuide != null)
        {
            GuideOverlayImage.Source = _transparentGuide;
            ChkShowGuide.IsEnabled = true;
            ChkShowGuide.IsChecked = false;
        }
        else if (!string.IsNullOrEmpty(_steamDir))
        {
            ChkShowGuide.IsEnabled = true;
            ChkShowGuide.IsChecked = false;
            ChkShowGuide.ToolTip = "勾选后将自动抓取透明的 Steam UI 层（不含壁纸），精确对齐叠加参考";
        }
        else
        {
            ChkShowGuide.IsEnabled = false;
            ChkShowGuide.ToolTip = "先选择 Steam 目录或抓取透明 Steam 界面参考，即可在此叠加对齐";
        }

        _renderTimer.Tick += (_, _) => { _renderTimer.Stop(); RenderPreviewNow(); };
        _historyCommitTimer.Tick += (_, _) => FlushPendingSliderHistory();
        Deactivated += (_, _) =>
        {
            if (_spacePanHeld)
            {
                _spacePanHeld = false;
                UpdateCanvasCursor();
            }
        };
        Closed += (_, _) =>
        {
            _renderTimer.Stop();
            _historyCommitTimer.Stop();
            _guideCts?.Cancel();
            _guideCts?.Dispose();
            try
            {
                PreviewVideo.Stop();
                PreviewVideo.Source = null;
            }
            catch { }
            _lastPreview?.Dispose();
            _sourceBitmap?.Dispose();
        };

        if (_scrims.Count > 0) _selectedIndex = 0;
        SyncAllControls();
        UpdateUndoRedoButtons();
        RenderPreviewNow();
        Loaded += (_, _) => { UpdateImageRect(); UpdateGuideOverlay(); RedrawScrimPreview(); RedrawOverlay(); };
    }

    private void DisableImagePixelTools(string reason)
    {
        foreach (FrameworkElement el in new FrameworkElement[]
                 { BtnModeMove, BtnModeCrop, BtnRotate90, BtnFlipH, BtnFlipV, ExpPosition, ExpCrop, ExpGlobal, BtnSaveAs })
        {
            el.IsEnabled = false;
            el.ToolTip = reason;
        }
    }

    private (int W, int H) DefaultViewportRefSize()
    {
        if (_transparentGuide != null && _transparentGuide.PixelWidth > 0 && _transparentGuide.PixelHeight > 0)
            return (_transparentGuide.PixelWidth, _transparentGuide.PixelHeight);
        return _pageTag switch
        {
            "login" or "loading" => (700, 440),
            "friends" => (320, 600),
            "chat" => (640, 480),
            _ => (1280, 720)
        };
    }

    private void PreviewVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        try
        {
            PreviewVideo.Position = TimeSpan.Zero;
            PreviewVideo.Play();
        }
        catch { }
    }

    private void PreviewVideo_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        _videoFailed = true;
        PreviewVideo.Visibility = Visibility.Collapsed;
        DefaultBackdropBorder.Visibility = Visibility.Visible;
        TxtMediaBadge.Text = $"[动态视频] {Path.GetFileName(_videoPath)}（此格式由 Steam 原生硬解，可直接编辑窗口遮罩）";
    }

    // ==================== UNDO / REDO HISTORY ====================

    private EditorSnapshot CaptureSnapshot()
        => new(_recipe.Clone(), _scrims.Select(s => s.Clone()).ToList(), _selectedIndex);

    private static string SerializeState(ImageEditRecipe recipe, List<ViewportScrim> scrims)
        => JsonSerializer.Serialize(new { recipe, scrims });

    private static bool SnapshotsEqual(EditorSnapshot a, EditorSnapshot b)
        => a.SelectedIndex == b.SelectedIndex &&
           SerializeState(a.Recipe, a.Scrims) == SerializeState(b.Recipe, b.Scrims);

    private bool StateChangedSince(EditorSnapshot before)
        => SerializeState(before.Recipe, before.Scrims) != SerializeState(_recipe, _scrims);

    private void PushUndoEntry(EditorSnapshot entry)
    {
        if (_undoStack.Count > 0 && SnapshotsEqual(_undoStack[^1], entry)) return;
        _undoStack.Add(entry);
        if (_undoStack.Count > MaxUndoEntries) _undoStack.RemoveAt(0);
        _redoStack.Clear();
        UpdateUndoRedoButtons();
    }

    private void FlushPendingSliderHistory()
    {
        _historyCommitTimer.Stop();
        if (_pendingSliderSnapshot == null) return;
        var before = _pendingSliderSnapshot;
        _pendingSliderSnapshot = null;
        if (StateChangedSince(before))
            PushUndoEntry(before);
    }

    private void RecordDiscreteUndo(EditorSnapshot before)
    {
        if (StateChangedSince(before))
            PushUndoEntry(before);
    }

    private void BeginContinuousChange()
    {
        if (_pendingSliderSnapshot == null)
            _pendingSliderSnapshot = CaptureSnapshot();
        _historyCommitTimer.Stop();
        _historyCommitTimer.Start();
    }

    private void UpdateUndoRedoButtons()
    {
        if (BtnUndo != null) BtnUndo.IsEnabled = _undoStack.Count > 0;
        if (BtnRedo != null) BtnRedo.IsEnabled = _redoStack.Count > 0;
    }

    private void SyncAllControls()
    {
        SyncGlobalControls();
        SyncPositionControls();
        RefreshRegionList();
        SyncRegionControls();
    }

    private void ApplySnapshot(EditorSnapshot snap)
    {
        _recipe = snap.Recipe.Clone();
        _scrims = snap.Scrims.Select(s => s.Clone()).ToList();
        _selectedIndex = snap.SelectedIndex >= 0 && snap.SelectedIndex < _scrims.Count
            ? snap.SelectedIndex
            : (_scrims.Count > 0 ? Math.Min(Math.Max(0, snap.SelectedIndex), _scrims.Count - 1) : -1);
        SyncAllControls();
        UpdateUndoRedoButtons();
        RenderPreviewNow();
    }

    public void Undo()
    {
        FlushPendingSliderHistory();
        if (_undoStack.Count == 0) return;
        var current = CaptureSnapshot();
        var prev = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _redoStack.Add(current);
        ApplySnapshot(prev);
    }

    public void Redo()
    {
        FlushPendingSliderHistory();
        if (_redoStack.Count == 0) return;
        var current = CaptureSnapshot();
        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _undoStack.Add(current);
        ApplySnapshot(next);
    }

    private void BtnUndo_Click(object sender, RoutedEventArgs e) => Undo();
    private void BtnRedo_Click(object sender, RoutedEventArgs e) => Redo();

    private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        bool inTextBox = Keyboard.FocusedElement is WpfTextBox;
        var mods = Keyboard.Modifiers;

        if (!inTextBox && (mods & ModifierKeys.Control) != 0)
        {
            if (e.Key == Key.Z)
            {
                if ((mods & ModifierKeys.Shift) != 0) Redo();
                else Undo();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Y)
            {
                Redo();
                e.Handled = true;
                return;
            }
        }

        if (!inTextBox && e.Key == Key.Delete && _mode == EditorMode.Scrim && _selectedIndex >= 0 && _selectedIndex < _scrims.Count)
        {
            BtnDelRegion_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (_isRaster && !inTextBox && e.Key == Key.Space && _mode == EditorMode.Scrim &&
            Keyboard.FocusedElement is not WpfComboBox && Keyboard.FocusedElement is not WpfButton)
        {
            if (!_spacePanHeld)
            {
                _spacePanHeld = true;
                UpdateCanvasCursor();
            }
        }
    }

    private void Window_PreviewKeyUp(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Space && _spacePanHeld)
        {
            _spacePanHeld = false;
            UpdateCanvasCursor();
        }
    }

    private void UpdateCanvasCursor()
    {
        if (OverlayCanvas == null) return;
        OverlayCanvas.Cursor = (_isRaster && (_mode == EditorMode.Move || _spacePanHeld))
            ? WpfCursors.SizeAll
            : WpfCursors.Arrow;
    }

    // ==================== RENDER & GEOMETRY ====================

    private void ScheduleRender()
    {
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    private void RenderPreviewNow()
    {
        _renderTimer.Stop();
        if (_isRaster && _sourceBitmap != null)
        {
            var (outW, outH) = ImageEditorEngine.GetOutputDimensions(_sourceBitmap.Width, _sourceBitmap.Height, _recipe);
            TxtDimensions.Text = $"原图 {_sourceBitmap.Width}×{_sourceBitmap.Height}  →  输出 {outW}×{outH}";

            var next = ImageEditorEngine.Render(_sourceBitmap, _recipe, maxDimension: 1100, applyCrop: _mode != EditorMode.Crop, includeRegions: false);
            PreviewImage.Source = ImageEditorEngine.BitmapToBitmapImage(next);
            _lastPreview?.Dispose();
            _lastPreview = next;
        }
        else if (_isVideo)
        {
            var (rw, rh) = DefaultViewportRefSize();
            TxtDimensions.Text = $"动态视频 · 遮罩参考 {rw}×{rh}";
        }
        else
        {
            var (rw, rh) = DefaultViewportRefSize();
            TxtDimensions.Text = $"窗口自适应遮罩 · 参考 {rw}×{rh}";
        }
        UpdateImageRect();
        UpdateGuideOverlay();
        RedrawScrimPreview();
        RedrawOverlay();
    }

    private void UpdateImageRect()
    {
        double cw = CanvasHost.ActualWidth;
        double ch = CanvasHost.ActualHeight;
        if (cw <= 1 || ch <= 1)
        {
            _imageRect = Rect.Empty;
            _viewportRect = Rect.Empty;
            return;
        }

        double srcW, srcH;
        if (_isRaster && _lastPreview != null)
        {
            srcW = _lastPreview.Width;
            srcH = _lastPreview.Height;
        }
        else if (_isVideo && !_videoFailed && PreviewVideo.NaturalVideoWidth > 0 && PreviewVideo.NaturalVideoHeight > 0)
        {
            srcW = PreviewVideo.NaturalVideoWidth;
            srcH = PreviewVideo.NaturalVideoHeight;
        }
        else
        {
            var (rw, rh) = DefaultViewportRefSize();
            srcW = rw;
            srcH = rh;
        }

        double scale = Math.Min(cw / Math.Max(1, srcW), ch / Math.Max(1, srcH));
        double iw = srcW * scale;
        double ih = srcH * scale;
        _imageRect = new Rect((cw - iw) * 0.5, (ch - ih) * 0.5, iw, ih);

        if (!_isRaster && DefaultBackdropBorder.Visibility == Visibility.Visible)
        {
            DefaultBackdropBorder.Width = iw;
            DefaultBackdropBorder.Height = ih;
        }

        if (_isRaster && _mode == EditorMode.Scrim && _transparentGuide != null)
        {
            Rect coverVp = ComputeSteamCoverViewportRect();
            _viewportRect = coverVp.IsEmpty ? _imageRect : ImageNormToScreen(coverVp);
        }
        else
        {
            _viewportRect = _imageRect;
        }
    }

    private Rect ComputeSteamCoverViewportRect()
    {
        if (!_isRaster || _sourceBitmap == null || _transparentGuide == null || _imageRect.IsEmpty)
            return Rect.Empty;

        var (outW, outH) = ImageEditorEngine.GetOutputDimensions(_sourceBitmap.Width, _sourceBitmap.Height, _recipe);
        return ImageEditorEngine.ComputeSteamCoverViewportRect(
            outW, outH, _transparentGuide.PixelWidth, _transparentGuide.PixelHeight, _bgPosition);
    }

    private void UpdateGuideOverlay()
    {
        bool show = _mode != EditorMode.Crop && ChkShowGuide.IsChecked == true && _transparentGuide != null && !_viewportRect.IsEmpty;
        if (!show)
        {
            GuideOverlayImage.Visibility = Visibility.Collapsed;
            return;
        }
        GuideOverlayImage.Source = _transparentGuide;
        GuideOverlayImage.Opacity = SldGuideOpacity.Value / 100.0;
        GuideOverlayImage.Width = _viewportRect.Width;
        GuideOverlayImage.Height = _viewportRect.Height;
        Canvas.SetLeft(GuideOverlayImage, _viewportRect.Left);
        Canvas.SetTop(GuideOverlayImage, _viewportRect.Top);
        GuideOverlayImage.Visibility = Visibility.Visible;
    }

    private void RedrawScrimPreview()
    {
        ScrimPreviewCanvas.Children.Clear();
        if (_mode == EditorMode.Crop || _viewportRect.IsEmpty || _viewportRect.Width <= 2 || _viewportRect.Height <= 2)
            return;

        foreach (var s in _scrims)
        {
            if (s.opacity <= 0 && s.backdropBlurPx <= 0) continue;
            Rect sr = ScrimNormToScreen(new Rect(s.x, s.y, s.w, s.h));
            double scale = _viewportRect.Width / Math.Max(1.0, s.refW > 0 ? s.refW : 1280);
            MediaColor col = ParseMediaColor(s.colorHex, MediaColor.FromRgb(8, 13, 20));
            byte alpha = (byte)Math.Clamp(Math.Round(Math.Clamp(s.opacity, 0, 100) * 2.55), 0, 255);
            var fill = new SolidColorBrush(MediaColor.FromArgb(alpha, col.R, col.G, col.B));

            FrameworkElement el;
            if (string.Equals(s.shape, "ellipse", StringComparison.OrdinalIgnoreCase))
            {
                el = new Ellipse { Width = sr.Width, Height = sr.Height, Fill = fill, IsHitTestVisible = false };
            }
            else
            {
                double radius = Math.Max(0, s.cornerRadiusPx * scale);
                var bd = new Border
                {
                    Width = sr.Width, Height = sr.Height,
                    Background = fill,
                    CornerRadius = new CornerRadius(radius),
                    IsHitTestVisible = false
                };
                if (s.backdropBlurPx > 0)
                {
                    bd.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(65, 255, 255, 255));
                    bd.BorderThickness = new Thickness(1);
                }
                el = bd;
            }
            if (s.featherPx > 0)
                el.Effect = new BlurEffect { Radius = Math.Max(0.5, s.featherPx * 0.65 * scale) };

            Canvas.SetLeft(el, sr.Left);
            Canvas.SetTop(el, sr.Top);
            ScrimPreviewCanvas.Children.Add(el);
        }
    }

    private void CanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateImageRect();
        UpdateGuideOverlay();
        RedrawScrimPreview();
        RedrawOverlay();
    }

    private void SetMode(EditorMode mode)
    {
        if (!_isRaster && mode != EditorMode.Scrim) return;
        _mode = mode;
        BtnModeScrim.Style = (Style)FindResource(mode == EditorMode.Scrim ? "NavBtnActive" : "NavBtn");
        BtnModeMove.Style = (Style)FindResource(mode == EditorMode.Move ? "NavBtnActive" : "NavBtn");
        BtnModeCrop.Style = (Style)FindResource(mode == EditorMode.Crop ? "NavBtnActive" : "NavBtn");
        if (mode == EditorMode.Move && ExpPosition != null)
            ExpPosition.IsExpanded = true;
        UpdateCanvasCursor();
        TxtCanvasHint.Text = mode switch
        {
            EditorMode.Move => "提示：直接拖动画面移动壁纸位置，滚轮可缩放；开启「Steam 界面参考」可边看文字位置边构图。",
            EditorMode.Crop => "提示：拖动裁剪框或 8 个控制点调整裁剪范围；可在右侧选择预设比例。",
            _ => _isRaster
                ? "提示：在画面拖拽新建随窗口自适应的遮罩（视频/静态图通用）；按住空格或中键可拖动壁纸。"
                : "提示：在画面拖拽新建随窗口自适应的遮罩（实时叠加在动态视频/背景之上，改窗口大小不偏移）。"
        };
        RenderPreviewNow();
    }

    private void BtnModeScrim_Click(object sender, RoutedEventArgs e) => SetMode(EditorMode.Scrim);
    private void BtnModeMove_Click(object sender, RoutedEventArgs e) => SetMode(EditorMode.Move);
    private void BtnModeCrop_Click(object sender, RoutedEventArgs e) => SetMode(EditorMode.Crop);

    private void BtnRotate90_Click(object sender, RoutedEventArgs e)
    {
        if (!_isRaster) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        _recipe.rotationDeg = (_recipe.rotationDeg + 90) % 360;
        RecordDiscreteUndo(before);
        RenderPreviewNow();
    }

    private void BtnFlipH_Click(object sender, RoutedEventArgs e)
    {
        if (!_isRaster) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        _recipe.flipH = !_recipe.flipH;
        RecordDiscreteUndo(before);
        RenderPreviewNow();
    }

    private void BtnFlipV_Click(object sender, RoutedEventArgs e)
    {
        if (!_isRaster) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        _recipe.flipV = !_recipe.flipV;
        RecordDiscreteUndo(before);
        RenderPreviewNow();
    }

    private async Task<bool> TryFetchTransparentGuideAsync(bool updateUiHint = true)
    {
        if (_transparentGuide != null) return true;
        if (string.IsNullOrEmpty(_steamDir) || _guideLoading) return false;

        _guideLoading = true;
        _guideCts?.Cancel();
        _guideCts?.Dispose();
        _guideCts = new CancellationTokenSource();
        var ct = _guideCts.Token;
        ChkShowGuide.IsEnabled = false;
        string prevHint = TxtCanvasHint.Text;
        if (updateUiHint)
            TxtCanvasHint.Text = "正在抓取透明 Steam 界面参考（不含壁纸）…";
        try
        {
            string queryPage = _pageTag == "loading" ? "login" : _pageTag;
            bool isHtmlMode = !File.Exists(Path.Combine(_steamDir, "version.dll"));
            var snap = await SteamLivePreviewClient.CaptureAsync(
                _steamDir, queryPage, isHtmlMode,
                tryPixelCapture: true, allowAutoOpen: false, ct,
                opaqueCapture: false, skipMetadataPull: true, silentLog: true);
            if (ct.IsCancellationRequested) return false;
            if (snap.Connected && !snap.OpaqueCapture && snap.TransparentUiImage != null)
            {
                _transparentGuide = snap.TransparentUiImage;
                if (!string.IsNullOrEmpty(_themeRootDir))
                {
                    try { RealUiTemplateStore.SaveTemplate(_themeRootDir, _pageTag, snap.TransparentUiImage); } catch { }
                }
                if (updateUiHint) TxtCanvasHint.Text = prevHint;
                return true;
            }
            if (!string.IsNullOrEmpty(_themeRootDir))
            {
                var (saved, _) = RealUiTemplateStore.LoadTemplate(_themeRootDir, _pageTag);
                if (saved != null)
                {
                    _transparentGuide = saved;
                    if (updateUiHint) TxtCanvasHint.Text = "当前窗口未打开，已使用已保存的真实 Steam 参考图";
                    return true;
                }
            }
            if (updateUiHint)
            {
                TxtCanvasHint.Text = snap.OpaqueCapture
                    ? "当前 Steam 商店/社区未启用透明背景，无法叠加透明界面参考"
                    : "未检测到已打开的对应 Steam 窗口，无法叠加透明界面参考";
            }
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ImageEditor", "Transparent guide capture failed", ex);
            if (!ct.IsCancellationRequested && updateUiHint)
                TxtCanvasHint.Text = "抓取透明 Steam 界面参考失败，请确认 Steam 对应窗口已打开";
            return false;
        }
        finally
        {
            _guideLoading = false;
            if (!ct.IsCancellationRequested) ChkShowGuide.IsEnabled = true;
        }
    }

    private async void ChkShowGuide_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        bool want = ChkShowGuide.IsChecked == true;
        if (!want)
        {
            _guideCts?.Cancel();
            SldGuideOpacity.Visibility = Visibility.Collapsed;
            LblGuideOpacity.Visibility = Visibility.Collapsed;
            UpdateImageRect();
            UpdateGuideOverlay();
            RedrawScrimPreview();
            RedrawOverlay();
            return;
        }

        if (_transparentGuide != null)
        {
            SldGuideOpacity.Visibility = Visibility.Visible;
            LblGuideOpacity.Visibility = Visibility.Visible;
            UpdateImageRect();
            UpdateGuideOverlay();
            RedrawScrimPreview();
            RedrawOverlay();
            return;
        }

        if (string.IsNullOrEmpty(_steamDir))
        {
            _syncing = true;
            ChkShowGuide.IsChecked = false;
            _syncing = false;
            return;
        }

        bool ok = await TryFetchTransparentGuideAsync(updateUiHint: true);
        if (ok)
        {
            SldGuideOpacity.Visibility = Visibility.Visible;
            LblGuideOpacity.Visibility = Visibility.Visible;
        }
        else
        {
            _syncing = true;
            ChkShowGuide.IsChecked = false;
            _syncing = false;
            SldGuideOpacity.Visibility = Visibility.Collapsed;
            LblGuideOpacity.Visibility = Visibility.Collapsed;
        }
        UpdateImageRect();
        UpdateGuideOverlay();
        RedrawScrimPreview();
        RedrawOverlay();
    }

    private void SldGuideOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblGuideOpacity == null || GuideOverlayImage == null) return;
        int pct = (int)Math.Round(SldGuideOpacity.Value);
        LblGuideOpacity.Text = $"{pct}%";
        GuideOverlayImage.Opacity = pct / 100.0;
    }

    // ==================== SCRIM REGION MANAGEMENT ====================

    private void RefreshRegionList()
    {
        bool prev = _syncing;
        _syncing = true;
        LstRegions.ItemsSource = _scrims.Select((s, i) => new RegionItem { Index = i, Scrim = s }).ToList();
        if (_selectedIndex >= 0 && _selectedIndex < _scrims.Count)
            LstRegions.SelectedIndex = _selectedIndex;
        else
            LstRegions.SelectedIndex = -1;
        _syncing = prev;
    }

    private void SyncRegionControls()
    {
        bool has = _selectedIndex >= 0 && _selectedIndex < _scrims.Count;
        RegionPropsPanel.IsEnabled = has;
        BtnDupRegion.IsEnabled = has;
        BtnDelRegion.IsEnabled = has;
        if (!has) return;

        var s = _scrims[_selectedIndex];
        bool prev = _syncing;
        _syncing = true;
        CmbRegionShape.SelectedIndex = s.shape == "ellipse" ? 1 : 0;
        int anchorIdx = Array.FindIndex(AnchorTags, t => string.Equals(t, s.anchor, StringComparison.OrdinalIgnoreCase));
        CmbRegionAnchor.SelectedIndex = anchorIdx >= 0 ? anchorIdx : 0;
        SldRegionOpacity.Value = Math.Clamp(s.opacity, 0, 100);
        SldRegionRadius.Value = Math.Clamp(s.cornerRadiusPx, 0, 200);
        SldRegionFeather.Value = Math.Clamp(s.featherPx, 0, 160);
        SldRegionBlur.Value = Math.Clamp(s.backdropBlurPx, 0, 30);
        LblRegionOpacity.Text = $"{s.opacity}%";
        LblRegionRadius.Text = $"{s.cornerRadiusPx} px";
        LblRegionFeather.Text = $"{s.featherPx} px";
        LblRegionBlur.Text = $"{s.backdropBlurPx} px";
        _syncing = prev;
    }

    private void SyncPositionControls()
    {
        if (SldImageScale == null || LblImageScale == null) return;
        bool prev = _syncing;
        _syncing = true;
        double scale = _recipe.imageScale <= 0.01 ? 1.0 : Math.Clamp(_recipe.imageScale, 0.5, 2.5);
        int scalePct = (int)Math.Round(scale * 100.0);
        int offXPct = (int)Math.Round(Math.Clamp(_recipe.imageOffsetX, -1.0, 1.0) * 100.0);
        int offYPct = (int)Math.Round(Math.Clamp(_recipe.imageOffsetY, -1.0, 1.0) * 100.0);
        SldImageScale.Value = scalePct;
        SldImageOffsetX.Value = offXPct;
        SldImageOffsetY.Value = offYPct;
        LblImageScale.Text = $"{scalePct}%";
        LblImageOffsetX.Text = $"{offXPct}%";
        LblImageOffsetY.Text = $"{offYPct}%";
        _syncing = prev;
    }

    private void SyncGlobalControls()
    {
        bool prev = _syncing;
        _syncing = true;
        SldBrightness.Value = Math.Clamp(_recipe.brightness, -50, 50);
        SldContrast.Value = Math.Clamp(_recipe.contrast, -50, 50);
        SldSaturation.Value = Math.Clamp(_recipe.saturation, -100, 100);
        SldGlobalBlur.Value = Math.Clamp(_recipe.globalBlurPx, 0, 25);
        SldVignette.Value = Math.Clamp(_recipe.vignette, 0, 100);
        LblBrightness.Text = _recipe.brightness.ToString();
        LblContrast.Text = _recipe.contrast.ToString();
        LblSaturation.Text = _recipe.saturation.ToString();
        LblGlobalBlur.Text = $"{_recipe.globalBlurPx} px";
        LblVignette.Text = $"{_recipe.vignette}%";
        _syncing = prev;
    }

    private void OnTransformSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isRaster || _syncing || !IsLoaded || LblImageScale == null || SldImageScale == null) return;
        BeginContinuousChange();
        int scalePct = (int)Math.Round(SldImageScale.Value);
        int offXPct = (int)Math.Round(SldImageOffsetX.Value);
        int offYPct = (int)Math.Round(SldImageOffsetY.Value);
        _recipe.imageScale = scalePct / 100.0;
        _recipe.imageOffsetX = offXPct / 100.0;
        _recipe.imageOffsetY = offYPct / 100.0;
        LblImageScale.Text = $"{scalePct}%";
        LblImageOffsetX.Text = $"{offXPct}%";
        LblImageOffsetY.Text = $"{offYPct}%";
        ScheduleRender();
    }

    private void BtnResetPosition_Click(object sender, RoutedEventArgs e)
    {
        if (!_isRaster) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        _recipe.imageScale = 1.0;
        _recipe.imageOffsetX = 0.0;
        _recipe.imageOffsetY = 0.0;
        SyncPositionControls();
        RecordDiscreteUndo(before);
        RenderPreviewNow();
    }

    private void BtnAddRegion_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        var (rw, rh) = DefaultViewportRefSize();
        int n = _scrims.Count + 1;
        _scrims.Add(new ViewportScrim
        {
            name = $"遮罩 {n}",
            anchor = _pageTag is "login" or "loading" ? "center" : "percent",
            x = 0.08 + ((n - 1) % 3) * 0.04,
            y = 0.14 + ((n - 1) % 3) * 0.04,
            refW = rw,
            refH = rh
        });
        _selectedIndex = _scrims.Count - 1;
        RefreshRegionList();
        SyncRegionControls();
        RecordDiscreteUndo(before);
        if (_mode != EditorMode.Scrim) SetMode(EditorMode.Scrim);
        else RenderPreviewNow();
    }

    private void BtnDupRegion_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedIndex < 0 || _selectedIndex >= _scrims.Count) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        var clone = _scrims[_selectedIndex].Clone($"遮罩 {_scrims.Count + 1}");
        clone.x = Math.Min(0.85, clone.x + 0.03);
        clone.y = Math.Min(0.85, clone.y + 0.03);
        _scrims.Add(clone);
        _selectedIndex = _scrims.Count - 1;
        RefreshRegionList();
        SyncRegionControls();
        RecordDiscreteUndo(before);
        RenderPreviewNow();
    }

    private void BtnDelRegion_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedIndex < 0 || _selectedIndex >= _scrims.Count) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        _scrims.RemoveAt(_selectedIndex);
        _selectedIndex = _scrims.Count > 0 ? Math.Min(_selectedIndex, _scrims.Count - 1) : -1;
        RefreshRegionList();
        SyncRegionControls();
        RecordDiscreteUndo(before);
        RenderPreviewNow();
    }

    private void LstRegions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        _selectedIndex = LstRegions.SelectedIndex;
        SyncRegionControls();
        RedrawOverlay();
    }

    private void OnRegionPropChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !IsLoaded || _selectedIndex < 0 || _selectedIndex >= _scrims.Count) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        var s = _scrims[_selectedIndex];
        if (ReferenceEquals(sender, CmbRegionShape) && CmbRegionShape.SelectedItem is ComboBoxItem sh && sh.Tag is string shTag)
            s.shape = shTag;
        else if (ReferenceEquals(sender, CmbRegionAnchor) && CmbRegionAnchor.SelectedItem is ComboBoxItem an && an.Tag is string anTag)
        {
            var (rw, rh) = DefaultViewportRefSize();
            s.anchor = anTag;
            s.refW = rw;
            s.refH = rh;
        }
        RefreshRegionList();
        RecordDiscreteUndo(before);
        RedrawScrimPreview();
        RedrawOverlay();
    }

    private void BtnRegionColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedIndex < 0 || _selectedIndex >= _scrims.Count) return;
        if (sender is WpfButton btn && btn.Tag is string hex)
        {
            FlushPendingSliderHistory();
            var before = CaptureSnapshot();
            _scrims[_selectedIndex].colorHex = hex;
            RecordDiscreteUndo(before);
            RedrawScrimPreview();
        }
    }

    private void BtnPickRegionColor_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedIndex < 0 || _selectedIndex >= _scrims.Count) return;
        var cur = ImageEditorEngine.ParseHexColor(_scrims[_selectedIndex].colorHex, System.Drawing.Color.FromArgb(8, 13, 20));
        using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = cur };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            FlushPendingSliderHistory();
            var before = CaptureSnapshot();
            _scrims[_selectedIndex].colorHex = $"#{dlg.Color.R:x2}{dlg.Color.G:x2}{dlg.Color.B:x2}";
            RecordDiscreteUndo(before);
            RedrawScrimPreview();
        }
    }

    private void OnRegionSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || !IsLoaded || _selectedIndex < 0 || _selectedIndex >= _scrims.Count) return;
        BeginContinuousChange();
        var s = _scrims[_selectedIndex];
        s.opacity = (int)Math.Round(SldRegionOpacity.Value);
        s.cornerRadiusPx = (int)Math.Round(SldRegionRadius.Value);
        s.featherPx = (int)Math.Round(SldRegionFeather.Value);
        s.backdropBlurPx = (int)Math.Round(SldRegionBlur.Value);
        LblRegionOpacity.Text = $"{s.opacity}%";
        LblRegionRadius.Text = $"{s.cornerRadiusPx} px";
        LblRegionFeather.Text = $"{s.featherPx} px";
        LblRegionBlur.Text = $"{s.backdropBlurPx} px";
        if (ReferenceEquals(sender, SldRegionOpacity)) RefreshRegionList();
        RedrawScrimPreview();
    }

    private void OnGlobalSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isRaster || _syncing || !IsLoaded) return;
        BeginContinuousChange();
        _recipe.brightness = (int)Math.Round(SldBrightness.Value);
        _recipe.contrast = (int)Math.Round(SldContrast.Value);
        _recipe.saturation = (int)Math.Round(SldSaturation.Value);
        _recipe.globalBlurPx = (int)Math.Round(SldGlobalBlur.Value);
        _recipe.vignette = (int)Math.Round(SldVignette.Value);
        LblBrightness.Text = _recipe.brightness.ToString();
        LblContrast.Text = _recipe.contrast.ToString();
        LblSaturation.Text = _recipe.saturation.ToString();
        LblGlobalBlur.Text = $"{_recipe.globalBlurPx} px";
        LblVignette.Text = $"{_recipe.vignette}%";
        ScheduleRender();
    }

    private void CmbAspect_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isRaster || _sourceBitmap == null || _syncing || CmbAspect?.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        _aspectRatio = tag switch
        {
            "16:9" => 16.0 / 9.0,
            "16:10" => 16.0 / 10.0,
            "700:440" => 700.0 / 440.0,
            "4:3" => 4.0 / 3.0,
            "1:1" => 1.0,
            _ => 0
        };
        if (_aspectRatio > 0 && _lastPreview != null)
        {
            FlushPendingSliderHistory();
            var before = CaptureSnapshot();
            bool swap = ((_recipe.rotationDeg % 360) + 360) % 360 is 90 or 270;
            double imgW = swap ? _sourceBitmap.Height : _sourceBitmap.Width;
            double imgH = swap ? _sourceBitmap.Width : _sourceBitmap.Height;
            double imgRatio = imgW / Math.Max(1.0, imgH);
            if (imgRatio > _aspectRatio)
            {
                _recipe.cropH = 1.0;
                _recipe.cropW = Math.Clamp(_aspectRatio / imgRatio, 0.05, 1.0);
                _recipe.cropY = 0.0;
                _recipe.cropX = (1.0 - _recipe.cropW) * 0.5;
            }
            else
            {
                _recipe.cropW = 1.0;
                _recipe.cropH = Math.Clamp(imgRatio / _aspectRatio, 0.05, 1.0);
                _recipe.cropX = 0.0;
                _recipe.cropY = (1.0 - _recipe.cropH) * 0.5;
            }
            RecordDiscreteUndo(before);
            RenderPreviewNow();
        }
    }

    private void BtnResetCrop_Click(object sender, RoutedEventArgs e)
    {
        if (!_isRaster) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        _recipe.cropX = 0; _recipe.cropY = 0; _recipe.cropW = 1; _recipe.cropH = 1;
        _syncing = true;
        CmbAspect.SelectedIndex = 0;
        _syncing = false;
        RecordDiscreteUndo(before);
        RenderPreviewNow();
    }

    // ==================== OVERLAY DRAWING & MOUSE INTERACTION ====================

    private void RedrawOverlay()
    {
        OverlayCanvas.Children.Clear();
        if (_imageRect.IsEmpty || _imageRect.Width <= 2 || _imageRect.Height <= 2) return;

        if (_mode == EditorMode.Crop)
        {
            Rect cr = ImageNormToScreen(new Rect(_recipe.cropX, _recipe.cropY, _recipe.cropW, _recipe.cropH));
            var maskBrush = new SolidColorBrush(MediaColor.FromArgb(145, 0, 0, 0));
            AddMaskRect(_imageRect.Left, _imageRect.Top, _imageRect.Width, Math.Max(0, cr.Top - _imageRect.Top), maskBrush);
            AddMaskRect(_imageRect.Left, cr.Bottom, _imageRect.Width, Math.Max(0, _imageRect.Bottom - cr.Bottom), maskBrush);
            AddMaskRect(_imageRect.Left, cr.Top, Math.Max(0, cr.Left - _imageRect.Left), cr.Height, maskBrush);
            AddMaskRect(cr.Right, cr.Top, Math.Max(0, _imageRect.Right - cr.Right), cr.Height, maskBrush);

            var border = new WpfRectangle
            {
                Width = cr.Width, Height = cr.Height,
                Stroke = new SolidColorBrush(MediaColor.FromRgb(57, 197, 187)),
                StrokeThickness = 1.5, IsHitTestVisible = false
            };
            Canvas.SetLeft(border, cr.Left);
            Canvas.SetTop(border, cr.Top);
            OverlayCanvas.Children.Add(border);

            var gridBrush = new SolidColorBrush(MediaColor.FromArgb(90, 255, 255, 255));
            for (int i = 1; i <= 2; i++)
            {
                double gx = cr.Left + cr.Width * i / 3.0;
                double gy = cr.Top + cr.Height * i / 3.0;
                OverlayCanvas.Children.Add(new Line { X1 = gx, Y1 = cr.Top, X2 = gx, Y2 = cr.Bottom, Stroke = gridBrush, StrokeThickness = 0.8, IsHitTestVisible = false });
                OverlayCanvas.Children.Add(new Line { X1 = cr.Left, Y1 = gy, X2 = cr.Right, Y2 = gy, Stroke = gridBrush, StrokeThickness = 0.8, IsHitTestVisible = false });
            }
            DrawHandles(cr);
            return;
        }

        if (ChkShowGuide.IsChecked == true && _transparentGuide != null && !_viewportRect.IsEmpty)
        {
            var vpBorder = new WpfRectangle
            {
                Width = _viewportRect.Width, Height = _viewportRect.Height,
                Stroke = new SolidColorBrush(MediaColor.FromArgb(140, 148, 198, 230)),
                StrokeThickness = 1,
                StrokeDashArray = [5, 4],
                IsHitTestVisible = false
            };
            Canvas.SetLeft(vpBorder, _viewportRect.Left);
            Canvas.SetTop(vpBorder, _viewportRect.Top);
            OverlayCanvas.Children.Add(vpBorder);
        }

        if (_mode == EditorMode.Move) return;

        for (int i = 0; i < _scrims.Count; i++)
        {
            var s = _scrims[i];
            Rect sr = ScrimNormToScreen(new Rect(s.x, s.y, s.w, s.h));
            bool selected = i == _selectedIndex;
            var stroke = new SolidColorBrush(selected
                ? MediaColor.FromRgb(93, 226, 216)
                : MediaColor.FromArgb(140, 220, 232, 245));
            Shape outline = s.shape == "ellipse"
                ? new Ellipse { Width = sr.Width, Height = sr.Height, Stroke = stroke, StrokeThickness = selected ? 1.5 : 1, StrokeDashArray = [4, 3], IsHitTestVisible = false }
                : new WpfRectangle { Width = sr.Width, Height = sr.Height, Stroke = stroke, StrokeThickness = selected ? 1.5 : 1, StrokeDashArray = [4, 3], IsHitTestVisible = false };
            Canvas.SetLeft(outline, sr.Left);
            Canvas.SetTop(outline, sr.Top);
            OverlayCanvas.Children.Add(outline);
            if (selected) DrawHandles(sr);
        }
    }

    private void AddMaskRect(double x, double y, double w, double h, System.Windows.Media.Brush fill)
    {
        if (w <= 0 || h <= 0) return;
        var rect = new WpfRectangle { Width = w, Height = h, Fill = fill, IsHitTestVisible = false };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        OverlayCanvas.Children.Add(rect);
    }

    private void DrawHandles(Rect sr)
    {
        var fill = new SolidColorBrush(MediaColor.FromRgb(93, 226, 216));
        var stroke = new SolidColorBrush(MediaColor.FromRgb(12, 16, 22));
        foreach (var (_, pt) in GetHandlePoints(sr))
        {
            var h = new WpfRectangle { Width = 8, Height = 8, Fill = fill, Stroke = stroke, StrokeThickness = 1, IsHitTestVisible = false };
            Canvas.SetLeft(h, pt.X - 4);
            Canvas.SetTop(h, pt.Y - 4);
            OverlayCanvas.Children.Add(h);
        }
    }

    private static (string Name, WpfPoint Pt)[] GetHandlePoints(Rect r) =>
    [
        ("nw", new WpfPoint(r.Left, r.Top)),
        ("n",  new WpfPoint(r.Left + r.Width * 0.5, r.Top)),
        ("ne", new WpfPoint(r.Right, r.Top)),
        ("e",  new WpfPoint(r.Right, r.Top + r.Height * 0.5)),
        ("se", new WpfPoint(r.Right, r.Bottom)),
        ("s",  new WpfPoint(r.Left + r.Width * 0.5, r.Bottom)),
        ("sw", new WpfPoint(r.Left, r.Bottom)),
        ("w",  new WpfPoint(r.Left, r.Top + r.Height * 0.5))
    ];

    private Rect ImageNormToScreen(Rect n) => new(
        _imageRect.Left + n.X * _imageRect.Width,
        _imageRect.Top + n.Y * _imageRect.Height,
        Math.Max(2, n.Width * _imageRect.Width),
        Math.Max(2, n.Height * _imageRect.Height));

    private Rect ScrimNormToScreen(Rect n) => new(
        _viewportRect.Left + n.X * _viewportRect.Width,
        _viewportRect.Top + n.Y * _viewportRect.Height,
        Math.Max(2, n.Width * _viewportRect.Width),
        Math.Max(2, n.Height * _viewportRect.Height));

    private Rect ActiveCoordSpace() => _mode == EditorMode.Crop ? _imageRect : _viewportRect;

    private Rect ActiveNormToScreen(Rect n) => _mode == EditorMode.Crop ? ImageNormToScreen(n) : ScrimNormToScreen(n);

    private Rect ActiveNormRect()
    {
        if (_mode == EditorMode.Crop) return new Rect(_recipe.cropX, _recipe.cropY, _recipe.cropW, _recipe.cropH);
        if (_mode == EditorMode.Scrim && _selectedIndex >= 0 && _selectedIndex < _scrims.Count)
        {
            var s = _scrims[_selectedIndex];
            return new Rect(s.x, s.y, s.w, s.h);
        }
        return Rect.Empty;
    }

    private void ApplyActiveNormRect(Rect n)
    {
        if (_mode == EditorMode.Crop)
        {
            double cx = Math.Clamp(n.X, 0, 0.96);
            double cy = Math.Clamp(n.Y, 0, 0.96);
            double cw = Math.Clamp(n.Width, 0.04, 1.0 - cx);
            double ch = Math.Clamp(n.Height, 0.04, 1.0 - cy);
            _recipe.cropX = cx; _recipe.cropY = cy; _recipe.cropW = cw; _recipe.cropH = ch;
        }
        else if (_mode == EditorMode.Scrim && _selectedIndex >= 0 && _selectedIndex < _scrims.Count)
        {
            var (rw, rh) = DefaultViewportRefSize();
            var s = _scrims[_selectedIndex];
            s.x = Math.Clamp(n.X, -0.3, 0.98);
            s.y = Math.Clamp(n.Y, -0.3, 0.98);
            s.w = Math.Clamp(n.Width, 0.02, 1.5);
            s.h = Math.Clamp(n.Height, 0.02, 1.5);
            s.refW = rw;
            s.refH = rh;
        }
    }

    private string HitTestHandle(Rect sr, WpfPoint p)
    {
        foreach (var (name, pt) in GetHandlePoints(sr))
            if (Math.Abs(p.X - pt.X) <= 8 && Math.Abs(p.Y - pt.Y) <= 8) return name;
        return "";
    }

    private void StartPanDrag(WpfPoint p)
    {
        if (!_isRaster) return;
        FlushPendingSliderHistory();
        _dragPreSnapshot = CaptureSnapshot();
        _dragMode = DragMode.PanImage;
        _dragStart = p;
        _dragStartOffsetX = _recipe.imageOffsetX;
        _dragStartOffsetY = _recipe.imageOffsetY;
        OverlayCanvas.CaptureMouse();
    }

    private void FinishDrag()
    {
        if (_dragMode == DragMode.None) return;
        OverlayCanvas.ReleaseMouseCapture();
        _dragMode = DragMode.None;
        _dragHandle = "";
        if (_dragPreSnapshot != null)
        {
            var before = _dragPreSnapshot;
            _dragPreSnapshot = null;
            if (StateChangedSince(before))
                PushUndoEntry(before);
        }
        RenderPreviewNow();
    }

    private void OverlayCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_imageRect.IsEmpty) return;
        if (_isRaster && e.ChangedButton == MouseButton.Middle && _mode != EditorMode.Crop)
        {
            StartPanDrag(e.GetPosition(OverlayCanvas));
            e.Handled = true;
        }
    }

    private void OverlayCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && _dragMode == DragMode.PanImage)
        {
            FinishDrag();
            e.Handled = true;
        }
    }

    private void OverlayCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_isRaster) return;
        if (_mode != EditorMode.Move && (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        BeginContinuousChange();
        double cur = _recipe.imageScale <= 0.01 ? 1.0 : _recipe.imageScale;
        double step = e.Delta > 0 ? 0.05 : -0.05;
        _recipe.imageScale = Math.Clamp(Math.Round((cur + step) * 100.0) / 100.0, 0.50, 2.50);
        SyncPositionControls();
        ScheduleRender();
        e.Handled = true;
    }

    private void OverlayCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_imageRect.IsEmpty) return;
        WpfPoint p = e.GetPosition(OverlayCanvas);
        if (_isRaster && (_mode == EditorMode.Move || (_mode == EditorMode.Scrim && _spacePanHeld)))
        {
            StartPanDrag(p);
            return;
        }

        _dragStart = p;

        Rect curNorm = ActiveNormRect();
        if (!curNorm.IsEmpty)
        {
            Rect sr = ActiveNormToScreen(curNorm);
            string handle = HitTestHandle(sr, p);
            if (handle.Length > 0)
            {
                FlushPendingSliderHistory();
                _dragPreSnapshot = CaptureSnapshot();
                _dragMode = DragMode.Resize;
                _dragHandle = handle;
                _dragStartNorm = curNorm;
                OverlayCanvas.CaptureMouse();
                return;
            }
            if (sr.Contains(p))
            {
                FlushPendingSliderHistory();
                _dragPreSnapshot = CaptureSnapshot();
                _dragMode = DragMode.Move;
                _dragStartNorm = curNorm;
                OverlayCanvas.CaptureMouse();
                return;
            }
        }

        if (_mode == EditorMode.Crop) return;

        // Check if user clicked another existing scrim
        for (int i = _scrims.Count - 1; i >= 0; i--)
        {
            var s = _scrims[i];
            if (ScrimNormToScreen(new Rect(s.x, s.y, s.w, s.h)).Contains(p))
            {
                FlushPendingSliderHistory();
                _dragPreSnapshot = CaptureSnapshot();
                _selectedIndex = i;
                RefreshRegionList();
                SyncRegionControls();
                _dragMode = DragMode.Move;
                _dragStartNorm = new Rect(s.x, s.y, s.w, s.h);
                OverlayCanvas.CaptureMouse();
                RedrawOverlay();
                return;
            }
        }

        // Start drawing a brand new viewport-responsive scrim
        Rect vp = _viewportRect.IsEmpty ? _imageRect : _viewportRect;
        var (rw, rh) = DefaultViewportRefSize();
        FlushPendingSliderHistory();
        _dragPreSnapshot = CaptureSnapshot();
        double nx = Math.Clamp((p.X - vp.Left) / vp.Width, 0, 0.98);
        double ny = Math.Clamp((p.Y - vp.Top) / vp.Height, 0, 0.98);
        var created = new ViewportScrim
        {
            name = $"遮罩 {_scrims.Count + 1}",
            anchor = _pageTag is "login" or "loading" ? "center" : "percent",
            x = nx, y = ny, w = 0.02, h = 0.02, refW = rw, refH = rh
        };
        _scrims.Add(created);
        _selectedIndex = _scrims.Count - 1;
        _dragMode = DragMode.DrawNew;
        _dragStartNorm = new Rect(nx, ny, 0.02, 0.02);
        RefreshRegionList();
        SyncRegionControls();
        OverlayCanvas.CaptureMouse();
        RedrawScrimPreview();
        RedrawOverlay();
    }

    private void OverlayCanvas_MouseMove(object sender, WpfMouseEventArgs e)
    {
        if (_dragMode == DragMode.None || _imageRect.IsEmpty) return;
        WpfPoint p = e.GetPosition(OverlayCanvas);

        if (_dragMode == DragMode.PanImage)
        {
            double pdx = (p.X - _dragStart.X) / _imageRect.Width;
            double pdy = (p.Y - _dragStart.Y) / _imageRect.Height;
            _recipe.imageOffsetX = Math.Clamp(_dragStartOffsetX + pdx, -1.0, 1.0);
            _recipe.imageOffsetY = Math.Clamp(_dragStartOffsetY + pdy, -1.0, 1.0);
            SyncPositionControls();
            ScheduleRender();
            return;
        }

        Rect space = ActiveCoordSpace();
        if (space.IsEmpty || space.Width <= 1 || space.Height <= 1) return;
        double dx = (p.X - _dragStart.X) / space.Width;
        double dy = (p.Y - _dragStart.Y) / space.Height;

        if (_dragMode == DragMode.Move)
        {
            double nx = _dragStartNorm.X + dx;
            double ny = _dragStartNorm.Y + dy;
            if (_mode == EditorMode.Crop)
            {
                nx = Math.Clamp(nx, 0, 1.0 - _dragStartNorm.Width);
                ny = Math.Clamp(ny, 0, 1.0 - _dragStartNorm.Height);
            }
            ApplyActiveNormRect(new Rect(nx, ny, _dragStartNorm.Width, _dragStartNorm.Height));
        }
        else if (_dragMode == DragMode.DrawNew)
        {
            double px = Math.Clamp((p.X - space.Left) / space.Width, 0, 1);
            double py = Math.Clamp((p.Y - space.Top) / space.Height, 0, 1);
            double x = Math.Min(_dragStartNorm.X, px);
            double y = Math.Min(_dragStartNorm.Y, py);
            double w = Math.Max(0.02, Math.Abs(px - _dragStartNorm.X));
            double h = Math.Max(0.02, Math.Abs(py - _dragStartNorm.Y));
            ApplyActiveNormRect(new Rect(x, y, w, h));
        }
        else if (_dragMode == DragMode.Resize)
        {
            double left = _dragStartNorm.Left;
            double top = _dragStartNorm.Top;
            double right = _dragStartNorm.Right;
            double bottom = _dragStartNorm.Bottom;
            if (_dragHandle.Contains('w')) left = Math.Min(right - 0.04, left + dx);
            if (_dragHandle.Contains('e')) right = Math.Max(left + 0.04, right + dx);
            if (_dragHandle.Contains('n')) top = Math.Min(bottom - 0.04, top + dy);
            if (_dragHandle.Contains('s')) bottom = Math.Max(top + 0.04, bottom + dy);
            if (_mode == EditorMode.Crop && _sourceBitmap != null)
            {
                left = Math.Clamp(left, 0, 0.96);
                top = Math.Clamp(top, 0, 0.96);
                right = Math.Clamp(right, left + 0.04, 1);
                bottom = Math.Clamp(bottom, top + 0.04, 1);
                if (_aspectRatio > 0)
                {
                    bool swap = ((_recipe.rotationDeg % 360) + 360) % 360 is 90 or 270;
                    double imgW = swap ? _sourceBitmap.Height : _sourceBitmap.Width;
                    double imgH = swap ? _sourceBitmap.Width : _sourceBitmap.Height;
                    double wantNormH = (right - left) * imgW / (_aspectRatio * imgH);
                    if (top + wantNormH <= 1.0) bottom = top + Math.Max(0.04, wantNormH);
                    else
                    {
                        double wantNormW = (bottom - top) * imgH * _aspectRatio / imgW;
                        right = Math.Min(1.0, left + Math.Max(0.04, wantNormW));
                    }
                }
            }
            ApplyActiveNormRect(new Rect(left, top, right - left, bottom - top));
        }

        if (_mode != EditorMode.Crop) RedrawScrimPreview();
        RedrawOverlay();
    }

    private void OverlayCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => FinishDrag();

    // ==================== ACTIONS ====================

    private void BtnResetAll_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "确定放弃所有遮罩、裁剪、移动与调色改动吗？",
            "还原原图", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        FlushPendingSliderHistory();
        var before = CaptureSnapshot();
        _recipe = _isRaster ? new ImageEditRecipe { sourceFile = Path.GetFileName(_effectiveSourcePath) } : new ImageEditRecipe();
        _scrims.Clear();
        _selectedIndex = -1;
        _syncing = true;
        CmbAspect.SelectedIndex = 0;
        _syncing = false;
        SyncAllControls();
        RecordDiscreteUndo(before);
        RenderPreviewNow();
    }

    private async void BtnExportOverlay_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingSliderHistory();
        BtnExportOverlay.IsEnabled = false;
        try
        {
            if (_transparentGuide == null && !string.IsNullOrEmpty(_steamDir))
                await TryFetchTransparentGuideAsync(updateUiHint: true);

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出叠加参考 / Photoshop 分层文件",
                Filter = "Photoshop 分层文件 - 含壁纸与 Steam 界面层 (*.psd)|*.psd|叠加合成参考图 - 壁纸+Steam界面 (*.png)|*.png|同尺寸透明 Steam 界面参考层 (*.png)|*.png",
                FileName = $"{_pageTag}-steam-overlay.psd"
            };
            if (dlg.ShowDialog(this) != true) return;

            double guideOpacity = SldGuideOpacity.Value / 100.0;
            using Bitmap? guideBmp = _transparentGuide != null
                ? ImageEditorEngine.BitmapSourceToGdiBitmap(_transparentGuide)
                : null;
            var (outW, outH) = _isRaster && _sourceBitmap != null
                ? ImageEditorEngine.GetOutputDimensions(_sourceBitmap.Width, _sourceBitmap.Height, _recipe)
                : (guideBmp != null ? (guideBmp.Width, guideBmp.Height) : DefaultViewportRefSize());

            string? srcPath = _isRaster ? _effectiveSourcePath : null;
            switch (dlg.FilterIndex)
            {
                case 2:
                    if (guideBmp == null)
                    {
                        MessageBox.Show(this, "未检测到已打开的透明 Steam 窗口，无法导出叠加合成参考图。\n请先打开对应 Steam 窗口（商店/社区需启用透明背景）后重试。",
                            "导出叠加", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                    ImageEditorEngine.SaveOverlayPng(srcPath, dlg.FileName, _recipe, guideBmp, _bgPosition, guideOpacity, _scrims);
                    TxtCanvasHint.Text = $"已导出叠加合成参考图：{Path.GetFileName(dlg.FileName)}（{outW}×{outH}）";
                    break;

                case 3:
                    if (guideBmp == null)
                    {
                        MessageBox.Show(this, "未检测到已打开的透明 Steam 窗口，无法导出透明 Steam 界面参考层。\n请先打开对应 Steam 窗口（商店/社区需启用透明背景）后重试。",
                            "导出参考层", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                    ImageEditorEngine.SaveAlignedGuidePng(outW, outH, dlg.FileName, guideBmp, _bgPosition);
                    TxtCanvasHint.Text = $"已导出透明 Steam 界面参考层：{Path.GetFileName(dlg.FileName)}（{outW}×{outH}）";
                    break;

                default:
                    ImageEditorEngine.SaveLayeredPsd(srcPath, dlg.FileName, _recipe, guideBmp, _bgPosition, guideOpacity, _scrims);
                    var layerNames = new List<string> { "壁纸底图" };
                    if (_scrims.Count > 0 || _recipe.regions.Count > 0) layerNames.Add("局部压暗遮罩");
                    if (guideBmp != null) layerNames.Add("Steam 界面参考");
                    TxtCanvasHint.Text = guideBmp != null
                        ? $"已导出 PSD 分层文件：{Path.GetFileName(dlg.FileName)}（图层：{string.Join(" / ", layerNames)}）"
                        : $"已导出 PSD：{Path.GetFileName(dlg.FileName)}（未抓到透明 Steam 窗口，暂不含界面参考层）";
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("ImageEditor", "BtnExportOverlay_Click failed", ex);
            MessageBox.Show(this, $"导出失败：{ex.Message}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            BtnExportOverlay.IsEnabled = true;
        }
    }

    private void BtnSaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (!_isRaster) return;
        FlushPendingSliderHistory();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "另存编辑后的图片",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg|BMP 图片 (*.bmp)|*.bmp",
            FileName = $"{_pageTag}-edited.png"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            ImageEditorEngine.SaveToCustomPath(_effectiveSourcePath, dlg.FileName, _recipe);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"另存为失败：{ex.Message}", "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnSaveApply_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingSliderHistory();
        try
        {
            SavedPageScrims = _scrims.Select(s => s.Clone()).ToList();
            if (_isRaster && JsonSerializer.Serialize(_recipe) != _initialRecipeJson)
            {
                SavedFileName = ImageEditorEngine.SaveEditedImage(_effectiveSourcePath, _backgroundsDir, _pageTag, _recipe);
                ImagePixelsModified = true;
            }
            DialogResult = true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("ImageEditor", "SaveEditedImage failed", ex);
            MessageBox.Show(this, $"保存编辑结果失败：{ex.Message}", "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static MediaColor ParseMediaColor(string? hex, MediaColor fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && MediaColorConverter.ConvertFromString(hex.Trim()) is MediaColor c)
                return c;
        }
        catch { }
        return fallback;
    }
}
