using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BookWatch;

Console.OutputEncoding = Encoding.UTF8;
var it = Categories.All.Single(c => c.Name == "IT 모바일");
if (args.FirstOrDefault() == "--live")
{
    // Opt-in integration check: public pages only; no user settings or API keys read.
    var folder = Path.GetFullPath(args.ElementAtOrDefault(1) ?? "live-results");
    Directory.CreateDirectory(folder);
    var reports = new List<object>();
    using var handler = new RecordingHandler(folder);
    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
    var client = new Yes24Client(http);
    foreach (var category in Categories.All.OrderBy(c => c == it ? 0 : 1))
    {
        handler.Ids.Clear();
        handler.Pages = 0;
        var result = await client.NewByCategoryAsync(category);
        Check(handler.Ids.SetEquals(result.Books.Select(b => b.GoodsId)), "live HTML product IDs match returned books");
        Check(result.Books.Count == result.Books.Select(b => b.GoodsId).Distinct().Count(), "no duplicates");
        var matches = result.Books.Where(b => Regex.IsMatch(b.Title, @"파이썬|python|C#|C＃|씨샵", RegexOptions.IgnoreCase))
            .Select(b => new { b.GoodsId, b.Title, b.PubDate }).ToList();
        var row = new { category.Name, category.Code, Count = result.Books.Count, handler.Pages, Matches = matches };
        reports.Add(row);
        Console.WriteLine(JsonSerializer.Serialize(row, JsonOptions()));
        await File.WriteAllTextAsync(Path.Combine(folder, category.Code + "-books.json"), JsonSerializer.Serialize(result.Books, JsonOptions()));
        await File.WriteAllTextAsync(Path.Combine(folder, "summary.json"), JsonSerializer.Serialize(reports, JsonOptions()));
    }
    return;
}

var passed = 0;
await Test("Yes24 reads later pages, excludes recommendations, keeps different editions", async () =>
{
    using var handler = new FakeHandler((uri, _) =>
    {
        Check(uri.Query.Contains("sortTp=03") && uri.Query.Contains("pageSize=120"), "newest ordering and supported page size");
        return Task.FromResult(Page(PageNumber(uri) == 1
            ? Unit("1", "동일 제목")
            : Unit("1", "동일 제목") + Unit("2", "파이썬") + Unit("3", "C#") + Unit("4", "동일 제목"), 2));
    });
    var result = await new Yes24Client(new HttpClient(handler)).NewByCategoryAsync(it);
    Check(handler.Calls == 2 && result.Books.Count == 4, "all pages and ID deduplication");
    Check(result.Books.Any(b => b.Title == "C#") && result.Books.All(b => b.GoodsId != "999"), "C# recovered and recommendation excluded");
});
await Test("Yes24 traverses beyond a pagination block", async () =>
{
    using var handler = new FakeHandler((uri, _) => Task.FromResult(Page(Unit(PageNumber(uri).ToString(), "책"), PageNumber(uri) <= 10 ? 11 : 12)));
    var result = await new Yes24Client(new HttpClient(handler)).NewByCategoryAsync(it);
    Check(result.Books.Count == 12 && handler.Calls == 12, "all pagination blocks");
});
await Test("Yes24 valid empty category", async () =>
{
    using var handler = new FakeHandler((_, _) => Task.FromResult(Page("", 1)));
    Check((await new Yes24Client(new HttpClient(handler)).NewByCategoryAsync(it)).Books.Count == 0, "empty result");
});
await Test("Yes24 funding books keep row IDs and campaign links", async () =>
{
    var html = Page(Unit("10", "<strong>펀딩</strong> 도서").Replace("/product/goods/10", "https://www.yes24.com/campaign/funding?EventNo=1"), 1);
    using var handler = new FakeHandler((_, _) => Task.FromResult(html));
    var book = (await new Yes24Client(new HttpClient(handler)).NewByCategoryAsync(it)).Books.Single();
    Check(book.GoodsId == "10" && book.Title == "펀딩 도서" && book.Url.Contains("campaign/funding"), "funding listing retained");
});
await Test("Yes24 broken markup, partial parse, repeated or empty later page fail visibly", async () =>
{
    foreach (var body in new[] { "<html>temporary error</html>", Page(Unit("1", ""), 1), Page(Unit("1", "책"), 2) })
    {
        using var handler = new FakeHandler((_, _) => Task.FromResult(body));
        await Throws<InvalidOperationException>(() => new Yes24Client(new HttpClient(handler)).NewByCategoryAsync(it));
    }
    using var empty = new FakeHandler((uri, _) => Task.FromResult(Page(PageNumber(uri) == 1 ? Unit("1", "책") : "", 2)));
    await Throws<InvalidOperationException>(() => new Yes24Client(new HttpClient(empty)).NewByCategoryAsync(it));
});
await Test("Yes24 cancellation interrupts an in-flight page", async () =>
{
    using var cancel = new CancellationTokenSource();
    using var handler = new FakeHandler(async (_, token) => { cancel.Cancel(); await Task.Delay(10000, token); return ""; });
    await Throws<OperationCanceledException>(() => new Yes24Client(new HttpClient(handler)).NewByCategoryAsync(it, cancellationToken: cancel.Token));
    Check(handler.Calls == 1, "no extra request after cancellation");
});
await Test("Aladin uses actual category IDs and paginates within the 200-item API limit", async () =>
{
    using var handler = new FakeHandler((uri, _) =>
    {
        Check(uri.AbsolutePath.EndsWith("ItemList.aspx") && uri.Query.Contains("QueryType=ItemNewAll") && uri.Query.Contains("CategoryId=351"), "real category list endpoint");
        Check(!uri.Query.Contains("&Query="), "no category-name keyword query");
        var page = int.Parse(Regex.Match(uri.Query, @"start=(\d+)").Groups[1].Value);
        return Task.FromResult(JsonSerializer.Serialize(new { totalResults = 350, item = Enumerable.Range((page - 1) * 50 + 1, 50)
            .Select(id => new { itemId = id, title = "책 " + id, pubDate = "2026-10-01", subInfo = new { ebookList = new[] { new { itemId = 9999 } } } }) }));
    });
    var result = await new AladinClient("test-key", new HttpClient(handler)).NewByCategoryAsync(it);
    Check(handler.Calls == 4 && result.Books.Count == 200 && result.Notice.Contains("200"), "explicit API coverage limit");
    Check(result.Books.All(b => b.HasEbook), "ebook availability from official list metadata");
});
await Test("Aladin errors and malformed responses are not empty success", async () =>
{
    foreach (var body in new[] { "{\"errorCode\":1,\"errorMessage\":\"test failure\"}", "{}", "{\"totalResults\":2,\"item\":[]}" })
    {
        using var handler = new FakeHandler((_, _) => Task.FromResult(body));
        await Throws<Exception>(() => new AladinClient("test-key", new HttpClient(handler)).NewByCategoryAsync(it));
    }
});
Check(Categories.All.All(c => c.AladinId > 0) && Categories.All.Select(c => c.AladinId).Distinct().Count() == 10, "all category mappings");
Console.WriteLine($"PASS: {passed} regression scenarios + all 10 category mappings");

async Task Test(string name, Func<Task> action) { await action(); passed++; Console.WriteLine("PASS: " + name); }
static void Check(bool condition, string message) { if (!condition) throw new Exception("FAILED: " + message); }
static async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
static int PageNumber(Uri uri) => int.Parse(Regex.Match(uri.Query, @"pageNumber=(\d+)").Groups[1].Value);
static string Unit(string id, string title) => $"<li data-goods-no=\"{id}\"><div class=\"itemUnit\"><a class=\"gd_name\" href=\"/product/goods/{id}\">{title}</a><span class=\"authPub info_date\">2026년 10월</span><ul><li>nested metadata</li></ul></div></li>";
static string Page(string units, int last) => Unit("999", "추천 도서") + $"<ul id=\"yesNewList\">{units}</ul><a onclick=\"changeNewProductParam(this, {last});\">맨끝</a>" + Unit("998", "하단 추천");
static JsonSerializerOptions JsonOptions() => new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

sealed class FakeHandler(Func<Uri, CancellationToken, Task<string>> response) : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(await response(request.RequestUri!, cancellationToken), Encoding.UTF8) };
    }
}

sealed class RecordingHandler(string folder) : DelegatingHandler(new HttpClientHandler())
{
    public HashSet<string> Ids { get; } = new();
    public int Pages { get; set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        var html = await response.Content.ReadAsStringAsync(cancellationToken);
        var uri = request.RequestUri!;
        var cat = Regex.Match(uri.Query, @"categoryNumber=(\d+)").Groups[1].Value;
        var page = Regex.Match(uri.Query, @"pageNumber=(\d+)").Groups[1].Value;
        await File.WriteAllTextAsync(Path.Combine(folder, $"{cat}-page-{page}.html"), html, cancellationToken);
        foreach (Match id in Regex.Matches(html, @"<li\b[^>]*\bdata-goods-no=""(\d+)""")) Ids.Add(id.Groups[1].Value);
        Pages++;
        return response;
    }
}
