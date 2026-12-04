using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Web;

namespace CrystalPlayer;

public sealed class EmbyClient : IDisposable
{
    private readonly HttpClient http = new();
    private const string ClientName = "Crystal Player";
    private const string ClientVersion = "0.3.0";

    public string BaseUrl { get; }
    public string Token { get; private set; } = "";
    public string UserId { get; private set; } = "";
    public string UserName { get; private set; } = "";

    public EmbyClient(string url, string? token = null, string? userId = null)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("服务器地址必须是有效的 http 或 https 地址。", nameof(url));
        BaseUrl = uri.ToString().TrimEnd('/');
        http.Timeout = TimeSpan.FromSeconds(60);
        Token = token ?? "";
        UserId = userId ?? "";
    }

    private static string DeviceId => $"CrystalPlayer-{Environment.MachineName}";
    private string Authorization =>
        $"MediaBrowser Client=\"{ClientName}\", Device=\"Windows\", DeviceId=\"{DeviceId}\", Version=\"{ClientVersion}\"";

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, bool authenticated = true)
    {
        var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.TryAddWithoutValidation("X-Emby-Authorization",
            authenticated && !string.IsNullOrEmpty(Token)
                ? Authorization + $", UserId=\"{UserId}\", Token=\"{Token}\""
                : Authorization);
        if (authenticated && !string.IsNullOrEmpty(Token))
            request.Headers.TryAddWithoutValidation("X-Emby-Token", Token);
        return request;
    }

    public async Task<string> Login(string username, string password)
    {
        using var request = CreateRequest(HttpMethod.Post, "/Users/AuthenticateByName", false);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { Username = username, Pw = password }),
            Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(body);
        Token = document.RootElement.GetProperty("AccessToken").GetString() ?? "";
        var user = document.RootElement.GetProperty("User");
        UserId = user.GetProperty("Id").GetString() ?? "";
        UserName = user.GetProperty("Name").GetString() ?? username;
        if (string.IsNullOrWhiteSpace(Token) || string.IsNullOrWhiteSpace(UserId))
            throw new InvalidOperationException("Emby 登录成功响应中缺少 Token 或用户 ID。");
        return UserName;
    }

    private async Task<T> Get<T>(string path)
    {
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<T>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Emby 返回了空数据。");
    }

    public async Task<bool> RestoreSession()
    {
        if (string.IsNullOrWhiteSpace(Token) || string.IsNullOrWhiteSpace(UserId)) return false;
        try
        {
            var user = await Get<EmbyUser>("/Users/" + Uri.EscapeDataString(UserId));
            UserName = user.Name ?? "Emby 用户";
            return true;
        }
        catch { return false; }
    }

    public async Task<List<EmbyItem>> GetViews()
    {
        var result = await Get<EmbyItems>($"/Users/{Uri.EscapeDataString(UserId)}/Views");
        return result.Items;
    }

    private const string ItemFields = "Overview,PrimaryImageAspectRatio,ProductionYear,CommunityRating,CriticRating,DateCreated,RunTimeTicks,Genres,OfficialRating,UserData,MediaSources,BackdropImageTags,ParentBackdropItemId,ParentBackdropImageTags";

    public async Task<List<EmbyItem>> GetItems(string parentId, string? search = null, int limit = 300, string? sortBy = null)
    {
        var query = HttpUtility.ParseQueryString("");
        query["ParentId"] = parentId;
        query["Recursive"] = "true";
        query["IncludeItemTypes"] = "Movie,Series";
        query["Fields"] = ItemFields;
        query["SortBy"] = sortBy ?? "SortName";
        query["SortOrder"] = sortBy == null ? "Ascending" : "Descending";
        query["Limit"] = Math.Clamp(limit, 1, 300).ToString();
        if (!string.IsNullOrWhiteSpace(search)) query["SearchTerm"] = search;
        var result = await Get<EmbyItems>($"/Users/{Uri.EscapeDataString(UserId)}/Items?{query}");
        return result.Items;
    }

    /// <summary>首页搜索：不限制在某个频道内，跨全部媒体库查找。</summary>
    public async Task<List<EmbyItem>> GetItemsGlobal(string search, int limit = 300)
    {
        var query = HttpUtility.ParseQueryString("");
        query["Recursive"] = "true";
        query["IncludeItemTypes"] = "Movie,Series";
        query["Fields"] = ItemFields;
        query["SortBy"] = "SortName";
        query["SortOrder"] = "Ascending";
        query["Limit"] = Math.Clamp(limit, 1, 300).ToString();
        query["SearchTerm"] = search;
        var result = await Get<EmbyItems>($"/Users/{Uri.EscapeDataString(UserId)}/Items?{query}");
        return result.Items;
    }

    public async Task<List<EmbyItem>> GetSeasons(string seriesId)
    {
        var result = await Get<EmbyItems>($"/Shows/{Uri.EscapeDataString(seriesId)}/Seasons?UserId={Uri.EscapeDataString(UserId)}&Fields=Overview,ProductionYear,PrimaryImageAspectRatio");
        return result.Items;
    }

    public async Task<List<EmbyItem>> GetEpisodes(string seriesId, string seasonId)
    {
        var result = await Get<EmbyItems>($"/Shows/{Uri.EscapeDataString(seriesId)}/Episodes?SeasonId={Uri.EscapeDataString(seasonId)}&UserId={Uri.EscapeDataString(UserId)}&Fields=Overview,MediaSources,CommunityRating,DateCreated,RunTimeTicks,UserData,PrimaryImageAspectRatio");
        return result.Items;
    }

    /// <summary>读取详情页所需的完整元数据；缺失字段保持为空，不做伪造。</summary>
    public async Task<EmbyItem> GetItemDetailAsync(string id)
    {
        const string fields = "Overview,Tagline,Genres,People,Studios,MediaSources,ProductionYear,CommunityRating,CriticRating,OfficialRating,DateCreated,RunTimeTicks,UserData,BackdropImageTags,ParentBackdropItemId,ParentBackdropImageTags,PrimaryImageAspectRatio";
        return await Get<EmbyItem>($"/Users/{Uri.EscapeDataString(UserId)}/Items/{Uri.EscapeDataString(id)}?Fields={fields}");
    }

    /// <summary>读取 Emby 真实返回的相似影片；不伪造推荐内容。</summary>
    public async Task<List<EmbyItem>> GetSimilarItems(string id, int limit = 12)
    {
        var query = HttpUtility.ParseQueryString("");
        query["UserId"] = UserId;
        query["Limit"] = limit.ToString();
        query["Fields"] = "Overview,ProductionYear,CommunityRating,RunTimeTicks,Genres,UserData,PrimaryImageAspectRatio";
        var result = await Get<EmbyItems>($"/Users/{Uri.EscapeDataString(UserId)}/Items/{Uri.EscapeDataString(id)}/Similar?{query}");
        return result.Items;
    }

    /// <summary>读取演职员头像；失败返回 null，由 UI 显示首字母占位。</summary>
    public async Task<byte[]?> GetPersonImageBytes(string personId, CancellationToken cancellationToken = default)
    {
        var path = $"/Items/{Uri.EscapeDataString(personId)}/Images/Primary?maxWidth=160&quality=85";
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (contentType == null || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return bytes.Length > 0 ? bytes : null;
    }

    // Fetch artwork with authenticated headers instead of placing the token in an image URL.
    public async Task<byte[]?> GetPrimaryImageBytes(string id, int maxWidth = 480, CancellationToken cancellationToken = default)
    {
        var path = $"/Items/{Uri.EscapeDataString(id)}/Images/Primary?maxWidth={maxWidth}&quality=90";
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;

        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (contentType == null || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            return null;

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return bytes.Length > 0 ? bytes : null;
    }

    public async Task<byte[]?> GetBackdropImageBytes(string id, string? parentBackdropId = null, CancellationToken cancellationToken = default)
    {
        var own = await GetImageBytes(id, "Backdrop", 1920, cancellationToken);
        if (own != null) return own;

        // 很多影片本身没有上传背景图，此时使用所属媒体库/剧集的背景图，
        // 避免首页横幅退化成一张竖版海报。
        if (!string.IsNullOrWhiteSpace(parentBackdropId) && parentBackdropId != id)
            return await GetImageBytes(parentBackdropId!, "Backdrop", 1920, cancellationToken);

        return null;
    }

    /// <summary>读取 Emby 中单独上传的艺术字 Logo；没有时返回 null，由 UI 用文字样式兜底。</summary>
    public async Task<byte[]?> GetLogoImageBytes(string id, CancellationToken cancellationToken = default) =>
        await GetImageBytes(id, "Logo", 600, cancellationToken);

    private async Task<byte[]?> GetImageBytes(string id, string imageType, int maxWidth, CancellationToken cancellationToken)
    {
        var path = $"/Items/{Uri.EscapeDataString(id)}/Images/{imageType}?maxWidth={maxWidth}&quality=85";
        var bytes = await FetchImageBytes(path, cancellationToken);
        if (bytes != null || string.IsNullOrWhiteSpace(Token)) return bytes;

        // 部分 Emby 版本会把图片请求重定向到不带认证头的地址，
        // 此时用 URL 上的 api_key 再试一次，避免宽幅背景误判为不存在。
        var queryPath = path + "&api_key=" + Uri.EscapeDataString(Token);
        return await FetchImageBytes(queryPath, cancellationToken);
    }

    private async Task<byte[]?> FetchImageBytes(string path, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (contentType == null || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return bytes.Length > 0 ? bytes : null;
    }

    public string StreamUrl(string id) =>
        $"{BaseUrl}/Videos/{Uri.EscapeDataString(id)}/stream?Static=true&api_key={Uri.EscapeDataString(Token)}";

    // Blu-ray ISO is delivered as the original file stream. VLC can open this
    // authenticated HTTP URL and perform Blu-ray playlist/navigation handling.
    // Do not request HLS transcoding here: it requires server-side transcoding
    // support and is not the playback path used by the user's working setup.
    public async Task<PlaybackTarget> GetPlaybackTargetAsync(string id)
    {
        using var itemJson = await Get<JsonDocument>(
            $"/Users/{Uri.EscapeDataString(UserId)}/Items/{Uri.EscapeDataString(id)}?Fields=Path,MediaSources");

        static bool IsIsoPath(string? value) => !string.IsNullOrWhiteSpace(value) &&
            value.Trim().TrimEnd('/').EndsWith(".iso", StringComparison.OrdinalIgnoreCase);

        var root = itemJson.RootElement;
        var isIso = root.TryGetProperty("Path", out var itemPath) &&
                    itemPath.ValueKind == JsonValueKind.String && IsIsoPath(itemPath.GetString());
        string? isoMediaSourceId = null;

        if (root.TryGetProperty("MediaSources", out var sources) && sources.ValueKind == JsonValueKind.Array)
        {
            foreach (var source in sources.EnumerateArray())
            {
                var path = source.TryGetProperty("Path", out var pathValue) && pathValue.ValueKind == JsonValueKind.String
                    ? pathValue.GetString() : null;
                var container = source.TryGetProperty("Container", out var containerValue) && containerValue.ValueKind == JsonValueKind.String
                    ? containerValue.GetString() : null;
                var videoType = source.TryGetProperty("VideoType", out var videoTypeValue) && videoTypeValue.ValueKind == JsonValueKind.String
                    ? videoTypeValue.GetString() : null;
                var sourceIsIso = IsIsoPath(path) ||
                    string.Equals(container, "iso", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(videoType, "iso", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(videoType, "bluray", StringComparison.OrdinalIgnoreCase);

                if (sourceIsIso)
                {
                    isIso = true;
                    if (source.TryGetProperty("Id", out var sourceId) && sourceId.ValueKind == JsonValueKind.String)
                        isoMediaSourceId = sourceId.GetString();
                    break;
                }
            }
        }

        if (!isIso) return new PlaybackTarget(StreamUrl(id), false);

        var query = HttpUtility.ParseQueryString(string.Empty);
        query["Static"] = "true";
        if (!string.IsNullOrWhiteSpace(isoMediaSourceId)) query["MediaSourceId"] = isoMediaSourceId;
        query["api_key"] = Token;
        query["DeviceId"] = DeviceId;
        var url = $"{BaseUrl}/Videos/{Uri.EscapeDataString(id)}/stream?{query}";
        return new PlaybackTarget(url, true);
    }

    private string MakeAuthenticatedUrl(string candidate)
    {
        var absolute = Uri.TryCreate(candidate, UriKind.Absolute, out var parsed)
            ? parsed!
            : new Uri(new Uri(BaseUrl.TrimEnd('/') + "/"), candidate.TrimStart('/'));
        var builder = new UriBuilder(absolute);
        var query = HttpUtility.ParseQueryString(builder.Query);
        if (string.IsNullOrEmpty(query["api_key"])) query["api_key"] = Token;
        builder.Query = query.ToString() ?? "";
        return builder.Uri.ToString();
    }

    public void Dispose() => http.Dispose();
}
