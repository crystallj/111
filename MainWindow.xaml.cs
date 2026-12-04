using System.Diagnostics;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Threading;

namespace CrystalPlayer;

public partial class MainWindow : Window
{
    private EmbyClient? client;
    private TmdbClient? tmdb;
    private string currentParent = "";
    private readonly ObservableCollection<CardItem> cards = new();
    private readonly List<CardItem> sourceCards = new();
    private readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrystalPlayer", "settings.json");
    private AppSettings settings = new();
    private bool changingServerSelection;
    private bool isLoadingLibraries;
    private string typeFilter = "All";
    private int? yearFilter;
    private int visibleCount = AppState.PosterBatchSize;
    private int totalVisibleCount;
    private bool loadingMore;
    private bool sidebarCollapsed;
    private int loadVersion;
    private int heroVersion;
    private bool isHomeMode = true;
    private bool suppressSearchTextChanged;
    private int heroIndex;
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer heroRotateTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly List<PersonItem> heroPeople = new();
    private readonly ObservableCollection<CardItem> heroCards = new();
    private readonly ObservableCollection<HomeSection> homeSections = new();
    private readonly List<EmbyItem> homeLibraryViews = new();
    private readonly Dictionary<string, EmbyItem?> heroDetailCache = new();
    private readonly Dictionary<string, BitmapImage?> heroBackdropCache = new();
    private readonly Dictionary<string, BitmapImage?> heroLogoCache = new();
    private readonly Dictionary<string, byte[]?> heroLogoBytesCache = new();
    private readonly Dictionary<string, BitmapImage?> heroThumbCache = new();
    private readonly Dictionary<string, List<PersonItem>> heroPeopleCache = new();
    private readonly Dictionary<string, TmdbArtwork?> tmdbArtCache = new();
    private readonly Dictionary<string, byte[]?> tmdbBackdropBytesCache = new();

    public MainWindow()
    {
        InitializeComponent();
        ItemsList.ItemsSource = cards;
        HeroStrip.ItemsSource = heroCards;
        HomeSections.ItemsSource = homeSections;
        PeopleStrip.ItemsSource = heroPeople;
        NavHome.Tag = "Active";
        FilterAll.IsChecked = true;
        ShowHomeUI();
        searchTimer.Tick += (_, _) =>
        {
            searchTimer.Stop();
            _ = PerformSearchAsync(SearchBox.Text.Trim());
        };
        heroRotateTimer.Tick += HeroRotateTimer_Tick;
        Loaded += async (_, _) => await RestoreLastServer();
        Closed += (_, _) => { searchTimer.Stop(); heroRotateTimer.Stop(); client?.Dispose(); tmdb?.Dispose(); };
    }

    // ---- 无边框窗口交互（仅界面行为） ----
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(settings) { Owner = this };
        window.ShowDialog();
        if (!window.Saved || window.SettingsValues == null) return;
        var values = window.SettingsValues;
        settings.RestoreLastServer = values.RestoreLastServer;
        settings.DefaultVolume = values.DefaultVolume;
        settings.PosterBatchSize = values.PosterBatchSize;
        settings.TmdbApiKey = values.TmdbApiKey;
        tmdb?.Dispose();
        tmdb = new TmdbClient(settings.TmdbApiKey);
        AppState.TmdbApiKey = settings.TmdbApiKey;
        AppState.RestoreLastServer = values.RestoreLastServer;
        AppState.DefaultVolume = values.DefaultVolume;
        AppState.PosterBatchSize = values.PosterBatchSize;
        visibleCount = values.PosterBatchSize;
        // 新增或修改 TMDB Key 后，清掉横幅图片缓存并立即重新取图，
        // 否则本轮会话里之前缓存的“无背景”会一直挡住 TMDB 补全结果。
        heroBackdropCache.Clear();
        heroLogoCache.Clear();
        heroLogoBytesCache.Clear();
        heroThumbCache.Clear();
        tmdbArtCache.Clear();
        tmdbBackdropBytesCache.Clear();
        SaveSettings();
        StatusText.Text = "设置已保存";
        ApplySort();
        if (heroCard != null) UpdateHero();
    }

    // ---- 侧边栏收起/展开 ----
    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        sidebarCollapsed = !sidebarCollapsed;
        SidebarColumn.Width = new GridLength(sidebarCollapsed ? 0 : 200);
        CollapseSidebarButton.Visibility = sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ExpandSidebarButton.Visibility = sidebarCollapsed ? Visibility.Visible : Visibility.Collapsed;
        if (sidebarCollapsed) ServerSwitchPopup.IsOpen = false;
    }

    // ---- 左上角服务器切换浮层 ----
    private sealed class ServerSwitchEntry
    {
        public SavedServer Server { get; set; } = new();
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public string StatusColor { get; set; } = "#6B6B75";
        public bool IsCurrent { get; set; }
    }

    private sealed class ServerCardVm
    {
        public SavedServer Server { get; set; } = new();
        public string Name => Server.Name;
        public string Url => Server.Url;
        public string UserName => string.IsNullOrWhiteSpace(Server.Username) ? "未登录" : Server.Username;
        public bool IsCurrent { get; set; }
    }

    private void RefreshServerCards()
    {
        var currentUrl = client?.BaseUrl;
        ServerCards.ItemsSource = settings.Servers.Select(s => new ServerCardVm
        {
            Server = s,
            IsCurrent = !string.IsNullOrEmpty(currentUrl) &&
                        string.Equals(currentUrl, s.Url, StringComparison.OrdinalIgnoreCase)
        }).ToList();
    }

    private void RefreshServerSwitch()
    {
        var currentUrl = client?.BaseUrl;
        ServerSwitchList.ItemsSource = settings.Servers.Select(s =>
        {
            var isCurrent = !string.IsNullOrEmpty(currentUrl) &&
                            string.Equals(currentUrl, s.Url, StringComparison.OrdinalIgnoreCase);
            return new ServerSwitchEntry
            {
                Server = s,
                Name = s.Name,
                Status = isCurrent ? "已连接" : "点击连接",
                StatusColor = isCurrent ? "#3B82F6" : "#6B6B75",
                IsCurrent = isCurrent
            };
        }).ToList();
        SidebarServerName.Text = client != null
            ? settings.Servers.FirstOrDefault(s => string.Equals(s.Url, client.BaseUrl, StringComparison.OrdinalIgnoreCase))?.Name ?? client.BaseUrl
            : "未连接";
        ServerDot.Fill = client != null
            ? (System.Windows.Media.Brush)FindResource("AccentBrush")
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 107, 107, 117));
        RefreshServerCards();
    }

    private void ServerSwitch_Click(object sender, RoutedEventArgs e)
    {
        RefreshServerSwitch();
        ServerSwitchPopup.IsOpen = !ServerSwitchPopup.IsOpen;
    }

    private async void ServerSwitchItem_Click(object sender, RoutedEventArgs e)
    {
        ServerSwitchPopup.IsOpen = false;
        if ((sender as Button)?.Tag is ServerSwitchEntry entry) await ConnectSavedServer(entry.Server, showError: true);
    }

    // ---- 侧边栏导航：首页聚合 / 频道浏览 ----
    private void SetActiveNav(Button? active)
    {
        foreach (var nav in new[] { NavHome, NavDiscover, NavSearch })
            nav.Tag = ReferenceEquals(nav, active) ? "Active" : null;
    }

    private async void NavHome_Click(object sender, RoutedEventArgs e)
    {
        serverCenterVisible = false;
        ServerCenterPanel.Visibility = Visibility.Collapsed;
        MainScroll.Visibility = Visibility.Visible;
        SetActiveNav(NavHome);
        isHomeMode = true;
        currentParent = "";
        suppressSearchTextChanged = true;
        SearchBox.Clear();
        suppressSearchTextChanged = false;
        changingServerSelection = true;
        LibraryBox.SelectedIndex = -1;
        changingServerSelection = false;
        ShowHomeUI();
        MainScroll.ScrollToTop();
        if (client != null) await LoadHome();
    }

    private void NavDiscover_Click(object sender, RoutedEventArgs e)
    {
        serverCenterVisible = false;
        ServerCenterPanel.Visibility = Visibility.Collapsed;
        MainScroll.Visibility = Visibility.Visible;
        SetActiveNav(NavDiscover);
        if (isHomeMode)
        {
            var first = homeLibraryViews.FirstOrDefault();
            if (first != null) OpenChannel(first);
            else LibraryTitle.BringIntoView();
        }
        else
        {
            LibraryTitle.BringIntoView();
        }
    }

    private void NavSearch_Click(object sender, RoutedEventArgs e)
    {
        serverCenterVisible = false;
        ServerCenterPanel.Visibility = Visibility.Collapsed;
        MainScroll.Visibility = Visibility.Visible;
        SetActiveNav(NavSearch);
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchBox.IsFocused)
        {
            suppressSearchTextChanged = true;
            SearchBox.Clear();
            suppressSearchTextChanged = false;
            SearchBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        }
    }

    // ---- 首页 / 频道页视图切换 ----
    private void ShowHomeUI()
    {
        HomeSectionsPanel.Visibility = Visibility.Visible;
        LibraryContentPanel.Visibility = Visibility.Collapsed;
        LibraryTitle.Text = "首页";
        CountText.Text = homeSections.Count == 0 ? "" : $"{homeSections.Count} 个频道";
    }

    private void ShowChannelUI()
    {
        HomeSectionsPanel.Visibility = Visibility.Collapsed;
        LibraryContentPanel.Visibility = Visibility.Visible;
    }

    private void OpenChannel(EmbyItem view)
    {
        isHomeMode = false;
        SetActiveNav(null);
        currentParent = view.Id;
        settings.LastLibraryId = view.Id;
        SaveSettings();
        ShowChannelUI();
        LibraryTitle.Text = view.Name;
        var match = (LibraryBox.ItemsSource as IEnumerable<EmbyItem>)
            ?.FirstOrDefault(x => x.Id == view.Id);
        if (match != null)
        {
            changingServerSelection = true;
            LibraryBox.SelectedItem = match;
            changingServerSelection = false;
        }
        _ = LoadItems();
    }

    private void HomeSectionMore_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not HomeSection section) return;
        var view = homeLibraryViews.FirstOrDefault(x => x.Id == section.ChannelId);
        if (view != null) OpenChannel(view);
    }

    /// <summary>首页按媒体库频道并行读取少量条目，形成“各频道归纳分类”的首页。</summary>
    // 首页窗口尺寸变化时，重新计算每个频道海报卡片的高度，宽度由均分网格自动决定。
    private void MainScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!isHomeMode || homeSections.Count == 0) return;
        Dispatcher.BeginInvoke(new Action(UpdateHomeSectionCardSizes), DispatcherPriority.Loaded);
    }

    private void UpdateHomeSectionCardSizes()
    {
        if (MainScroll.ActualWidth <= 0) return;
        var availableWidth = Math.Max(600, MainScroll.ActualWidth - 56);
        foreach (var section in homeSections)
        {
            var count = Math.Max(1, section.Items.Count);
            var cardWidth = Math.Max(72, (availableWidth - 10.0 * count) / count);
            foreach (var card in section.Items)
            {
                card.CardWidth = cardWidth;
                card.CardHeight = cardWidth * 1.5;
                card.PosterHeight = cardWidth * 1.19;
            }
        }
    }

    private async Task LoadHome()
    {
        if (client == null) return;
        var version = ++loadVersion;
        var activeClient = client;
        try
        {
            ShowHomeUI();
            LoadingBar.Visibility = Visibility.Visible;
            homeSections.Clear();
            heroCards.Clear();
            SetHeroSelection(null);
            var views = homeLibraryViews.Take(10).ToList();
            using var gate = new SemaphoreSlim(8, 8);
            var jobs = views.Select(async view =>
            {
                var items = await activeClient.GetItems(view.Id, null, 12, "DateCreated");
                if (!ReferenceEquals(activeClient, client) || version != loadVersion)
                    return null;
                var section = new HomeSection
                {
                    ChannelId = view.Id,
                    Title = view.Name,
                    Subtitle = ""
                };
                foreach (var item in items)
                    section.Items.Add(ToCard(item));
                return section;
            }).ToList();

            var sections = await Task.WhenAll(jobs);
            if (!ReferenceEquals(activeClient, client) || version != loadVersion) return;

            var posterJobs = new List<Task>();
            foreach (var section in sections.Where(x => x != null && x.Items.Count > 0).Cast<HomeSection>())
            {
                homeSections.Add(section);
                foreach (var card in section.Items)
                    posterJobs.Add(LoadPosterAsync(activeClient, card, gate));
            }
            UpdateHomeSectionCardSizes();
            await Task.WhenAll(posterJobs);
            if (!ReferenceEquals(activeClient, client) || version != loadVersion) return;

            var candidates = new List<CardItem>();
            foreach (var section in homeSections)
            {
                foreach (var card in section.Items.OrderByDescending(x => x.CommunityRating ?? 0).Take(2))
                {
                    if (candidates.Any(x => x.Id == card.Id)) continue;
                    candidates.Add(card);
                    if (candidates.Count >= 10) break;
                }
                if (candidates.Count >= 10) break;
            }
            SetHeroCards(candidates);
            CountText.Text = $"{homeSections.Count} 个频道";
            StatusText.Text = $"首页 · 已聚合 {homeSections.Count} 个频道";
        }
        catch (Exception ex)
        {
            MessageBox.Show("读取首页推荐失败：\n" + ex.Message, "Crystal Player");
        }
        finally
        {
            if (version == loadVersion) LoadingBar.Visibility = Visibility.Collapsed;
        }
    }

    private async Task PerformSearchAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            NavHome_Click(this, new RoutedEventArgs());
            return;
        }
        isHomeMode = false;
        currentParent = "";
        changingServerSelection = true;
        LibraryBox.SelectedIndex = -1;
        changingServerSelection = false;
        ShowChannelUI();
        LibraryTitle.Text = "搜索结果";
        await LoadItems(query);
    }

    // ---- 分类筛选（仅影响当前列表展示） ----
    private void FilterAll_Checked(object sender, RoutedEventArgs e) { typeFilter = "All"; ApplySort(); }
    private void FilterMovie_Checked(object sender, RoutedEventArgs e) { typeFilter = "Movie"; ApplySort(); }
    private void FilterSeries_Checked(object sender, RoutedEventArgs e) { typeFilter = "Series"; ApplySort(); }

    private static string ProtectToken(string token)
    {
        if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("Emby Token 为空，无法保存登录状态。");
        // Fail closed: if DPAPI fails, do not fall back to plaintext.
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
        return "DPAPI:" + Convert.ToBase64String(encrypted);
    }

    private static string UnprotectToken(string stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) throw new InvalidOperationException("本地没有保存登录凭据。");
        var payload = stored.StartsWith("DPAPI:", StringComparison.Ordinal) ? stored[6..] : stored;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(payload), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex)
        {
            throw new CryptographicException("无法解密当前 Windows 用户保存的 Emby 登录凭据。请重新登录该服务器。", ex);
        }
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(settingsPath))
                settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settingsPath)) ?? new AppSettings();
            AppState.DefaultVolume = Math.Clamp(settings.DefaultVolume, 0, 100);
            AppState.PosterBatchSize = settings.PosterBatchSize > 0 ? settings.PosterBatchSize : 60;
            AppState.RestoreLastServer = settings.RestoreLastServer;
            AppState.TmdbApiKey = settings.TmdbApiKey ?? "";
            tmdb = new TmdbClient(AppState.TmdbApiKey);
            visibleCount = AppState.PosterBatchSize;
        }
        catch (Exception ex)
        {
            settings = new AppSettings();
            MessageBox.Show("读取本地服务器列表失败，将创建新的列表。\n" + ex.Message, "Crystal Player");
        }
        ServerBox.ItemsSource = null;
        ServerBox.ItemsSource = settings.Servers;
        RefreshServerSwitch();
    }

    private void SaveSettings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        var temp = settingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, settingsPath, true);
    }

    private async Task RestoreLastServer()
    {
        LoadSettings();
        if (!AppState.RestoreLastServer)
        {
            StatusText.Text = "自动恢复已关闭，请在服务器中心手动连接";
            ServerNameText.Text = "未连接";
            return;
        }
        var saved = settings.Servers.FirstOrDefault(x => string.Equals(x.Url, settings.LastServerUrl, StringComparison.OrdinalIgnoreCase))
                    ?? settings.Servers.FirstOrDefault();
        if (saved == null)
        {
            StatusText.Text = "尚未连接 Emby，请添加服务器";
            return;
        }
        await ConnectSavedServer(saved, showError: false);
    }

    private async Task ConnectSavedServer(SavedServer saved, bool showError)
    {
        EmbyClient? candidate = null;
        try
        {
            candidate = new EmbyClient(saved.Url, UnprotectToken(saved.Token), saved.UserId);
            if (!await candidate.RestoreSession()) throw new InvalidOperationException("登录凭据已失效或服务器暂时无法连接，请重新登录。");
            var old = client;
            client = candidate;
            candidate = null;
            old?.Dispose();
            settings.LastServerUrl = saved.Url;
            SaveSettings();
            changingServerSelection = true;
            ServerBox.SelectedItem = saved;
            changingServerSelection = false;
            StatusText.Text = $"已连接：{saved.Name}（{client.UserName}）";
            ServerNameText.Text = saved.Name;
            RefreshServerSwitch();
            ResetHeroState();
            isHomeMode = true;
            SetActiveNav(NavHome);
            await LoadLibraries();
        }
        catch (Exception ex)
        {
            StatusText.Text = "服务器连接失败，请重新登录或检查网络";
            if (showError) MessageBox.Show("连接服务器失败：\n" + ex.Message, "Crystal Player");
        }
        finally { candidate?.Dispose(); }
    }

    private async void ServerBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changingServerSelection || ServerBox.SelectedItem is not SavedServer saved) return;
        if (client != null && string.Equals(client.BaseUrl, saved.Url, StringComparison.OrdinalIgnoreCase)) return;
        await ConnectSavedServer(saved, showError: true);
    }

    private async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new LoginDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;
        EmbyClient? newClient = null;
        try
        {
            newClient = new EmbyClient(dialog.ServerUrl);
            var name = await newClient.Login(dialog.Username, dialog.Password);
            var encryptedToken = ProtectToken(newClient.Token);
            var saved = settings.Servers.FirstOrDefault(x => x.Url.Equals(newClient.BaseUrl, StringComparison.OrdinalIgnoreCase));
            if (saved == null) { saved = new SavedServer(); settings.Servers.Add(saved); }
            saved.Name = name;
            saved.Url = newClient.BaseUrl;
            saved.Username = dialog.Username;
            saved.Token = encryptedToken;
            saved.UserId = newClient.UserId;
            settings.LastServerUrl = saved.Url;
            SaveSettings();

            var old = client;
            client = newClient;
            newClient = null;
            old?.Dispose();
            ServerBox.ItemsSource = null;
            ServerBox.ItemsSource = settings.Servers;
            changingServerSelection = true;
            ServerBox.SelectedItem = saved;
            changingServerSelection = false;
            StatusText.Text = $"已连接：{name}";
            ServerNameText.Text = name;
            RefreshServerSwitch();
            ResetHeroState();
            isHomeMode = true;
            SetActiveNav(NavHome);
            await LoadLibraries();
        }
        catch (Exception ex)
        {
            MessageBox.Show("添加服务器失败：\n" + ex.Message, "Crystal Player");
        }
        finally { newClient?.Dispose(); }
    }

    private void RemoveServer_Click(object sender, RoutedEventArgs e)
    {
        if (ServerBox.SelectedItem is not SavedServer saved)
        {
            MessageBox.Show("请先选择要删除的服务器。", "Crystal Player");
            return;
        }
        DeleteServerCore(saved);
    }

    private void DeleteServerCore(SavedServer saved)
    {
        if (MessageBox.Show($"确定从本机删除服务器“{saved.Name}”及其保存的登录状态吗？\n不会删除 Emby 服务器上的任何内容。", "删除服务器", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var wasCurrent = client != null && client.BaseUrl.Equals(saved.Url, StringComparison.OrdinalIgnoreCase);
        settings.Servers.Remove(saved);
        if (wasCurrent)
        {
            client?.Dispose();
            client = null;
            cards.Clear();
            LibraryBox.ItemsSource = null;
            currentParent = "";
            homeLibraryViews.Clear();
            homeSections.Clear();
            ResetHeroState();
            isHomeMode = true;
            SetActiveNav(NavHome);
            ShowHomeUI();
        }
        settings.LastServerUrl = settings.Servers.FirstOrDefault()?.Url;
        SaveSettings();
        ServerBox.ItemsSource = null;
        ServerBox.ItemsSource = settings.Servers;
        RefreshServerSwitch();
        StatusText.Text = "服务器已从本机列表删除";
        if (settings.Servers.Count > 0) _ = ConnectSavedServer(settings.Servers[0], showError: false);
    }

    private async Task LoadLibraries()
    {
        if (client == null) return;
        try
        {
            isLoadingLibraries = true;
            currentParent = "";
            cards.Clear();
            var views = await client.GetViews();
            // XAML 已提供 ItemTemplate，不能再设置 DisplayMemberPath，否则 WPF 抛出
            // "无法同时设置 DisplayMemberPath 和 ItemTemplate" 并导致启动时弹窗。
            homeLibraryViews.Clear();
            homeLibraryViews.AddRange(views);
            LibraryBox.ItemsSource = views;
            if (isHomeMode)
            {
                LibraryBox.SelectedIndex = -1;
                await LoadHome();
                return;
            }
            var savedIndex = views.FindIndex(x => x.Id == settings.LastLibraryId);
            LibraryBox.SelectedIndex = savedIndex >= 0 ? savedIndex : (views.Count > 0 ? 0 : -1);
            if (views.Count > 0)
            {
                var view = views.FirstOrDefault(x => x.Id == settings.LastLibraryId) ?? views[0];
                currentParent = view.Id;
                LibraryTitle.Text = view.Name;
                ShowChannelUI();
                await LoadItems();
            }
            else
            {
                currentParent = "";
                cards.Clear();
                StatusText.Text += " · 没有可访问的媒体库";
            }
        }
        catch (Exception ex) { MessageBox.Show("读取媒体库失败：\n" + ex.Message, "Crystal Player"); }
        finally { isLoadingLibraries = false; }
    }

    private void LibraryBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        serverCenterVisible = false;
        ServerCenterPanel.Visibility = Visibility.Collapsed;
        MainScroll.Visibility = Visibility.Visible;
        if (changingServerSelection || isLoadingLibraries || client == null) return;
        if (LibraryBox.SelectedItem is not EmbyItem view) return;
        OpenChannel(view);
    }

    private static CardItem ToCard(EmbyItem item) => new()
    {
        Name = item.Name,
        Id = item.Id,
        Type = item.Type ?? "",
        ProductionYear = item.ProductionYear,
        CommunityRating = item.CommunityRating,
        DateCreated = item.DateCreated,
        RunTimeTicks = item.RunTimeTicks,
        Overview = item.Overview,
        Played = item.UserData?.Played ?? false,
        PlayedPercentage = item.UserData?.PlayedPercentage ?? 0,
        Genres = item.Genres == null ? "" : string.Join(" / ", item.Genres.Take(3)),
        Meta = (item.ProductionYear?.ToString() ?? "年份未知") +
               (item.Type == "Series" ? " · 电视剧" : " · 电影") +
               (item.CommunityRating.HasValue ? " · ★ " + item.CommunityRating.Value.ToString("0.0") : ""),
        MediaInfo = PlaybackLauncher.BuildMediaInfo(item.MediaSources)
    };

    private async Task LoadItems(string? search = null)
    {
        if (client == null) return;
        var globalSearch = !string.IsNullOrWhiteSpace(search) && string.IsNullOrEmpty(currentParent);
        if (string.IsNullOrEmpty(currentParent) && !globalSearch) return;
        var version = ++loadVersion;
        try
        {
            var activeClient = client;
            LoadingBar.Visibility = Visibility.Visible;
            var items = globalSearch
                ? await activeClient.GetItemsGlobal(search!)
                : await activeClient.GetItems(currentParent, search);
            if (!ReferenceEquals(activeClient, client) || version != loadVersion) return;
            cards.Clear();
            sourceCards.Clear();
            SetHeroSelection(null);
            visibleCount = AppState.PosterBatchSize;
            EmptyStatePanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var posterJobs = new List<Task>();
            using var posterGate = new SemaphoreSlim(6, 6);
            foreach (var item in items)
            {
                var card = ToCard(item);
                sourceCards.Add(card);
                posterJobs.Add(LoadPosterAsync(activeClient, card, posterGate));
            }
            ApplySort();
            FadeInPosters();
            StatusText.Text = globalSearch
                ? $"搜索“{search}” · {items.Count} 个结果"
                : $"{LibraryTitle.Text} · {items.Count} 部";
            await Task.WhenAll(posterJobs);
        }
        catch (Exception ex) { MessageBox.Show("读取媒体列表失败：\n" + ex.Message, "Crystal Player"); }
        finally { if (version == loadVersion) LoadingBar.Visibility = Visibility.Collapsed; }
    }

    private async Task LoadPosterAsync(EmbyClient activeClient, CardItem card, SemaphoreSlim gate)
    {
        await gate.WaitAsync();
        try
        {
            var bytes = await activeClient.GetPrimaryImageBytes(card.Id);
            if (bytes == null || !ReferenceEquals(activeClient, client)) return;

            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 360;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();

            if (ReferenceEquals(activeClient, client))
            {
                card.Poster = bitmap;
                // 当前横幅项的海报加载完成后刷新一次画面。
                if (ReferenceEquals(heroCard, card)) UpdateHero();
            }
        }
        catch (Exception ex)
        {
            // 海报缺失或失败时使用漂亮的默认封面，不影响卡片可点击。
            card.LoadFailed = true;
            System.Diagnostics.Debug.WriteLine($"Poster load failed for item {card.Id}: {ex.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    private void Sort_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplySort();

    private void ApplySort()
    {
        if (SortBox == null || SortDirectionBox == null || CountText == null || LoadMoreHint == null ||
            HeroPlayButton == null || HeroDetailButton == null || HeroImage == null || HeroTitle == null || HeroMeta == null) return;
        var key = (SortBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "name";
        var descending = ((SortDirectionBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "asc") == "desc";
        var visible = sourceCards.AsEnumerable();
        if (typeFilter != "All")
            visible = visible.Where(x => string.Equals(x.Type, typeFilter, StringComparison.OrdinalIgnoreCase));
        if (yearFilter.HasValue)
            visible = visible.Where(x => x.ProductionYear == yearFilter.Value);

        IEnumerable<CardItem> ordered = key switch
        {
            "year" => descending
                ? visible.OrderByDescending(x => x.ProductionYear ?? int.MinValue).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                : visible.OrderBy(x => x.ProductionYear ?? int.MaxValue).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
            "added" => descending
                ? visible.OrderByDescending(x => x.DateCreated ?? DateTime.MinValue).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                : visible.OrderBy(x => x.DateCreated ?? DateTime.MaxValue).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
            "rating" => descending
                ? visible.OrderByDescending(x => x.CommunityRating ?? -1).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                : visible.OrderBy(x => x.CommunityRating ?? 100).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
            "type" => descending
                ? visible.OrderByDescending(x => x.Type, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                : visible.OrderBy(x => x.Type, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => descending
                ? visible.OrderByDescending(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                : visible.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
        };

        var all = ordered.ToList();
        totalVisibleCount = all.Count;
        cards.Clear();
        foreach (var item in all.Take(visibleCount)) cards.Add(item);
        CountText.Text = all.Count == 0 ? "" : $"显示 {cards.Count} / {all.Count} 部";
        LoadMoreHint.Visibility = all.Count > cards.Count ? Visibility.Visible : Visibility.Collapsed;
        if (isHomeMode) UpdateHero();
        else RefreshHeroFromCards(heroCard);
    }

    private void FadeInPosters()
    {
        PosterGrid.BeginAnimation(UIElement.OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(240)));
    }

    /// <summary>滚动到底部附近时自动加载下一批海报（无限滚动）。</summary>
    private void MainScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0 && e.ViewportHeightChange == 0 && e.ExtentHeightChange == 0) return;
        LoadMoreIfNeeded();
    }

    /// <summary>把滚轮统一交给主滚动区，避免被分类行里的横向 ScrollViewer 吞掉。</summary>
    private void MainScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        // Shift + 滚轮仍保留给横向分类行的滚动。
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;
        if (FindAncestor<ComboBox>(e.OriginalSource as DependencyObject) != null ||
            FindAncestor<TextBox>(e.OriginalSource as DependencyObject) != null) return;

        var step = e.Delta / 120.0 * 56;
        MainScroll.ScrollToVerticalOffset(MainScroll.VerticalOffset - step);
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element != null)
        {
            if (element is T match) return match;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private void LoadMoreIfNeeded()
    {
        if (loadingMore || totalVisibleCount == 0 || cards.Count >= totalVisibleCount) return;
        if (MainScroll.ScrollableHeight <= 0) return;
        if (MainScroll.VerticalOffset + MainScroll.ViewportHeight < MainScroll.ScrollableHeight - 180) return;
        loadingMore = true;
        try
        {
            visibleCount += Math.Max(1, AppState.PosterBatchSize);
            ApplySort();
        }
        finally { loadingMore = false; }
    }

    // ---- 首页横幅：自动轮播 + 右侧缩略图选中态 ----
    private CardItem? heroCard;

    private void SetHeroSelection(CardItem? card)
    {
        if (heroCard != null) heroCard.IsHeroSelected = false;
        heroCard = card;
        if (heroCard != null) heroCard.IsHeroSelected = true;
    }

    /// <summary>
    /// 首页横幅：宽幅 backdrop 直接清晰铺满；竖版海报则模糊放大做氛围底，
    /// 前景完整清晰显示海报本体，避免把海报标题字放大裁切糊掉。
    /// </summary>
    private void ApplyHeroArtwork(BitmapImage? image)
    {
        HeroImage.Effect = null;
        HeroImage.RenderTransform = null;
        HeroPoster.Source = null;
        HeroPoster.Visibility = Visibility.Collapsed;
        if (image == null)
        {
            HeroImage.Source = null;
            HeroImage.Opacity = 1;
            return;
        }

        var isWide = image.PixelWidth > 0 && image.PixelHeight > 0 &&
                     image.PixelWidth / (double)image.PixelHeight >= 1.3;
        if (isWide)
        {
            // 真实宽幅剧照：清晰铺满整幅横幅。
            HeroImage.Stretch = Stretch.UniformToFill;
            HeroImage.Opacity = 0.95;
            HeroImage.Source = image;
        }
        else
        {
            // 没有横幅剧照时，不把竖版海报放大、模糊后铺满背景。
            // 保留深色渐变背景，并在右侧按原比例展示清晰海报。
            HeroImage.Source = null;
            HeroImage.Opacity = 0;
            HeroPoster.Source = image;
            HeroPoster.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// 解码横幅图片。fanart/TMDB 要求宽幅（≥1.3）；最后的海报兜底允许竖版，
    /// 否则竖版海报被拒绝后横幅会退化成全黑。
    /// </summary>
    private static BitmapImage? DecodeHeroArtwork(byte[]? bytes, int decodeWidth, bool allowPortrait = false)
    {
        if (bytes == null) return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = decodeWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            if (image.PixelWidth <= 0 || image.PixelHeight <= 0) return null;
            if (allowPortrait || image.PixelWidth / (double)image.PixelHeight >= 1.3)
                return image;
        }
        catch { /* 图片损坏时返回 null，由调用方回退 */ }
        return null;
    }

    private async Task<TmdbArtwork?> GetTmdbArtworkAsync(CardItem card)
    {
        if (tmdb == null || !tmdb.Configured) return null;
        if (!tmdbArtCache.TryGetValue(card.Id, out var art))
        {
            art = await tmdb.GetArtworkAsync(card.Name, card.ProductionYear);
            tmdbArtCache[card.Id] = art;
        }
        return art;
    }

    /// <summary>优先显示 Emby 自带的艺术字 Logo；没有时用渐变艺术字样式兜底。</summary>
    private void ApplyHeroLogo(CardItem? card)
    {
        BitmapImage? logo = null;
        if (card != null) heroLogoCache.TryGetValue(card.Id, out logo);
        // 只接受真正的宽幅艺术字 Logo；Emby 里的小徽标/预览标签会显示成难看的小蓝块，直接忽略。
        var usableLogo = logo != null && logo.PixelWidth >= 200 && logo.PixelHeight >= 40 &&
                         logo.PixelWidth / (double)logo.PixelHeight >= 1.2 &&
                         logo.PixelWidth / (double)logo.PixelHeight <= 10;
        if (usableLogo)
        {
            HeroLogo.Source = logo;
            HeroLogo.Visibility = Visibility.Visible;
            HeroTitle.Visibility = Visibility.Collapsed; // clearlogo 本身就是标题
        }
        else
        {
            HeroLogo.Source = null;
            HeroLogo.Visibility = Visibility.Collapsed;
            HeroTitle.Visibility = Visibility.Visible;
            HeroTitle.Style = (Style)FindResource("HeroArtTitle");
        }
    }

    /// <summary>横幅高度按主内容区比例自适应，保证大图始终是首页的视觉主体。</summary>
    private void MainScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height <= 0) return;
        HeroSection.Height = Math.Max(360, e.NewSize.Height * 0.62);
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1 && homeSections.Count > 0)
            UpdateHomeCardSizes(e.NewSize.Width);
    }

    /// <summary>窗口宽度变化时重算首页分类卡片尺寸，保持每行铺满。</summary>
    private void UpdateHomeCardSizes(double viewWidth)
    {
        var availableWidth = Math.Max(400, viewWidth - 56);
        foreach (var section in homeSections)
        {
            var count = Math.Max(1, section.Items.Count);
            var gap = 12.0;
            var width = Math.Clamp((availableWidth - gap * (count - 1)) / count, 90, 300);
            foreach (var card in section.Items)
            {
                card.CardWidth = width;
                card.CardHeight = width * 1.5;
                card.PosterHeight = width * 1.19;
            }
        }
        HomeSections.ItemsSource = null;
        HomeSections.ItemsSource = homeSections;
    }

    /// <summary>用给定候选重建横幅缩略图列表；保留仍在列表中的当前项，并启动自动轮播。</summary>
    private void SetHeroCards(IEnumerable<CardItem> candidates, CardItem? preferred = null)
    {
        var list = candidates.DistinctBy(x => x.Id).Take(10).ToList();
        if (heroCard != null) heroCard.IsHeroSelected = false;
        heroCards.Clear();
        foreach (var card in list) heroCards.Add(card);
        var selected = preferred != null && list.Contains(preferred) ? preferred : list.FirstOrDefault();
        heroIndex = selected == null ? 0 : Math.Max(0, list.IndexOf(selected));
        SetHeroSelection(selected);
        if (heroCards.Count > 1) heroRotateTimer.Start();
        else heroRotateTimer.Stop();
        UpdateHero();
        _ = LoadHeroThumbnailsAsync();
    }

    private void RefreshHeroFromCards(CardItem? preferred) => SetHeroCards(cards, preferred);

    private void ResetHeroState()
    {
        heroRotateTimer.Stop();
        heroDetailCache.Clear();
        heroBackdropCache.Clear();
        heroLogoCache.Clear();
        heroLogoBytesCache.Clear();
        heroThumbCache.Clear();
        heroPeopleCache.Clear();
        tmdbArtCache.Clear();
        tmdbBackdropBytesCache.Clear();
        heroCards.Clear();
        heroPeople.Clear();
        SetHeroSelection(null);
    }

    /// <summary>为右侧速览条加载横向缩略图；缺失时保留竖版海报作为回退。</summary>
    private async Task LoadHeroThumbnailsAsync()
    {
        var activeClient = client;
        if (activeClient == null || heroCards.Count == 0) return;
        using var gate = new SemaphoreSlim(4, 4);
        var jobs = heroCards.Select(async card =>
        {
            if (card.Backdrop != null) return;
            await gate.WaitAsync();
            try
            {
                if (!heroThumbCache.TryGetValue(card.Id, out var bitmap))
                {
                    var bytes = await activeClient.GetBackdropImageBytes(card.Id);
                    bitmap = null;
                    if (bytes != null)
                    {
                        using var stream = new MemoryStream(bytes);
                        var image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.DecodePixelWidth = 320;
                        image.StreamSource = stream;
                        image.EndInit();
                        image.Freeze();
                        bitmap = image;
                    }
                    heroThumbCache[card.Id] = bitmap;
                }
                if (ReferenceEquals(activeClient, client))
                    card.Backdrop = bitmap ?? card.Poster;
            }
            catch { /* 缩略图失败时保留海报回退 */ }
            finally { gate.Release(); }
        });
        await Task.WhenAll(jobs);
    }

    private void HeroRotateTimer_Tick(object? sender, EventArgs e)
    {
        if (heroCards.Count == 0) { heroRotateTimer.Stop(); return; }
        heroIndex = (heroIndex + 1) % heroCards.Count;
        SetHeroSelection(heroCards[heroIndex]);
        UpdateHero();
    }

    private void UpdateHero()
    {
        // 保持当前选中的横幅项；仅当它不在列表中时回退到第一项。
        if (heroCard == null || (!heroCards.Contains(heroCard) && heroCards.Count > 0))
            SetHeroSelection(heroCards.FirstOrDefault());
        if (heroCard == null || heroCards.Count == 0) SetHeroSelection(null);
        var first = heroCard;
        HeroPlayButton.IsEnabled = first != null;
        HeroDetailButton.IsEnabled = first != null;
        if (first == null)
        {
            ApplyHeroArtwork(null);
            HeroTitle.Text = "你的影音世界";
            HeroMeta.Text = "连接 Emby 服务器，开始浏览你的收藏";
            HeroOverview.Text = "";
            HeroPeople.Text = "";
            PeopleStripPanel.Visibility = Visibility.Collapsed;
            ApplyHeroLogo(null);
            return;
        }

        // 真实 backdrop 优先；没有时用海报清晰裁切铺满。
        // 海报可能尚未异步加载完成，此时不要清空横幅（否则整块变全黑），保留上一张图。
        if (heroBackdropCache.TryGetValue(first.Id, out var cached) && cached != null)
            ApplyHeroArtwork(cached);
        else if (first.Poster != null)
            ApplyHeroArtwork(first.Poster);
        ApplyHeroLogo(first);
        HeroTitle.Text = first.Name;
        HeroMeta.Text = first.Meta;
        HeroOverview.Text = first.Overview ?? "";
        HeroPeople.Text = BuildHeroPeopleLine(first);
        _ = LoadHeroDetailAsync(first);
    }

    private void HeroStrip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not CardItem item) return;
        var index = heroCards.IndexOf(item);
        if (index >= 0) heroIndex = index;
        SetHeroSelection(item);
        UpdateHero();
    }

    private static string BuildHeroPeopleLine(CardItem card)
    {
        if (string.IsNullOrWhiteSpace(card.Genres)) return "";
        return "类型  " + card.Genres;
    }

    /// <summary>仅对横幅当前项请求一次完整详情，填充宽幅背景与演职员；失败时静默保留占位。</summary>
    private async Task LoadHeroDetailAsync(CardItem card)
    {
        var activeClient = client;
        if (activeClient == null) return;
        var version = ++heroVersion;
        try
        {
            // 详情用于简介/演职员，同时提供父级背景 ID。
            if (!heroDetailCache.TryGetValue(card.Id, out var detail))
            {
                detail = await activeClient.GetItemDetailAsync(card.Id);
                heroDetailCache[card.Id] = detail;
            }
            if (version != heroVersion || !ReferenceEquals(activeClient, client)) return;

            BitmapImage? bitmap;
            if (!heroBackdropCache.TryGetValue(card.Id, out bitmap))
            {
                // 标题用 Emby 的 clearlogo（Images/Logo），缓存原始字节用于排除
                // Emby 误把 Logo 当 fanart 返回的情况。
                if (!heroLogoBytesCache.TryGetValue(card.Id, out var logoBytes))
                {
                    try { logoBytes = await activeClient.GetLogoImageBytes(card.Id); }
                    catch { logoBytes = null; }
                    if (logoBytes == null && tmdb?.Configured == true)
                    {
                        var art = await GetTmdbArtworkAsync(card);
                        if (!string.IsNullOrWhiteSpace(art?.LogoPath))
                            logoBytes = await tmdb.DownloadAsync(art!.LogoPath!, "original");
                    }
                    heroLogoBytesCache[card.Id] = logoBytes;
                }

                // 背景必须用 Emby 的 fanart（Images/Backdrop），不是 poster。
                var fanart = await activeClient.GetBackdropImageBytes(card.Id, detail?.ParentBackdropItemId);
                if (fanart != null && logoBytes != null && fanart.SequenceEqual(logoBytes))
                    fanart = null; // 服务器把 clearlogo 当 backdrop 返回，拒绝使用。

                bitmap = DecodeHeroArtwork(fanart, 2560);

                // Emby 没有 fanart 时用 TMDB 补全（需设置 API Key）。
                if (bitmap == null && tmdb?.Configured == true)
                {
                    var art = await GetTmdbArtworkAsync(card);
                    if (!string.IsNullOrWhiteSpace(art?.BackdropPath))
                    {
                        if (!tmdbBackdropBytesCache.TryGetValue(card.Id, out var tmdbBytes))
                        {
                            tmdbBytes = await tmdb.DownloadAsync(art!.BackdropPath!, "original");
                            tmdbBackdropBytesCache[card.Id] = tmdbBytes;
                        }
                        bitmap = DecodeHeroArtwork(tmdbBytes, 2560);
                    }
                }

                if (bitmap == null)
                {
                    // 最后用高清 primary（竖版海报）裁切铺满兜底。允许竖版，
                    // 否则无 fanart/TMDB 图时横幅会变成全黑。
                    var primary = await activeClient.GetPrimaryImageBytes(card.Id, 1200);
                    bitmap = DecodeHeroArtwork(primary, 1200, allowPortrait: true);
                }
                heroBackdropCache[card.Id] = bitmap;
            }
            if (bitmap != null && version == heroVersion && ReferenceEquals(activeClient, client))
                ApplyHeroArtwork(bitmap);

            if (detail != null)
            {
                if (!string.IsNullOrWhiteSpace(detail.Overview)) HeroOverview.Text = detail.Overview!;
                if (detail.Genres != null && detail.Genres.Count > 0)
                    HeroPeople.Text = "类型  " + string.Join(" / ", detail.Genres.Take(4));

                if (!heroPeopleCache.TryGetValue(card.Id, out var people))
                {
                    people = (detail.People ?? new List<EmbyPerson>())
                        .Where(p => !string.IsNullOrWhiteSpace(p.Name))
                        .Take(14)
                        .Select(p => new PersonItem { Id = p.Id ?? "", Name = p.Name!, Role = p.Role ?? "" })
                        .ToList();
                    heroPeopleCache[card.Id] = people;
                }
                heroPeople.Clear();
                foreach (var person in people) heroPeople.Add(person);
                PeopleStripPanel.Visibility = heroPeople.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                PeopleStripPanel.Visibility = Visibility.Collapsed;
            }

            // 艺术字标题使用 Emby 的 clearlogo（Images/Logo）。
            if (!heroLogoCache.ContainsKey(card.Id))
            {
                heroLogoBytesCache.TryGetValue(card.Id, out var logoBytes);
                BitmapImage? logo = null;
                if (logoBytes != null)
                {
                    try
                    {
                        using var logoStream = new MemoryStream(logoBytes);
                        var logoImage = new BitmapImage();
                        logoImage.BeginInit();
                        logoImage.CacheOption = BitmapCacheOption.OnLoad;
                        logoImage.DecodePixelWidth = 600;
                        logoImage.StreamSource = logoStream;
                        logoImage.EndInit();
                        logoImage.Freeze();
                        logo = logoImage;
                    }
                    catch { /* Logo 损坏时保留文字标题 */ }
                }
                heroLogoCache[card.Id] = logo;
            }
            if (version == heroVersion && ReferenceEquals(activeClient, client) && ReferenceEquals(heroCard, card))
                ApplyHeroLogo(card);

            // 演职员头像异步加载，失败时保留姓名首字占位。
            var pending = heroPeople.Where(p => p.Avatar == null && !string.IsNullOrEmpty(p.Id)).ToList();
            if (pending.Count > 0)
            {
                using var gate = new SemaphoreSlim(4, 4);
                var jobs = pending.Select(async person =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        var bytes = await activeClient.GetPersonImageBytes(person.Id);
                        if (bytes == null || version != heroVersion) return;
                        using var s = new MemoryStream(bytes);
                        var img = new BitmapImage();
                        img.BeginInit();
                        img.CacheOption = BitmapCacheOption.OnLoad;
                        img.DecodePixelWidth = 104;
                        img.StreamSource = s;
                        img.EndInit();
                        img.Freeze();
                        person.Avatar = img;
                    }
                    catch { /* 头像缺失时保留占位 */ }
                    finally { gate.Release(); }
                });
                await Task.WhenAll(jobs);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Hero detail load failed: {ex.Message}");
        }
    }

    private void OpenDetail(CardItem item)
    {
        if (client == null) return;
        new DetailWindow(client, item) { Owner = this }.Show();
    }

    private async void HeroPlay_Click(object sender, RoutedEventArgs e)
    {
        var item = heroCard ?? heroCards.FirstOrDefault();
        if (item == null || client == null) return;
        try { await PlaybackLauncher.PlayAsync(client, item.Id, item.Name); }
        catch (Exception ex) { PlaybackLauncher.ShowError(ex); }
    }

    private void HeroDetail_Click(object sender, RoutedEventArgs e)
    {
        var item = heroCard ?? heroCards.FirstOrDefault();
        if (item != null) OpenDetail(item);
    }

    private void YearBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var tag = (YearBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        yearFilter = string.IsNullOrEmpty(tag) || tag == "all" ? null : int.TryParse(tag, out var y) ? y : null;
        ApplySort();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (suppressSearchTextChanged) return;
        searchTimer.Stop();
        searchTimer.Start();
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        searchTimer.Stop();
        await PerformSearchAsync(SearchBox.Text.Trim());
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            searchTimer.Stop();
            await PerformSearchAsync(SearchBox.Text.Trim());
        }
    }

    private async void ShowAll_Click(object sender, RoutedEventArgs e)
    {
        searchTimer.Stop();
        NavHome_Click(this, new RoutedEventArgs());
        await Task.CompletedTask;
    }

    private void Item_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is CardItem item) OpenDetail(item);
    }

    private bool serverCenterVisible;

    private void ServerManager_Click(object sender, RoutedEventArgs e)
    {
        serverCenterVisible = !serverCenterVisible;
        ServerCenterPanel.Visibility = serverCenterVisible ? Visibility.Visible : Visibility.Collapsed;
        MainScroll.Visibility = serverCenterVisible ? Visibility.Collapsed : Visibility.Visible;
        ServerSwitchPopup.IsOpen = false;
        if (serverCenterVisible) RefreshServerCards();
        else NavHome_Click(this, new RoutedEventArgs());
    }

    private void ServerCardSwitch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is ServerCardVm vm) SwitchServer(vm.Server);
    }

    private void ServerCardEdit_Click(object sender, RoutedEventArgs e)
    {
        var manager = new ServerManagerWindow(
            settings.Servers,
            client?.BaseUrl,
            () => AddServer_Click(this, new RoutedEventArgs()),
            RenameServer,
            DeleteServerCore,
            SwitchServer);
        manager.Owner = this;
        manager.ShowDialog();
        RefreshServerCards();
    }

    private void ServerCardDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ServerCardVm vm) return;
        DeleteServerCore(vm.Server);
        RefreshServerCards();
    }

    private void RenameServer(SavedServer server, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName) || server.Name == newName.Trim()) return;
        server.Name = newName.Trim();
        SaveSettings();
        ServerBox.ItemsSource = null;
        ServerBox.ItemsSource = settings.Servers;
        ServerBox.SelectedItem = server;
        StatusText.Text = $"已重命名服务器：{server.Name}";
    }

    private void SwitchServer(SavedServer server) => _ = ConnectSavedServer(server, showError: true);

}
