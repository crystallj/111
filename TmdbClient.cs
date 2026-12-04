using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Web;

namespace CrystalPlayer;

/// <summary>
/// TMDB 图片补全：当 Emby 没有 fanart/clearlogo 时，按片名和年份从 TMDB 获取。
/// API Key 由用户在设置中填写，为空时全部方法静默返回 null。
/// </summary>
public sealed class TmdbClient : IDisposable
{
    private readonly HttpClient http = new();
    private readonly string apiKey;
    private readonly bool isV4Token;

    public TmdbClient(string? apiKey)
    {
        this.apiKey = apiKey?.Trim() ?? "";
        // TMDB 官网提供两种凭据：32 位 v3 api_key 和 eyJ 开头的 v4 Read Access Token。
        // 两种都支持，避免用户复制 v4 Token 后一直请求失败。
        isV4Token = this.apiKey.StartsWith("eyJ", StringComparison.Ordinal);
        if (this.apiKey.Length > 0)
        {
            http.Timeout = TimeSpan.FromSeconds(20);
        }
    }

    private HttpRequestMessage CreateRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (isV4Token)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        return request;
    }

    private async Task<string?> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(url);
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public bool Configured => apiKey.Length > 0;

    public async Task<TmdbArtwork?> GetArtworkAsync(string title, int? year, CancellationToken cancellationToken = default)
    {
        if (!Configured || string.IsNullOrWhiteSpace(title)) return null;
        try
        {
            var cleanTitle = title.Trim();
            // 中文片名必须带 language=zh-CN，否则 TMDB 只用英文别名匹配，几乎必然搜不到。
            var candidates = new List<(int Id, string Type)>();

            async Task SearchAsync(string type, bool withYear)
            {
                var query = HttpUtility.ParseQueryString("");
                if (!isV4Token) query["api_key"] = apiKey;
                query["query"] = cleanTitle;
                query["include_adult"] = "false";
                query["language"] = "zh-CN";
                if (withYear && year.HasValue)
                    query[type == "tv" ? "first_air_date_year" : "year"] = year.Value.ToString();
                var json = await GetJsonAsync($"https://api.themoviedb.org/3/search/{type}?{query}", cancellationToken);
                var result = json == null ? null : JsonSerializer.Deserialize<TmdbSearch>(json, JsonOptions);
                if (result?.Results != null)
                    foreach (var item in result.Results.Where(x => x.Id > 0).Take(5))
                        candidates.Add((item.Id, type));
            }

            // 先电影后剧集；先带年份精确匹配，搜不到再去掉年份放宽。
            await SearchAsync("movie", true);
            await SearchAsync("tv", true);
            if (candidates.Count == 0)
            {
                await SearchAsync("movie", false);
                await SearchAsync("tv", false);
            }

            // 遍历候选，直到找到真正带 backdrop 或 logo 的条目。
            foreach (var (id, type) in candidates.DistinctBy(x => x.Id))
            {
                var imagesQuery = HttpUtility.ParseQueryString("");
                if (!isV4Token) imagesQuery["api_key"] = apiKey;
                // 中文剧集的 clearlogo/fanart 常是 zh 语言，必须一起请求。
                imagesQuery["include_image_language"] = "zh,en,null";
                var imagesJson = await GetJsonAsync(
                    $"https://api.themoviedb.org/3/{type}/{id}/images?{imagesQuery}", cancellationToken);
                if (imagesJson == null) continue;
                var images = JsonSerializer.Deserialize<TmdbImages>(imagesJson, JsonOptions);
                // 选分辨率最大的图，避免取到小图拉伸后发虚。
                var backdrop = images?.Backdrops?
                    .OrderByDescending(x => (x.Width ?? 0) * (x.Height ?? 0))
                    .FirstOrDefault()?.FilePath;
                var logo = images?.Logos?
                    .OrderByDescending(x => (x.Width ?? 0) * (x.Height ?? 0))
                    .FirstOrDefault()?.FilePath;
                if (!string.IsNullOrWhiteSpace(backdrop) || !string.IsNullOrWhiteSpace(logo))
                    return new TmdbArtwork(backdrop, logo);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<byte[]?> DownloadAsync(string filePath, string size, CancellationToken cancellationToken = default)
    {
        if (!Configured || string.IsNullOrWhiteSpace(filePath)) return null;
        try
        {
            return await http.GetByteArrayAsync(
                $"https://image.tmdb.org/t/p/{size}{filePath}", cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public void Dispose() => http.Dispose();
}

public sealed record TmdbArtwork(string? BackdropPath, string? LogoPath);

public sealed class TmdbSearch
{
    public List<TmdbMovie>? Results { get; set; }
}

public sealed class TmdbMovie
{
    public int Id { get; set; }
}

public sealed class TmdbImages
{
    public List<TmdbImage>? Backdrops { get; set; }
    public List<TmdbImage>? Logos { get; set; }
}

public sealed class TmdbImage
{
    public string? FilePath { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
}
