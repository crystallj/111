using System.Windows;

namespace CrystalPlayer;

/// <summary>
/// 统一的播放入口。只负责根据 Emby 返回的目标打开对应窗口，
/// 不改动 mpv / LibVLC 的底层播放实现。
/// </summary>
public static class PlaybackLauncher
{
    public static async Task PlayAsync(EmbyClient client, string itemId, string itemName)
    {
        var target = await client.GetPlaybackTargetAsync(itemId);
        if (target.IsBluRayIso)
            new IsoPlayerWindow(itemName, target.Url).Show();
        else
            new PlayerWindow(itemName, target.Url).Show();
    }

    public static void ShowError(Exception ex) =>
        MessageBox.Show("获取影片播放地址失败：\n" + ex.Message, "Crystal Player");

    /// <summary>仅展示 Emby 实际返回的媒体信息，不推断、不伪造。</summary>
    public static string BuildMediaInfo(List<EmbyMediaSource>? sources)
    {
        var source = sources?.FirstOrDefault();
        if (source == null) return "";
        var parts = new List<string>();
        if (source.Width.HasValue && source.Height.HasValue)
            parts.Add(source.Width >= 3840 ? "4K" : source.Width >= 1920 ? "1080p" : $"{source.Width}×{source.Height}");
        if (!string.IsNullOrWhiteSpace(source.VideoRangeType)) parts.Add(source.VideoRangeType);
        else if (!string.IsNullOrWhiteSpace(source.VideoRange)) parts.Add(source.VideoRange);
        if (!string.IsNullOrWhiteSpace(source.VideoCodec)) parts.Add(source.VideoCodec);
        if (!string.IsNullOrWhiteSpace(source.AudioCodec)) parts.Add(source.AudioCodec);
        if (source.AudioChannels.HasValue) parts.Add($"{source.AudioChannels.Value} 声道");
        return string.Join(" · ", parts);
    }
}
