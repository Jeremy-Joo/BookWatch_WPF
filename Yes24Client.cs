using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace BookWatch;

/// <summary>
/// Yes24 검색/상세 페이지를 긁어 책 정보를 추출한다.
/// 서버사이드 렌더링(UTF-8)이라 HTML 정규식 파싱으로 충분.
/// </summary>
public class Yes24Client : IBookSource
{
    public string Name => "Yes24";

    private static readonly HttpClient Http = CreateClient();
    private readonly HttpClient _http;

    public Yes24Client(HttpClient? http = null) => _http = http ?? Http;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("BookWatch/1.0");
        return c;
    }

    private async Task<string> GetHtmlAsync(string url, CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.AbsolutePath.Equals("/Main/default.aspx", StringComparison.OrdinalIgnoreCase) == true)
            throw new InvalidOperationException("YES24가 요청한 도서 페이지 대신 메인 화면을 반환했습니다. 다시 조회해 주세요.");
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return Encoding.UTF8.GetString(bytes);
    }

    public async Task<List<Book>> SearchAsync(string keyword, int size = 24)
    {
        var url = $"https://www.yes24.com/product/search?query={Uri.EscapeDataString(keyword)}&size={size}";
        return ParseUnits(await GetHtmlAsync(url));
    }

    /// <summary>Yes24가 제공하는 최근 2개월 등록 신상품을 마지막 페이지까지 조회한다.</summary>
    public async Task<NewBooksResult> NewByCategoryAsync(Category cat,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var books = new List<Book>();
        var seen = new HashSet<string>();
        var lastPage = 1;
        // 정상 종료를 확인할 수 없으면 일부 결과를 전체인 것처럼 반환하지 않는다.
        const int maxPages = 200;
        for (var page = 1; page <= maxPages; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"{cat.Name}: {page}/{lastPage}페이지 조회 중 · {books.Count}권");
            var url = $"https://www.yes24.com/product/category/newproduct?categoryNumber={cat.Code}" +
                      $"&pageNumber={page}&pageSize=120&sortTp=03";
            var html = await GetHtmlAsync(url, cancellationToken);
            var listHtml = ExtractNewList(html);
            var items = ParseUnits(listHtml, productRows: true);
            var expected = Regex.Matches(listHtml, @"<li\b[^>]*\bdata-goods-no=""\d+""", RegexOptions.IgnoreCase).Count;
            if (items.Count != expected)
                throw new InvalidOperationException($"{cat.Name} {page}페이지의 도서 정보를 모두 읽지 못했습니다 ({items.Count}/{expected}권).");

            lastPage = Regex.Matches(html, @"changeNewProductParam\(this,\s*(\d+)\)")
                .Select(m => int.Parse(m.Groups[1].Value)).Append(page).Max();
            var added = 0;
            foreach (var book in items)
                if (seen.Add(book.GoodsId)) { books.Add(book); added++; }
            if ((items.Count > 0 && added == 0) || (items.Count == 0 && (page > 1 || lastPage > page)))
                throw new InvalidOperationException($"{cat.Name} {page}페이지가 비어 있거나 이전 페이지를 반복합니다. 다시 조회해 주세요.");
            if (page >= lastPage)
                return new NewBooksResult(books);
            await Task.Delay(150, cancellationToken);
        }
        throw new InvalidOperationException($"{cat.Name} 목록이 {maxPages}페이지를 초과하여 전체 조회를 완료하지 못했습니다.");
    }

    // 추천 영역에도 itemUnit이 있으므로 실제 신상품 목록만 추출한다. 내부의 중첩 ul도 처리한다.
    private static string ExtractNewList(string html)
    {
        var start = Regex.Match(html, @"<ul\b[^>]*\bid=""yesNewList""[^>]*>", RegexOptions.IgnoreCase);
        if (!start.Success)
            throw new InvalidOperationException("Yes24 신간 목록을 찾을 수 없습니다. 사이트 응답 또는 페이지 구조를 확인해 주세요.");
        var depth = 1;
        var contentStart = start.Index + start.Length;
        foreach (Match tag in Regex.Matches(html[contentStart..], @"</?ul\b[^>]*>", RegexOptions.IgnoreCase))
        {
            depth += tag.Value.StartsWith("</", StringComparison.Ordinal) ? -1 : 1;
            if (depth == 0) return html.Substring(contentStart, tag.Index);
        }
        throw new InvalidOperationException("Yes24 신간 목록 응답이 불완전합니다.");
    }

    // 검색·신간 페이지 공통: itemUnit 블록을 잘라 책 정보 추출 (goodsId 기준 중복 제거)
    private static List<Book> ParseUnits(string html, bool productRows = false)
    {
        var books = new List<Book>();
        var seen = new HashSet<string>();   // 사이드바 추천 등 중복(같은 goodsId) 제거
        var units = new List<(string Id, string Html)>();
        if (productRows)
        {
            // 펀딩 도서는 상품 링크 대신 캠페인 링크가 들어간다. 행의 ID를 기준으로 읽는다.
            var rows = Regex.Matches(html, @"<li\b[^>]*\bdata-goods-no=""(\d+)""[^>]*>", RegexOptions.IgnoreCase);
            for (var i = 0; i < rows.Count; i++)
            {
                var end = i + 1 < rows.Count ? rows[i + 1].Index : html.Length;
                units.Add((rows[i].Groups[1].Value, html[rows[i].Index..end]));
            }
        }
        else
        {
            foreach (var unit in html.Split(new[] { "class=\"itemUnit\"" }, StringSplitOptions.None).Skip(1))
                units.Add((Match(unit, @"/product/goods/(\d+)"), unit));
        }
        foreach (var (gid, u) in units)
        {
            if (string.IsNullOrEmpty(gid) || !seen.Add(gid)) continue;

            var title = StripToText(Match(u, @"class=""gd_name""[^>]*>(.*?)</a>", RegexOptions.Singleline), "");
            if (string.IsNullOrEmpty(title)) continue;

            var date = Decode(Match(u, @"info_date""[^>]*>\s*([^<]+)")).Trim();
            var link = Decode(Match(u, @"<a\b(?=[^>]*class=""gd_name"")[^>]*href=""([^""]+)"""));
            if (link.StartsWith('/')) link = "https://www.yes24.com" + link;
            books.Add(new Book
            {
                GoodsId = gid,
                Link = link,
                Title = title,
                Author = Decode(Match(u, @"info_auth""[^>]*>\s*(?:<a[^>]*>)?\s*([^<]+)")).Trim(),
                Publisher = Decode(Match(u, @"authPub info_pub""[^>]*>\s*(?:<a[^>]*>)?\s*([^<]+)")).Trim(),
                PubDate = date,
                PubOn = ParseDate(date),
                Price = Match(u, @"info_row info_price"".*?yes_b"">([\d,]+)", RegexOptions.Singleline),
                // 검색 결과에 eBook 판형 링크가 있으면 전자책 존재 (상세 조회 불필요)
                HasEbook = Regex.IsMatch(u, @"/product/goods/\d+""[^>]*>\s*(?:<[^>]+>\s*)*eBook"),
            });
        }
        return books;
    }

    public async Task<BookDetail> GetDetailAsync(string goodsId, CancellationToken cancellationToken = default)
    {
        var html = await GetHtmlAsync($"https://www.yes24.com/product/goods/{goodsId}", cancellationToken);
        return new BookDetail
        {
            Isbn13 = Match(html, """<meta\b(?=[^>]*\bproperty\s*=\s*["']books:isbn["'])[^>]*\bcontent\s*=\s*["']([0-9 -]+)["']""", RegexOptions.IgnoreCase),
            Description = StripToText(Section(html, "infoset_introduce"), "책소개"),
            Toc = StripToLines(Section(html, "infoset_toc"), "목차"),
            HasEbook = HasEbookEdition(html),
        };
    }

    // ── 상세 페이지 구획 추출: id="infoset_X" 부터 다음 infoset_ 까지 ──
    private static string Section(string html, string id)
    {
        var start = html.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);
        if (start < 0) return "";
        var next = html.IndexOf("id=\"infoset_", start + 10, StringComparison.Ordinal);
        return next > 0 ? html[start..next] : html[start..];
    }

    // 다른 판형(divFormatInfo)에 eBook이 있으면 전자책 판 존재
    private static bool HasEbookEdition(string html)
    {
        var i = html.IndexOf("id=\"divFormatInfo\"", StringComparison.Ordinal);
        if (i < 0) return false;
        var block = html.Substring(i, Math.Min(1500, html.Length - i));
        return block.Contains("eBook");
    }

    private static string StripToText(string chunk, string dropHeader)
    {
        var t = System.Net.WebUtility.HtmlDecode(Regex.Replace(chunk, @"<[^>]+>", " "));
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.StartsWith(dropHeader)) t = t[dropHeader.Length..].Trim();
        return t;
    }

    private static string StripToLines(string chunk, string dropHeader)
    {
        var t = System.Net.WebUtility.HtmlDecode(Regex.Replace(chunk, @"<[^>]+>", "\n"));
        t = Regex.Replace(t, @"[ \t]+", " ");
        t = Regex.Replace(t, @"\n\s*\n+", "\n").Trim();
        if (t.StartsWith(dropHeader)) t = t[dropHeader.Length..].Trim();
        return t;
    }

    private static string Match(string s, string pattern, RegexOptions opt = RegexOptions.None)
    {
        var m = Regex.Match(s, pattern, opt);
        return m.Success ? m.Groups[1].Value : "";
    }

    private static string Decode(string s) => System.Net.WebUtility.HtmlDecode(s ?? "");

    private static DateTime? ParseDate(string s)
    {
        var m = Regex.Match(s, @"(\d{4})\D+(\d{1,2})");
        return m.Success ? new DateTime(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), 1) : null;
    }
}
