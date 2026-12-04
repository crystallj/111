using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace CrystalPlayer;

public sealed class EmbyUser
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? AccessToken { get; set; }
}

public sealed class EmbyItems
{
    public List<EmbyItem> Items { get; set; } = new();
    public int TotalRecordCount { get; set; }
}

public sealed class EmbyNamedItem
{
    public string? Name { get; set; }
    public string? Id { get; set; }
}

public sealed class EmbyPerson
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Role { get; set; }
    public string? PrimaryImageTag { get; set; }
}

public sealed class EmbyMediaSource
{
    public string? Id { get; set; }
    public string? Container { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public long? Bitrate { get; set; }
    public string? VideoRange { get; set; }
    public string? VideoRangeType { get; set; }
    public int? AudioChannels { get; set; }
    public long? Size { get; set; }
}

public sealed class EmbyUserData
{
    public bool Played { get; set; }
    public long PlaybackPositionTicks { get; set; }
    public DateTime? LastPlayedDate { get; set; }
    public double? PlayedPercentage { get; set; }
}

public sealed class EmbyItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Type { get; set; }
    public string? Overview { get; set; }
    public string? Tagline { get; set; }
    public string? ImageTagsPrimary { get; set; }
    public List<string>? BackdropImageTags { get; set; }
    // 影片自身没有 backdrop 时，Emby 允许使用所属媒体库/季/剧集的背景图。
    public string? ParentBackdropItemId { get; set; }
    public List<string>? ParentBackdropImageTags { get; set; }
    public int? ProductionYear { get; set; }
    public int? IndexNumber { get; set; }
    public int? ParentIndexNumber { get; set; }
    public double? CommunityRating { get; set; }
    public double? CriticRating { get; set; }
    public string? OfficialRating { get; set; }
    public DateTime? DateCreated { get; set; }
    public long? RunTimeTicks { get; set; }
    public List<string>? Genres { get; set; }
    public List<EmbyNamedItem>? Studios { get; set; }
    public List<EmbyPerson>? People { get; set; }
    public List<EmbyMediaSource>? MediaSources { get; set; }
    public EmbyUserData? UserData { get; set; }
}

public sealed class SavedServer
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Username { get; set; } = "";
    // DPAPI-protected value. Never store a plaintext token here.
    public string Token { get; set; } = "";
    public string UserId { get; set; } = "";
    public override string ToString() => Name;
}

public sealed class AppSettings
{
    public List<SavedServer> Servers { get; set; } = new();
    public string? LastServerUrl { get; set; }
    public string? LastLibraryId { get; set; }
    public bool RestoreLastServer { get; set; } = true;
    public int DefaultVolume { get; set; } = 80;
    public int PosterBatchSize { get; set; } = 60;
    // TMDB v3 API Key，为空时不启用网络补全。
    public string TmdbApiKey { get; set; } = "";
}

/// <summary>跨窗口共享的用户偏好（由 AppSettings 在启动时填充）。</summary>
public static class AppState
{
    public static int DefaultVolume { get; set; } = 80;
    public static int PosterBatchSize { get; set; } = 60;
    public static string TmdbApiKey { get; set; } = "";
    public static bool RestoreLastServer { get; set; } = true;
}

public sealed record PlaybackTarget(string Url, bool IsBluRayIso);

/// <summary>首页按媒体库频道聚合后的一行分类展示。</summary>
public sealed class HomeSection
{
    public string ChannelId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public ObservableCollection<CardItem> Items { get; } = new();
}

/// <summary>海报墙与详情页共用的展示模型。仅保存 UI 状态，不承载网络逻辑。</summary>
public sealed class CardItem : INotifyPropertyChanged
{
    private BitmapImage? poster;
    private BitmapImage? backdrop;

    public string Name { get; set; } = "";
    public string Meta { get; set; } = "";
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string DisplayType => Type == "Series" ? "剧集" : Type == "Movie" ? "电影" : Type;
    public int? ProductionYear { get; set; }
    public double? CommunityRating { get; set; }
    public DateTime? DateCreated { get; set; }
    public long? RunTimeTicks { get; set; }
    public string? Overview { get; set; }
    public bool Played { get; set; }
    public double PlayedPercentage { get; set; }
    public string Genres { get; set; } = "";
    public string MediaInfo { get; set; } = "";
    public bool LoadFailed { get; set; }
    // 首页分类卡片尺寸，按可用宽度动态计算，条目少时拉伸铺满右侧。
    public double CardWidth { get; set; } = 168;
    public double CardHeight { get; set; } = 252;
    public double PosterHeight { get; set; } = 200;
    private bool isHeroSelected;
    public bool IsHeroSelected
    {
        get => isHeroSelected;
        set
        {
            if (isHeroSelected == value) return;
            isHeroSelected = value;
            OnPropertyChanged();
        }
    }
    public bool HasPoster => poster != null;
    public string RatingText => CommunityRating.HasValue ? CommunityRating.Value.ToString("0.0") : "";
    public string DurationText
    {
        get
        {
            if (!RunTimeTicks.HasValue || RunTimeTicks.Value <= 0) return "";
            var minutes = (int)Math.Round(RunTimeTicks.Value / 600000000d);
            return minutes >= 60 ? $"{minutes / 60} 小时 {minutes % 60} 分" : $"{minutes} 分钟";
        }
    }

    public BitmapImage? Poster
    {
        get => poster;
        set
        {
            if (ReferenceEquals(poster, value)) return;
            poster = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasPoster));
        }
    }

    /// <summary>横幅右侧速览使用的横向缩略图；缺失时由绑定回退到海报。</summary>
    public BitmapImage? Backdrop
    {
        get => backdrop;
        set
        {
            if (ReferenceEquals(backdrop, value)) return;
            backdrop = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>首页横幅演职员头像项。头像异步加载，失败时显示姓名首字。</summary>
public sealed class PersonItem : INotifyPropertyChanged
{
    private BitmapImage? avatar;
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string Id { get; set; } = "";
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[0].ToString();
    public string DisplayRole
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Role)) return "演员";
            if (Role.Contains("Director", StringComparison.OrdinalIgnoreCase) || Role.Contains("导演")) return "导演";
            return "演员";
        }
    }

    public BitmapImage? Avatar
    {
        get => avatar;
        set
        {
            if (ReferenceEquals(avatar, value)) return;
            avatar = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Avatar)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasAvatar)));
        }
    }
    public bool HasAvatar => avatar != null;

    public event PropertyChangedEventHandler? PropertyChanged;
}
