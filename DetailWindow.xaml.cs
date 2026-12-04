using System.ComponentModel;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace CrystalPlayer;

public sealed class EpisodeViewModel : INotifyPropertyChanged
{
    private BitmapImage? thumbnail;

    public EmbyItem Item { get; }
    public EpisodeViewModel(EmbyItem item) => Item = item;

    public string IndexText => Item.IndexNumber.HasValue ? $"E{Item.IndexNumber.Value:00}" : "EP";
    public string Title => string.IsNullOrWhiteSpace(Item.Name) ? IndexText : Item.Name;
    public bool Played => Item.UserData?.Played ?? false;
    public double ProgressWidth => 160 * Math.Clamp((Item.UserData?.PlayedPercentage ?? 0) / 100d, 0, 1);
    public string DurationText
    {
        get
        {
            if (!Item.RunTimeTicks.HasValue || Item.RunTimeTicks.Value <= 0) return "";
            var minutes = (int)Math.Round(Item.RunTimeTicks.Value / 600000000d);
            return $"{minutes} 分钟";
        }
    }

    public BitmapImage? Thumbnail
    {
        get => thumbnail;
        set
        {
            if (ReferenceEquals(thumbnail, value)) return;
            thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>沉浸式详情页：只展示 Emby 实际返回的字段，剧集与季度沿用原有播放入口。</summary>
public partial class DetailWindow : Window
{
    private readonly EmbyClient client;
    private readonly CardItem card;
    private EmbyItem? detail;
    private List<EmbyItem> seasons = new();
    private List<EpisodeViewModel> episodes = new();
    private readonly List<PersonItem> people = new();
    private readonly ObservableCollection<CardItem> similarItems = new();
    private int currentEpisodeIndex = -1;

    public DetailWindow(EmbyClient client, CardItem card)
    {
        InitializeComponent();
        this.client = client;
        this.card = card;
        TitleText.Text = card.Name;
        MetaText.Text = card.Meta;
        RatingText.Text = card.CommunityRating.HasValue ? $"★ {card.CommunityRating.Value:0.0}" : "";
        DurationText.Text = card.DurationText;
        OverviewText.Text = string.IsNullOrWhiteSpace(card.Overview) ? "Emby 未提供剧情简介。" : card.Overview!;
        GenreText.Text = card.Genres;
        MediaInfoText.Text = card.MediaInfo;
        PosterImage.Source = card.Poster;
        HeroImage.Source = card.Poster; // 无横幅时回退为竖版海报，不留空白
        DetailPeopleStrip.ItemsSource = people;
        SimilarStrip.ItemsSource = similarItems;
        // 播放按钮立即可用：即使详情请求失败，也可直接用卡片里的真实 itemId 播放。
        PlayButton.IsEnabled = !string.IsNullOrWhiteSpace(card.Id);
        Loaded += async (_, _) => await LoadDetailAsync();
    }

    private static BitmapImage ToBitmap(byte[] bytes, int decodeWidth)
    {
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = decodeWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private async Task LoadDetailAsync()
    {
        // 详情字段逐个独立容错：某一项请求失败不影响其他内容和播放入口。
        try
        {
            detail = await client.GetItemDetailAsync(card.Id);
            TitleText.Text = string.IsNullOrWhiteSpace(detail.Name) ? card.Name : detail.Name;
            TaglineText.Text = detail.Tagline ?? "";
            var meta = new List<string>();
            if (detail.ProductionYear.HasValue) meta.Add(detail.ProductionYear.Value.ToString());
            if (detail.CommunityRating.HasValue) meta.Add($"★ {detail.CommunityRating.Value:0.0}");
            if (detail.RunTimeTicks.HasValue && detail.RunTimeTicks.Value > 0)
                meta.Add($"{Math.Round(detail.RunTimeTicks.Value / 600000000d)} 分钟");
            if (!string.IsNullOrWhiteSpace(detail.OfficialRating)) meta.Add(detail.OfficialRating!);
            MetaText.Text = string.Join("   ·   ", meta);
            RatingText.Text = detail.CommunityRating.HasValue ? $"★ {detail.CommunityRating.Value:0.0}" : card.RatingText;
            DurationText.Text = detail.RunTimeTicks.HasValue
                ? $"{Math.Round(detail.RunTimeTicks.Value / 600000000d)} 分钟" : card.DurationText;
            if (!string.IsNullOrWhiteSpace(detail.Overview)) OverviewText.Text = detail.Overview!;
            GenreText.Text = detail.Genres == null ? card.Genres : string.Join(" / ", detail.Genres.Take(4));
            var mediaInfo = PlaybackLauncher.BuildMediaInfo(detail.MediaSources);
            if (!string.IsNullOrWhiteSpace(mediaInfo)) MediaInfoText.Text = mediaInfo;

            bool IsDirector(EmbyPerson p) =>
                p.Role?.Contains("Director", StringComparison.OrdinalIgnoreCase) == true ||
                p.Role?.Contains("导演", StringComparison.Ordinal) == true;
            var allPeople = detail.People ?? new List<EmbyPerson>();
            DirectorText.Text = string.Join("、", allPeople.Where(IsDirector).Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n)));
            CastText.Text = string.Join("、", allPeople.Where(p => !IsDirector(p)).Take(12)
                .Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n)));

            people.Clear();
            foreach (var p in allPeople.Where(p => !string.IsNullOrWhiteSpace(p.Name)).Take(14))
                people.Add(new PersonItem { Id = p.Id ?? "", Name = p.Name!, Role = p.Role ?? "" });
            DetailPeoplePanel.Visibility = people.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _ = LoadPeopleAvatarsAsync();

            if (string.Equals(detail.Type, "Series", StringComparison.OrdinalIgnoreCase))
            {
                SeriesPanel.Visibility = Visibility.Visible;
                try { await LoadSeasonsAsync(); }
                catch (Exception ex) { EpisodeEmptyText.Text = "读取剧集失败：" + ex.Message; EpisodeEmptyText.Visibility = Visibility.Visible; }
            }
        }
        catch (Exception ex)
        {
            // 不遮挡画面：详情失败时保留卡片已有信息，仍可直接播放。
            System.Diagnostics.Debug.WriteLine("Detail load failed: " + ex.Message);
            if (string.IsNullOrWhiteSpace(OverviewText.Text)) OverviewText.Text = "Emby 未返回剧情简介。";
        }

        // 横幅、海报、相似影片独立加载，互不阻塞。
        _ = LoadArtworkAsync();
        _ = LoadSimilarAsync();
    }

    private async Task LoadArtworkAsync()
    {
        try
        {
            var backdrop = await client.GetBackdropImageBytes(card.Id);
            if (backdrop != null) await Dispatcher.InvokeAsync(() => HeroImage.Source = ToBitmap(backdrop, 1280));
            // 没有横幅时保持已设置的竖版海报回退，不留下空白大图。
            if (card.Poster == null)
            {
                var poster = await client.GetPrimaryImageBytes(card.Id);
                if (poster != null) await Dispatcher.InvokeAsync(() => PosterImage.Source = ToBitmap(poster, 360));
            }
        }
        catch { /* 图片缺失时保留回退画面 */ }
    }

    private async Task LoadPeopleAvatarsAsync()
    {
        var snapshot = people.ToList();
        using var gate = new SemaphoreSlim(4, 4);
        await Task.WhenAll(snapshot.Select(async person =>
        {
            if (string.IsNullOrEmpty(person.Id)) return;
            await gate.WaitAsync();
            try
            {
                var bytes = await client.GetPersonImageBytes(person.Id);
                if (bytes == null) return;
                var img = ToBitmap(bytes, 108);
                await Dispatcher.InvokeAsync(() => person.Avatar = img);
            }
            catch { /* 头像缺失时保留占位 */ }
            finally { gate.Release(); }
        }));
    }

    private async Task LoadSimilarAsync()
    {
        try
        {
            var items = await client.GetSimilarItems(card.Id, 12);
            await Dispatcher.InvokeAsync(() =>
            {
                similarItems.Clear();
                foreach (var item in items.Take(12))
                    similarItems.Add(new CardItem
                    {
                        Id = item.Id,
                        Name = item.Name,
                        Type = item.Type ?? "",
                        ProductionYear = item.ProductionYear,
                        CommunityRating = item.CommunityRating,
                        Overview = item.Overview,
                        Meta = (item.ProductionYear?.ToString() ?? "") + (item.CommunityRating.HasValue ? "  ★ " + item.CommunityRating.Value.ToString("0.0") : "")
                    });
                SimilarPanel.Visibility = similarItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
            using var gate = new SemaphoreSlim(4, 4);
            var snapshot = similarItems.ToList();
            await Task.WhenAll(snapshot.Select(async target =>
            {
                await gate.WaitAsync();
                try
                {
                    var bytes = await client.GetPrimaryImageBytes(target.Id);
                    if (bytes == null) return;
                    var img = ToBitmap(bytes, 240);
                    await Dispatcher.InvokeAsync(() => target.Poster = img);
                }
                catch { /* 海报缺失时保留占位 */ }
                finally { gate.Release(); }
            }));
        }
        catch { await Dispatcher.InvokeAsync(() => SimilarPanel.Visibility = Visibility.Collapsed); }
    }

    private void Similar_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not CardItem item) return;
        new DetailWindow(client, item) { Owner = this }.Show();
    }

    private async Task LoadSeasonsAsync()
    {
        if (detail == null) return;
        SeasonChips.Items.Clear();
        seasons = await client.GetSeasons(detail.Id);
        for (var i = 0; i < seasons.Count; i++)
        {
            var chip = new ToggleButton
            {
                Content = string.IsNullOrWhiteSpace(seasons[i].Name) ? $"第 {i + 1} 季" : seasons[i].Name,
                Style = (Style)FindResource("FilterChip"),
                Tag = i,
                Margin = new Thickness(0, 0, 8, 0)
            };
            chip.Checked += Season_Checked;
            SeasonChips.Items.Add(chip);
        }
        if (seasons.Count > 0) await LoadEpisodesAsync(0);
        else EpisodeEmptyText.Text = "Emby 没有返回季度信息。";
    }

    private async void Season_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton selected || selected.Tag is not int index) return;
        foreach (var item in SeasonChips.Items)
            if (item is ToggleButton other && !ReferenceEquals(other, selected)) other.IsChecked = false;
        await LoadEpisodesAsync(index);
    }

    private async Task LoadEpisodesAsync(int seasonIndex)
    {
        if (detail == null || seasonIndex < 0 || seasonIndex >= seasons.Count) return;
        try
        {
            var items = await client.GetEpisodes(detail.Id, seasons[seasonIndex].Id);
            episodes = items.Select(x => new EpisodeViewModel(x)).ToList();
            EpisodeList.ItemsSource = episodes;
            EpisodeEmptyText.Visibility = episodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EpisodeEmptyText.Text = episodes.Count == 0 ? "这个季度没有读取到剧集。" : "";
            currentEpisodeIndex = -1;

            using var gate = new SemaphoreSlim(4, 4);
            var jobs = episodes.Select(async episode =>
            {
                await gate.WaitAsync();
                try
                {
                    var bytes = await client.GetPrimaryImageBytes(episode.Item.Id);
                    if (bytes != null) episode.Thumbnail = ToBitmap(bytes, 240);
                }
                catch { /* 缩略图失败时保留默认背景 */ }
                finally { gate.Release(); }
            });
            await Task.WhenAll(jobs);
        }
        catch (Exception ex)
        {
            EpisodeEmptyText.Text = "读取剧集失败：" + ex.Message;
            EpisodeEmptyText.Visibility = Visibility.Visible;
        }
    }

    private async void Episode_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not EpisodeViewModel episode) return;
        currentEpisodeIndex = episodes.IndexOf(episode);
        await PlayEpisodeAsync(episode);
    }

    private async void PrevEpisode_Click(object sender, RoutedEventArgs e) => await StepEpisodeAsync(-1);

    private async void NextEpisode_Click(object sender, RoutedEventArgs e) => await StepEpisodeAsync(1);

    private async Task StepEpisodeAsync(int delta)
    {
        if (episodes.Count == 0) return;
        var next = currentEpisodeIndex < 0 ? 0 : Math.Clamp(currentEpisodeIndex + delta, 0, episodes.Count - 1);
        currentEpisodeIndex = next;
        await PlayEpisodeAsync(episodes[next]);
    }

    private async Task PlayEpisodeAsync(EpisodeViewModel episode)
    {
        try { await PlaybackLauncher.PlayAsync(client, episode.Item.Id, episode.Title); }
        catch (Exception ex) { PlaybackLauncher.ShowError(ex); }
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        // 优先播放剧集；否则用详情/卡片的真实 ID 播放，详情请求失败也能播放。
        try
        {
            if (episodes.Count > 0)
            {
                var resume = episodes.FirstOrDefault(x => x.Item.UserData?.Played == false &&
                                                          (x.Item.UserData?.PlaybackPositionTicks ?? 0) > 0)
                             ?? episodes.FirstOrDefault(x => !x.Played)
                             ?? episodes[0];
                currentEpisodeIndex = episodes.IndexOf(resume);
                await PlayEpisodeAsync(resume);
                return;
            }
            var id = !string.IsNullOrWhiteSpace(detail?.Id) ? detail!.Id : card.Id;
            var name = !string.IsNullOrWhiteSpace(detail?.Name) ? detail!.Name : card.Name;
            if (string.IsNullOrWhiteSpace(id)) { MessageBox.Show("该影片没有可用的播放 ID。", "Crystal Player"); return; }
            await PlaybackLauncher.PlayAsync(client, id, name);
        }
        catch (Exception ex) { PlaybackLauncher.ShowError(ex); }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.Space && PlayButton.IsEnabled)
        {
            Play_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }
}
