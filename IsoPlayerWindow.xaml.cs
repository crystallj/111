using LibVLCSharp.Shared;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media.Animation;

namespace CrystalPlayer;

/// <summary>Embedded LibVLC playback window dedicated to Blu-ray ISO sources.</summary>
public partial class IsoPlayerWindow : Window
{
    private LibVLC? libVlc;
    private MediaPlayer? mediaPlayer;
    private Media? media;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool dragging;
    private bool isFullscreen;
    private bool stopped;
    private WindowStyle previousWindowStyle;
    private WindowState previousWindowState;
    private readonly DispatcherTimer overlayTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private bool autoHideControls;

    public IsoPlayerWindow(string title, string url)
    {
        InitializeComponent();
        TitleText.Text = title;
        VolumeSlider.Value = AppState.DefaultVolume;
        timer.Tick += (_, _) => RefreshPlaybackUi();
        VideoView.Loaded += (_, _) => StartPlayback(url);
        Closed += (_, _) => DisposePlayback();

        // 默认常显，避免 LibVLC 子窗口吞掉鼠标事件后控制栏消失。
        autoHideControls = false;
        OverlayRoot.Visibility = Visibility.Visible;
        OverlayRoot.Opacity = 1;
        overlayTimer.Tick += (_, _) =>
        {
            if (!autoHideControls || dragging) { overlayTimer.Stop(); return; }
            FadeOverlay(false);
            overlayTimer.Stop();
        };
        MouseMove += (_, _) => { if (autoHideControls) ShowOverlay(); };
        OverlayRoot.MouseEnter += (_, _) => { if (autoHideControls) ShowOverlay(); };
        Loaded += (_, _) => { OverlayRoot.Visibility = Visibility.Visible; OverlayRoot.Opacity = 1; };
    }

    private void FadeOverlay(bool visible)
    {
        if (visible)
        {
            OverlayRoot.Visibility = Visibility.Visible;
            OverlayRoot.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        }
        else
        {
            var animation = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            animation.Completed += (_, _) => OverlayRoot.Visibility = Visibility.Collapsed;
            OverlayRoot.BeginAnimation(UIElement.OpacityProperty, animation);
        }
    }

    private void ShowOverlay()
    {
        if (!autoHideControls)
        {
            OverlayRoot.Visibility = Visibility.Visible;
            OverlayRoot.Opacity = 1;
            return;
        }
        FadeOverlay(true);
        overlayTimer.Stop();
        overlayTimer.Start();
    }

    private void AutoHide_Click(object sender, RoutedEventArgs e)
    {
        autoHideControls = !autoHideControls;
        AutoHideButton.ToolTip = autoHideControls ? "控制栏将在静止 6 秒后隐藏（点击可关闭）" : "控制栏常显（点击可开启自动隐藏）";
        if (autoHideControls) ShowOverlay();
        else { overlayTimer.Stop(); OverlayRoot.Visibility = Visibility.Visible; OverlayRoot.Opacity = 1; }
    }

    private void Overlay_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) Fullscreen_Click(this, new RoutedEventArgs());
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void StartPlayback(string url)
    {
        try
        {
            // Native VLC is shipped with the application by the VideoLAN NuGet runtime package.
            Core.Initialize();
            libVlc = new LibVLC(
                "--no-video-title-show",
                "--no-osd",
                "--no-snapshot-preview",
                "--no-bluray-menu",
                "--network-caching=2500",
                "--file-caching=2500",
                "--disc-caching=2500",
                "--http-reconnect",
                "--quiet");
            mediaPlayer = new MediaPlayer(libVlc);
            VideoView.MediaPlayer = mediaPlayer;
            media = new Media(libVlc, new Uri(url));
            media.AddOption(":no-bluray-menu");
            media.AddOption(":network-caching=2500");
            media.AddOption(":file-caching=2500");
            media.AddOption(":disc-caching=2500");
            mediaPlayer.Volume = (int)VolumeSlider.Value;
            mediaPlayer.Playing += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                PlaybackStatusText.Text = "正在播放 · 内置蓝光核心";
                PlayPauseButton.Content = "⏸";
            });
            mediaPlayer.Paused += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                PlaybackStatusText.Text = "已暂停";
                PlayPauseButton.Content = "▶";
            });
            mediaPlayer.EncounteredError += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                PlaybackStatusText.Text = "蓝光 ISO 播放失败，请检查 Emby 地址或服务器是否支持 Range 请求";
                MessageBox.Show("内置蓝光播放核心无法读取该 ISO。\n\n请确认 Emby 原始 ISO 地址可访问，且服务器支持 HTTP Range/随机读取。", "Crystal Player");
            });
            PlaybackStatusText.Text = "正在打开蓝光 ISO…首次读取可能需要一些时间";
            if (!mediaPlayer.Play(media))
                throw new InvalidOperationException("LibVLC 未能启动该蓝光 ISO。");
            timer.Start();
        }
        catch (Exception ex)
        {
            PlaybackStatusText.Text = "蓝光播放核心初始化失败";
            MessageBox.Show("初始化内置蓝光播放核心失败：\n" + ex.Message + "\n\n请确认使用完整发布包，而不是只运行源码编译出的主程序。", "Crystal Player");
        }
    }

    private void RefreshPlaybackUi()
    {
        if (mediaPlayer == null || stopped) return;
        var length = mediaPlayer.Length;
        var time = mediaPlayer.Time;
        if (!dragging && length > 0)
            ProgressSlider.Value = Math.Clamp((double)time / length * 1000, 0, 1000);
        TimeText.Text = Format(time) + " / " + Format(length);
        if (mediaPlayer.IsPlaying) PlayPauseButton.Content = "⏸";
    }

    private static string Format(long milliseconds)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (mediaPlayer == null || stopped) return;
        if (mediaPlayer.IsPlaying) mediaPlayer.Pause();
        else mediaPlayer.Play();
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (mediaPlayer == null) return;
        mediaPlayer.Stop();
        stopped = true;
        timer.Stop();
        PlayPauseButton.Content = "▶";
        PlaybackStatusText.Text = "已停止";
        ProgressSlider.Value = 0;
        TimeText.Text = "00:00 / " + Format(mediaPlayer.Length);
    }

    private void ProgressSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e) => dragging = true;

    private void ProgressSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        if (mediaPlayer == null || mediaPlayer.Length <= 0) return;
        mediaPlayer.Time = (long)(mediaPlayer.Length * ProgressSlider.Value / 1000.0);
    }

    private void UpdateVolumeText()
    {
        if (VolumeText != null) VolumeText.Text = $"{(int)VolumeSlider.Value:000}%";
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateVolumeText();
        if (mediaPlayer != null) mediaPlayer.Volume = (int)e.NewValue;
    }

    // ---- 截图式控制栏功能（走原生 LibVLC 接口，不改变播放核心） ----
    private void SkipBackward_Click(object sender, RoutedEventArgs e)
    {
        if (mediaPlayer == null || stopped) return;
        mediaPlayer.Time = Math.Max(0, mediaPlayer.Time - 10000);
        ShowOverlay();
    }

    private void SkipForward_Click(object sender, RoutedEventArgs e)
    {
        if (mediaPlayer == null || stopped) return;
        mediaPlayer.Time = Math.Min(mediaPlayer.Length, mediaPlayer.Time + 10000);
        ShowOverlay();
    }

    private void Topmost_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        TopmostButton.ToolTip = Topmost ? "取消置顶 / 画中画" : "窗口置顶 / 画中画";
        ShowOverlay();
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e)
    {
        if (!isFullscreen)
        {
            previousWindowStyle = WindowStyle;
            previousWindowState = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            isFullscreen = true;
            FullscreenButton.ToolTip = "退出全屏 (F)";
        }
        else ExitFullscreen();
        ShowOverlay();
    }

    private void ExitFullscreen()
    {
        if (!isFullscreen) return;
        WindowStyle = previousWindowStyle;
        WindowState = previousWindowState;
        isFullscreen = false;
        FullscreenButton.ToolTip = "全屏 (F)";
        ShowOverlay();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && isFullscreen) { ExitFullscreen(); e.Handled = true; }
        else if (e.Key == Key.Space) { PlayPause_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.F) { Fullscreen_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Left) { SkipBackward_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Right) { SkipForward_Click(this, new RoutedEventArgs()); e.Handled = true; }
    }

    private void DisposePlayback()
    {
        timer.Stop();
        try { VideoView.MediaPlayer = null; } catch { }
        try { mediaPlayer?.Stop(); } catch { }
        mediaPlayer?.Dispose();
        media?.Dispose();
        try { VideoView.Dispose(); } catch { }
        libVlc?.Dispose();
        media = null;
        mediaPlayer = null;
        libVlc = null;
    }
}
