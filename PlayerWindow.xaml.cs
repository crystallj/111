using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;

namespace CrystalPlayer;

public partial class PlayerWindow : Window
{
    private readonly string mediaUrl;
    private readonly DispatcherTimer timer = new();
    private MpvVideoHost? videoHost;
    private Process? mpv;
    private NamedPipeClientStream? ipc;
    private StreamReader? ipcReader;
    private StreamWriter? ipcWriter;
    private readonly SemaphoreSlim ipcLock = new(1, 1);
    private long requestId;
    private bool dragging;
    private bool isFullscreen;
    private bool closing;
    private bool cachedPaused;
    private bool pollInProgress;
    private double duration;
    private WindowStyle previousWindowStyle;
    private WindowState previousWindowState;
    private readonly DispatcherTimer overlayTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private bool autoHideControls;

    public PlayerWindow(string title, string url)
    {
        InitializeComponent();
        TitleText.Text = title;
        mediaUrl = url;
        VolumeSlider.Value = AppState.DefaultVolume;
        Loaded += async (_, _) => await StartMpvAsync();
        timer.Interval = TimeSpan.FromMilliseconds(350);
        timer.Tick += async (_, _) => await UpdatePlaybackUiAsync();

        // Thumb dragging is more reliable than relying on the slider's track mouse events alone.
        ProgressSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true), true);
        ProgressSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(async (_, _) => await CommitSeekAsync()), true);

        // 控制栏默认常显（避免 HwndHost 吞掉鼠标事件后找不到按钮）。
        // 仅在播放中且用户主动开启自动隐藏时，才在静止后淡出；鼠标进入控制栏立即显示。
        autoHideControls = false;
        OverlayRoot.Visibility = Visibility.Visible;
        OverlayRoot.Opacity = 1;
        overlayTimer.Tick += (_, _) =>
        {
            if (!autoHideControls || dragging || cachedPaused) { overlayTimer.Stop(); return; }
            FadeOverlay(false);
            overlayTimer.Stop();
        };
        MouseMove += (_, _) =>
        {
            OverlayRoot.Cursor = Cursors.Arrow;
            if (autoHideControls) ShowOverlay();
        };
        OverlayRoot.MouseEnter += (_, _) => { if (autoHideControls) ShowOverlay(); };
        Loaded += (_, _) =>
        {
            OverlayRoot.Visibility = Visibility.Visible;
            OverlayRoot.Opacity = 1;
        };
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

    private async Task StartMpvAsync()
    {
        try
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "mpv", "mpv.exe");
            if (!File.Exists(exe))
                throw new FileNotFoundException("没有找到 mpv 播放核心。请使用完整发布包，确认程序目录中存在 mpv\\mpv.exe。", exe);

            videoHost = new MpvVideoHost();
            VideoHostBorder.Child = videoHost;
            videoHost.Measure(new Size(VideoHostBorder.ActualWidth, VideoHostBorder.ActualHeight));
            videoHost.Arrange(new Rect(0, 0, VideoHostBorder.ActualWidth, VideoHostBorder.ActualHeight));
            await Dispatcher.InvokeAsync(() => VideoHostBorder.UpdateLayout(), DispatcherPriority.Loaded);
            var hwnd = videoHost.VideoHwnd;
            if (hwnd == IntPtr.Zero) throw new InvalidOperationException("视频窗口尚未创建。");

            var pipeName = "crystal-mpv-" + Guid.NewGuid().ToString("N");
            ipc = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!
            };
            string[] args =
            {
                "--no-config", "--no-terminal", "--force-window=yes", "--keep-open=yes", "--idle=no",
                "--vo=gpu-next", "--gpu-api=d3d11", "--hwdec=auto-safe",
                "--d3d11-output-format=auto", "--d3d11-output-csp=auto",
                // mpv's built-in mouse bindings include left-click pause/resume in the video surface.
                "--input-default-bindings=yes", "--osc=no", "--osd-level=0",
                "--cache=yes", "--cache-secs=15", "--network-timeout=30",
                "--wid=" + hwnd.ToInt64(), "--input-ipc-server=\\\\.\\pipe\\" + pipeName,
                mediaUrl
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            mpv = Process.Start(psi) ?? throw new InvalidOperationException("mpv 进程启动失败。");

            // IPC is for controls only. If it is unavailable, never kill a video that is already playing.
            try
            {
                await ipc.ConnectAsync(12000);
            ipcReader = new StreamReader(ipc, new UTF8Encoding(false), false, 4096, true);
            ipcWriter = new StreamWriter(ipc, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            await SetPropertyAsync("volume", VolumeSlider.Value);
            UpdateVolumeText();
            PlaybackStatusText.Text = "正在播放 · mpv gpu-next";
            }
            catch (Exception ex)
            {
                PlaybackStatusText.Text = "视频已启动；控制通道连接失败：" + ex.Message;
                CloseIpcOnly();
            }

            timer.Start();
        }
        catch (Exception ex)
        {
            PlaybackStatusText.Text = "播放器启动失败";
            MessageBox.Show("启动 mpv 播放器失败：\n" + ex.Message, "Crystal Player");
            await StopMpvAsync();
        }
    }

    private async Task<JsonElement?> SendCommandAsync(params object[] command)
    {
        if (ipcReader == null || ipcWriter == null || ipc == null || !ipc.IsConnected || closing) return null;
        await ipcLock.WaitAsync();
        try
        {
            var id = Interlocked.Increment(ref requestId);
            var request = JsonSerializer.Serialize(new { command, request_id = id });
            await ipcWriter.WriteLineAsync(request);

            // Ignore unsolicited mpv event messages and only accept this command's response.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (true)
            {
                var line = await ipcReader.ReadLineAsync(timeout.Token);
                if (string.IsNullOrWhiteSpace(line)) return null;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("request_id", out var responseId) || responseId.GetInt64() != id)
                    continue;
                if (root.TryGetProperty("error", out var error) && error.GetString() != "success")
                    return null;
                return root.TryGetProperty("data", out var data) ? data.Clone() : null;
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            ipcLock.Release();
        }
    }

    private async Task SetPropertyAsync(string name, object value) => await SendCommandAsync("set_property", name, value);

    private async Task<double> GetNumberAsync(string name)
    {
        var value = await SendCommandAsync("get_property", name);
        return value.HasValue && value.Value.ValueKind == JsonValueKind.Number ? value.Value.GetDouble() : 0;
    }

    private async Task<bool?> GetBoolAsync(string name)
    {
        var value = await SendCommandAsync("get_property", name);
        return value.HasValue && value.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.Value.GetBoolean() : null;
    }

    private async Task UpdatePlaybackUiAsync()
    {
        if (closing || mpv == null || mpv.HasExited || pollInProgress || ipc?.IsConnected != true) return;
        pollInProgress = true;
        try
        {
            var time = await GetNumberAsync("time-pos");
            duration = await GetNumberAsync("duration");
            var paused = await GetBoolAsync("pause");
            if (paused.HasValue) cachedPaused = paused.Value;
            PlayPauseButton.Content = cachedPaused ? "▶" : "⏸";
            PlaybackStatusText.Text = cachedPaused ? "已暂停" : "正在播放 · mpv gpu-next";
            if (!dragging && duration > 0)
                ProgressSlider.Value = Math.Clamp(time / duration * 1000, 0, 1000);
            TimeText.Text = Format(time) + " / " + Format(duration);
        }
        finally { pollInProgress = false; }
    }

    private static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private async Task TogglePauseAsync()
    {
        var current = await GetBoolAsync("pause");
        var next = !(current ?? cachedPaused);
        await SetPropertyAsync("pause", next);
        cachedPaused = next;
        PlayPauseButton.Content = cachedPaused ? "▶" : "⏸";
        PlaybackStatusText.Text = cachedPaused ? "已暂停" : "正在播放 · mpv gpu-next";
    }

    private async void PlayPause_Click(object sender, RoutedEventArgs e) => await TogglePauseAsync();

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        await SendCommandAsync("stop");
        await SetPropertyAsync("pause", true);
        cachedPaused = true;
        PlayPauseButton.Content = "▶";
        ProgressSlider.Value = 0;
        TimeText.Text = "00:00 / " + Format(duration);
    }

    private void ProgressSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e) => dragging = true;

    private async void ProgressSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e) => await CommitSeekAsync();

    private async Task CommitSeekAsync()
    {
        if (!dragging) return;
        var target = duration * ProgressSlider.Value / 1000.0;
        dragging = false;
        if (duration > 0)
        {
            await SendCommandAsync("seek", target, "absolute+exact");
            TimeText.Text = Format(target) + " / " + Format(duration);
        }
    }

    private void UpdateVolumeText()
    {
        if (VolumeText != null) VolumeText.Text = $"{(int)VolumeSlider.Value:000}%";
    }

    private async void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateVolumeText();
        if (ipc?.IsConnected == true && !closing) await SetPropertyAsync("volume", (int)e.NewValue);
    }

    // ---- 截图式控制栏功能（全部走 mpv 现有 IPC，不改变播放核心） ----
    private async void SkipBackward_Click(object sender, RoutedEventArgs e)
    {
        if (duration > 0) await SendCommandAsync("seek", -10, "relative+exact");
        ShowOverlay();
    }

    private async void SkipForward_Click(object sender, RoutedEventArgs e)
    {
        if (duration > 0) await SendCommandAsync("seek", 10, "relative+exact");
        ShowOverlay();
    }

    private readonly double[] speeds = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };
    private int speedIndex = 2;
    private async void Speed_Click(object sender, RoutedEventArgs e)
    {
        speedIndex = (speedIndex + 1) % speeds.Length;
        var value = speeds[speedIndex];
        SpeedButton.Content = value.ToString("0.0#") + "x";
        await SetPropertyAsync("speed", value);
        ShowOverlay();
    }

    private bool subtitlesVisible = true;
    private async void Subtitle_Click(object sender, RoutedEventArgs e)
    {
        subtitlesVisible = !subtitlesVisible;
        await SetPropertyAsync("sub-visibility", subtitlesVisible);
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

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && isFullscreen) { ExitFullscreen(); e.Handled = true; }
        else if (e.Key == Key.Space) { await TogglePauseAsync(); e.Handled = true; }
        else if (e.Key == Key.F) { Fullscreen_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Left) { SkipBackward_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Right) { SkipForward_Click(this, new RoutedEventArgs()); e.Handled = true; }
    }

    private void CloseIpcOnly()
    {
        try { ipcWriter?.Dispose(); } catch { }
        try { ipcReader?.Dispose(); } catch { }
        try { ipc?.Dispose(); } catch { }
        ipcWriter = null;
        ipcReader = null;
        ipc = null;
    }

    private async Task StopMpvAsync()
    {
        timer.Stop();
        try { await SendCommandAsync("quit"); } catch { }
        closing = true;
        try
        {
            if (mpv is { HasExited: false } && !mpv.WaitForExit(2000)) mpv.Kill(true);
        }
        catch { }
        CloseIpcOnly();
        try { mpv?.Dispose(); } catch { }
        mpv = null;
        VideoHostBorder.Child = null;
        videoHost = null;
    }

    protected override async void OnClosed(EventArgs e)
    {
        await StopMpvAsync();
        ipcLock.Dispose();
        base.OnClosed(e);
    }
}
