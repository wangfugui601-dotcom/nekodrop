// SPDX-License-Identifier: GPL-2.0-only
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NekoDrop;

/// <summary>One received-files notice shown as a Dynamic-Island style pill.</summary>
public sealed class IslandNotice
{
    public required string Main { get; init; }
    public required string Sub { get; init; }
    public string? PreviewPath { get; init; }
    public bool PreviewIsVideo { get; init; }
    public string? Id { get; init; }
    public bool Receiving { get; init; }
    public double Progress { get; init; } = 1;
    public Action? OnOpen { get; init; }
    public Action? OnCopy { get; init; }
}

/// <summary>
/// Serializes island notices: a new arrival replaces a showing notice
/// (merged, timer restarted) and queues behind an open preview.
/// </summary>
public static class ReceivedIsland
{
    static IslandWindow? _current;
    static readonly Queue<IslandNotice> Pending = new();

    public static void Show(IslandNotice notice)
    {
        if (_current is { IsPreviewOpen: true })
        {
            Pending.Enqueue(notice);
            return;
        }
        if (_current is not null)
        {
            _current.Replace(notice);
            return;
        }
        _current = new IslandWindow(notice);
        _current.Closed += (_, _) =>
        {
            _current = null;
            if (Pending.Count > 0) Show(Pending.Dequeue());
        };
        _current.Show();
        // Re-assert topmost after Show so the island sits above other
        // topmost bars (e.g. a Mac-style menu bar), without activating.
        _current.Topmost = false;
        _current.Topmost = true;
        App.EngineLog($"island: shown at {_current.Left:0},{_current.Top:0} " +
                      $"{_current.Width:0}x{_current.Height:0} receiving={notice.Receiving}");
    }

    /// <summary>Receiving progress: island appears at transfer start and
    /// updates in place until the done notice replaces it.</summary>
    public static void ShowProgress(string id, string main, string sub, double progress)
    {
        var notice = new IslandNotice { Id = id, Main = main, Sub = sub, Receiving = true, Progress = progress };
        if (_current is { IsPreviewOpen: true }) return;
        if (_current is not null) { _current.SetProgress(notice); return; }
        Show(notice);
    }

    public static void HideProgress(string id)
    {
        if (_current is { IsReceiving: true } && _current.NoticeId == id) _current.DismissIsland();
    }

    /// <summary>Settings slider preview: show/move the island live at the given top offset.</summary>
    public static void Preview(double topOffset)
    {
        if (_current is not null)
        {
            _current.SetTopOffset(topOffset);
            _current.KeepAliveBriefly();
            return;
        }
        Show(new IslandNotice
        {
            Main = "灵动岛预览",
            Sub = "拖动滑杆调整位置",
        });
        _current?.SetTopOffset(topOffset);
        _current?.KeepAliveBriefly();
    }
}

/// <summary>
/// Top-center black island: pill -&gt; expanded notice with flowing glow,
/// click morphs it into a partial-screen preview (landscape stays
/// landscape, portrait stays portrait), click outside / Esc shrinks away.
/// </summary>
public partial class IslandWindow : Window
{
    const double PillW = 118, PillH = 34, NoticeW = 300, NoticeH = 64;

    IslandNotice _notice;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(3400) };
    Rect _work;
    double _scale = 1;
    double _topOffset = 47;
    bool _previewOpen, _closing, _hover, _receiving;
    public bool IsReceiving => _receiving;
    public string? NoticeId => _notice.Id;

    public bool IsPreviewOpen => _previewOpen;

    public IslandWindow(IslandNotice notice)
    {
        _notice = notice;
        _receiving = notice.Receiving;
        InitializeComponent();
        // Independent top-level window: never owned by the main window,
        // so hiding/minimizing/traying Drop cannot hide the island.
        Owner = null;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // Position BEFORE Show: sizing/moving only in Loaded left the
        // first frames at the system default spot (and, with a hidden
        // main window, could leave it effectively invisible).
        _work = ActiveWorkArea();
        // Adapt to desktop width: expanded island ~1/6 of screen width
        // (2560 -> ~427px, scale ~1.42) instead of a fixed small 300px.
        _scale = Math.Clamp(_work.Width / 6.0 / NoticeW, 1.0, 1.55);
        Island.LayoutTransform = new ScaleTransform(_scale, _scale);
        Width = (NoticeW + 60) * _scale;
        Height = (NoticeH + 48) * _scale;
        Left = _work.Left + (_work.Width - Width) / 2;
        try { _topOffset = App.Instance.Settings.IslandTopOffset; } catch (Exception) { }
        ApplyTop();
        _timer.Tick += (_, _) => { if (!_hover && !_previewOpen) Dismiss(); };
        Loaded += (_, _) => Present();
    }

    void Present()
    {
        ApplyNotice();
        StartGlow();
        // Pill (glow dot + short label) springs open into the notice;
        // the short label fades out as the full text fades in.
        AnimateIsland(NoticeW, NoticeH, 26, 560);
        Fade(PillContent, 0, 180, 140);
        Fade(NoticeContent, 1, 260, 340);
        if (_receiving) SetGlowWidth(_notice.Progress);
        else { AnimateGlowBar(); _timer.Start(); }
    }

    // Island visual top = work top + configured offset (default 47:
    // below a ~32px menu bar plus ~15px gap). The island's own 12px
    // margin (scaled) sits inside the window.
    void ApplyTop() => Top = _work.Top + _topOffset - 12 * _scale;

    public void SetTopOffset(double offset)
    {
        _topOffset = Math.Clamp(offset, 0, 400);
        if (IsLoaded && !_previewOpen) ApplyTop();
    }

    public void KeepAliveBriefly()
    {
        if (_previewOpen || _closing || _receiving) return;
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(1800);
        _timer.Start();
    }

    public void SetProgress(IslandNotice notice)
    {
        _notice = notice;
        _receiving = true;
        _timer.Stop();
        ApplyNotice();
        SetGlowWidth(notice.Progress);
    }

    void SetGlowWidth(double progress) =>
        GlowBar.BeginAnimation(WidthProperty,
            new DoubleAnimation(238 * Math.Clamp(progress, 0, 1), TimeSpan.FromMilliseconds(160))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

    public void DismissIsland() => Dismiss();

    public void Replace(IslandNotice notice)
    {
        _notice = notice;
        _receiving = false;
        ApplyNotice();
        AnimateGlowBar();
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(3400);
        _timer.Start();
    }

    // Sender names can carry glyphs Windows fonts lack (e.g. the Apple
    // private-use logo), which render as tofu boxes. Strip private-use,
    // surrogate-pair (emoji) and control characters for display.
    static string Clean(string s) => new(s.Where(c =>
        !char.IsSurrogate(c) && !char.IsControl(c) &&
        !(c >= '\uE000' && c <= '\uF8FF')).ToArray()).Trim(' ', '·');

    void ApplyNotice()
    {
        MainText.Text = Clean(_notice.Main);
        SubText.Text = Clean(_notice.Sub);
        PreviewName.Text = Clean(_notice.Main);
        PillText.Text = _receiving ? "接收中" : "已接收";
        CopyButton.Visibility = _notice.OnCopy is null ? Visibility.Collapsed : Visibility.Visible;
    }

    static Rect ActiveWorkArea()
    {
        try
        {
            var cursor = System.Windows.Forms.Cursor.Position;
            var screen = System.Windows.Forms.Screen.FromPoint(cursor);
            // Full bounds, not WorkingArea: the island offset is measured
            // from the physical screen top (below the menu bar), and a
            // reserved work-area top would double-count that bar.
            var area = screen.Bounds;
            var dpi = VisualTreeHelper.GetDpi(Application.Current.MainWindow ?? new Window());
            return new Rect(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY,
                            area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
        }
        catch (Exception)
        {
            return SystemParameters.WorkArea;
        }
    }

    void StartGlow()
    {
        var brush = (LinearGradientBrush)FindResource("GlowBrush");
        var shift = (TranslateTransform)brush.RelativeTransform;
        shift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, -1, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    void AnimateGlowBar()
    {
        GlowBar.Width = 0;
        GlowBar.BeginAnimation(WidthProperty,
            new DoubleAnimation(0, 238, TimeSpan.FromMilliseconds(1500))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    void AnimateIsland(double w, double h, double radius, int ms, double? fromW = null, double? fromH = null)
    {
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.32 };
        var dur = TimeSpan.FromMilliseconds(ms);
        Island.BeginAnimation(WidthProperty,
            new DoubleAnimation(fromW ?? Island.Width, w, dur) { EasingFunction = ease });
        Island.BeginAnimation(HeightProperty,
            new DoubleAnimation(fromH ?? Island.Height, h, dur) { EasingFunction = ease });
        Island.CornerRadius = new CornerRadius(radius);
    }

    static void Fade(UIElement el, double to, int ms, int delayMs = 0) =>
        el.BeginAnimation(OpacityProperty,
            new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            { BeginTime = TimeSpan.FromMilliseconds(delayMs) });

    void Island_MouseEnter(object sender, MouseEventArgs e) => _hover = true;

    void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        _hover = false;
        if (!_previewOpen && !_closing && !_receiving) { _timer.Stop(); _timer.Start(); }
    }

    void Island_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_closing || _previewOpen || _receiving) return;
        if (_notice.PreviewPath is { } path && File.Exists(path))
            _ = OpenPreviewAsync(path);
        else
        {
            _notice.OnOpen?.Invoke();
            Dismiss();
        }
    }

    async Task OpenPreviewAsync(string path)
    {
        _previewOpen = true;
        _timer.Stop();

        double aspect = _notice.PreviewIsVideo ? 16.0 / 9 : 4.0 / 3;
        if (!_notice.PreviewIsVideo)
        {
            var bmp = await Task.Run(() => LoadBitmap(path));
            if (bmp is null)
            {
                _previewOpen = false;
                _notice.OnOpen?.Invoke();
                Dismiss();
                return;
            }
            PreviewImage.Source = bmp;
            PreviewImage.Visibility = Visibility.Visible;
            PreviewVideo.Visibility = Visibility.Collapsed;
            aspect = (double)bmp.PixelWidth / Math.Max(1, bmp.PixelHeight);
        }
        else
        {
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewVideo.Visibility = Visibility.Visible;
            PreviewVideo.Source = new Uri(path);
            PreviewVideo.Play();
        }

        var (pw, ph) = FitPreview(aspect);
        MorphToPreview(pw, ph);
    }

    static BitmapImage? LoadBitmap(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 1100;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception) { return null; }
    }

    (double W, double H) FitPreview(double aspect)
    {
        var maxW = _work.Width * 0.52;
        var maxH = _work.Height * 0.56;
        var w = maxW;
        var h = w / aspect;
        if (h > maxH) { h = maxH; w = h * aspect; }
        return (Math.Max(w, 380), Math.Max(h, 260));
    }

    void MorphToPreview(double pw, double ph)
    {
        // Grow the window to the work area so clicks outside dismiss,
        // keeping the island at the same screen spot, then morph it
        // from the island itself into the preview card.
        Left = _work.Left;
        Top = _work.Top;
        Width = _work.Width;
        Height = _work.Height;
        Root.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

        Fade(NoticeContent, 0, 160);
        PreviewContent.Width = pw;
        PreviewContent.Height = ph;
        PreviewContent.Visibility = Visibility.Visible;
        Fade(PreviewContent, 1, 320, 380);
        // Preview size is already screen-proportional; drop the notice
        // scale and start the morph from the scaled visual size.
        var fromW = NoticeW * _scale;
        var fromH = NoticeH * _scale;
        Island.LayoutTransform = Transform.Identity;
        AnimateIsland(pw, ph, 28, 640, fromW, fromH);
        var targetY = Math.Max(0, (_work.Height - ph) / 3 - 20);
        IslandShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(640))
            { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 } });
        Activate();
        Focus();
    }

    void PreviewVideo_MediaOpened(object sender, RoutedEventArgs e)
    {
        try
        {
            PreviewVideo.Pause();
            if (PreviewVideo.NaturalVideoWidth > 0 && PreviewVideo.NaturalVideoHeight > 0)
            {
                var (pw, ph) = FitPreview((double)PreviewVideo.NaturalVideoWidth / PreviewVideo.NaturalVideoHeight);
                MorphToPreview(pw, ph);
            }
        }
        catch (Exception) { }
    }

    void PreviewVideo_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        // No codec for this file: fall back to opening the folder.
        _notice.OnOpen?.Invoke();
        Dismiss();
    }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _notice.OnCopy?.Invoke();
    }

    void Folder_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _notice.OnOpen?.Invoke();
        Dismiss();
    }

    void Root_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_previewOpen) Dismiss();
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Dismiss();
    }

    void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        try { PreviewVideo.Stop(); } catch (Exception) { }
        Fade(PreviewContent, 0, 170);
        Fade(NoticeContent, 0, 170);
        Fade(PillContent, 1, 220, 320);
        var shrink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        shrink.Tick += (_, _) => { shrink.Stop(); AnimateIsland(PillW, PillH, 17, 400); };
        shrink.Start();
        IslandShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(420))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        var close = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(620) };
        close.Tick += (_, _) => { close.Stop(); Close(); };
        close.Start();
    }
}
