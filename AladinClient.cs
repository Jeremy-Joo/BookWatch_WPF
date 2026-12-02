using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BookWatch;

/// <summary>
/// 알라딘 OpenAPI 클라이언트 (공식 API, JSON). TTB 키 필요(무료).
///  - ItemSearch : 키워드 검색
///  - ItemList + ItemNewAll + CategoryId : 분류별 신간 (API 상한 200권)
///  - ItemLookUp + OptResult=Toc,Story,ebookList : 목차·책소개·전자책 유무
/// </summary>
public class AladinClient : IBookSource
{
    public string Name => "알라딘";

    private const string Base = "https://www.aladin.co.kr/ttb/api/";
    private const string Ver = "20131101";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly string _key;
    private readonly HttpClient _http;

    public AladinClient(string ttbKey, HttpClient? http = null)
    {
        _key = ttbKey;
        _http = http ?? Http;
    }

    private string Q(string s) => Uri.EscapeDataString(s);

    private async Task<JsonElement> GetAsync(string url, CancellationToken cancellationToken = default)
    {
        var json = await _http.GetStringAsync(url, cancellationToken);
        using var doc = JsonDocument.Parse(json);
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

    public async Task<NewBooksResult> NewByCategoryAsync(Category cat,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (cat.AladinId <= 0) throw new ArgumentException("알라딘 분류 ID가 필요합니다.", nameof(cat));
        var books = new List<Book>();
        var seen = new HashSet<string>();
        // 공식 상품 리스트 API: 페이지당 50개, 총 200개까지만 조회 가능.
        const int pageSize = 50;
        for (var page = 1; page <= 4; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"{cat.Name}: {page}페이지 조회 중 · {books.Count}권");
            var url = $"{Base}ItemList.aspx?ttbkey={Q(_key)}&QueryType=ItemNewAll&CategoryId={cat.AladinId}" +
                      $"&MaxResults={pageSize}&start={page}&SearchTarget=Book&output=js&Version={Ver}&OptResult=ebookList";
            var root = await GetAsync(url, cancellationToken);
            if (!root.TryGetProperty("item", out var items) || items.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty("totalResults", out var totalElement) || !totalElement.TryGetInt32(out var total))
                throw new InvalidOperationException("알라딘 신간 목록 응답을 읽지 못했습니다.");
            var batch = ParseList(root);
            var added = 0;
            foreach (var book in batch)
                if (seen.Add(book.GoodsId)) { books.Add(book); added++; }
            if ((batch.Count > 0 && added == 0) || (batch.Count == 0 && (page - 1) * pageSize < Math.Min(total, 200)))
                throw new InvalidOperationException("알라딘 신간 페이지가 비어 있거나 이전 페이지를 반복합니다.");
            if (page * pageSize >= Math.Min(total, 200))
                return new NewBooksResult(books, total > 200 || books.Count == 200
                    ? $"{cat.Name}: API 조회 상한 200권에 도달했습니다. 전체 신간이 아닐 수 있습니다." : "");
        }
        throw new InvalidOperationException("알라딘 신간 조회를 완료하지 못했습니다.");
    }

    public async Task<BookDetail> GetDetailAsync(string itemId, CancellationToken cancellationToken = default)
    {
        var url = $"{Base}ItemLookUp.aspx?ttbkey={_key}&itemIdType=ItemId&ItemId={itemId}" +
                  $"&output=js&Version={Ver}&OptResult=Toc,Story,ebookList";
        var root = await GetAsync(url, cancellationToken);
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
            Isbn13 = Str(it, "isbn13"),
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
                HasEbook = Str(it, "mallType") == "EBOOK" ||
                    (it.TryGetProperty("subInfo", out var sub) && sub.ValueKind == JsonValueKind.Object &&
                     sub.TryGetProperty("ebookList", out var ebooks) && ebooks.ValueKind == JsonValueKind.Array && ebooks.GetArrayLength() > 0),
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
