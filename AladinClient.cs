using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BookWatch;

/// <summary>
/// 알라딘 OpenAPI 클라이언트 (공식 API, JSON). TTB 키 필요(무료).
///  - ItemSearch : 키워드 검색
///  - ItemSearch + Sort=PublishTime : 분류명으로 최신순(신간) 대체 (CID 불확실성 회피)
///  - ItemLookUp + OptResult=Toc,Story,ebookList : 목차·책소개·전자책 유무
/// </summary>
public class AladinClient : IBookSource
{
    public string Name => "알라딘";

    private const string Base = "https://www.aladin.co.kr/ttb/api/";
    private const string Ver = "20131101";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly string _key;

    public AladinClient(string ttbKey) => _key = ttbKey;

    private string Q(string s) => Uri.EscapeDataString(s);

    private async Task<JsonElement> GetAsync(string url)
    {
        var json = await Http.GetStringAsync(url);
        var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("errorCode", out var ec) && ec.GetInt32() != 0)
            throw new Exception("알라딘 API: " + root.GetProperty("errorMessage").GetString());
        return root.Clone();
    }

    public async Task<List<Book>> SearchAsync(string keyword, int size = 24)
    {
        var url = $"{Base}ItemSearch.aspx?ttbkey={_key}&Query={Q(keyword)}&QueryType=Keyword" +
                  $"&MaxResults={size}&start=1&SearchTarget=Book&output=js&Version={Ver}";
        return ParseList(await GetAsync(url));
    }

    public async Task<List<Book>> NewByCategoryAsync(Category cat, int size = 24)
    {
        // 분류명을 키워드로, 출판일 최신순 → 신간 근사(정확한 CID 없이 동작)
        var url = $"{Base}ItemSearch.aspx?ttbkey={_key}&Query={Q(cat.Name)}&QueryType=Keyword" +
                  $"&Sort=PublishTime&MaxResults={size}&start=1&SearchTarget=Book&output=js&Version={Ver}";
        return ParseList(await GetAsync(url));
    }

    public async Task<BookDetail> GetDetailAsync(string itemId)
    {
        var url = $"{Base}ItemLookUp.aspx?ttbkey={_key}&itemIdType=ItemId&ItemId={itemId}" +
                  $"&output=js&Version={Ver}&OptResult=Toc,Story,ebookList";
        var root = await GetAsync(url);
        if (!root.TryGetProperty("item", out var items) || items.GetArrayLength() == 0)
            return new BookDetail();
        var it = items[0];
        var sub = it.TryGetProperty("subInfo", out var s) ? s : default;

        string desc = Str(it, "description");
        if (sub.ValueKind == JsonValueKind.Object)
        {
            var story = Str(sub, "story");
            if (!string.IsNullOrWhiteSpace(story)) desc = story;
        }
        var toc = sub.ValueKind == JsonValueKind.Object ? Str(sub, "toc") : "";
        bool ebook = sub.ValueKind == JsonValueKind.Object &&
                     sub.TryGetProperty("ebookList", out var el) &&
                     el.ValueKind == JsonValueKind.Array && el.GetArrayLength() > 0;

        return new BookDetail
        {
            Description = StripText(desc),
            Toc = StripLines(toc),
            HasEbook = ebook,
        };
    }

    private static List<Book> ParseList(JsonElement root)
    {
        var books = new List<Book>();
        if (!root.TryGetProperty("item", out var items) || items.ValueKind != JsonValueKind.Array)
            return books;
        foreach (var it in items.EnumerateArray())
        {
            var date = Str(it, "pubDate");           // "2023-06-15"
            books.Add(new Book
            {
                GoodsId = Str(it, "itemId"),
                Title = Str(it, "title"),
                Author = Str(it, "author"),
                Publisher = Str(it, "publisher"),
                PubDate = date,
                PubOn = ParseDate(date),
                Price = Str(it, "priceSales"),
                Link = Str(it, "link"),
                HasEbook = Str(it, "mallType") == "EBOOK",   // 검색결과 판형 힌트(상세에서 확정)
            });
        }
        return books;
    }

    private static string Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.ToString(),
            _ => "",
        };
    }

    private static DateTime? ParseDate(string s)
    {
        var m = Regex.Match(s, @"(\d{4})\D+(\d{1,2})");
        return m.Success ? new DateTime(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), 1) : null;
    }

    private static string StripText(string html)
    {
        var t = System.Net.WebUtility.HtmlDecode(Regex.Replace(html ?? "", @"<[^>]+>", " "));
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    private static string StripLines(string html)
    {
        var t = System.Net.WebUtility.HtmlDecode(Regex.Replace(html ?? "", @"<[^>]+>", "\n"));
        t = Regex.Replace(t, @"[ \t]+", " ");
        return Regex.Replace(t, @"\n\s*\n+", "\n").Trim();
    }
}
