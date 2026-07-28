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

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
        return c;
    }

    private static async Task<string> GetHtmlAsync(string url)
    {
        var bytes = await Http.GetByteArrayAsync(url);
        return Encoding.UTF8.GetString(bytes);
    }

    public async Task<List<Book>> SearchAsync(string keyword, int size = 24)
    {
        var url = $"https://www.yes24.com/product/search?query={Uri.EscapeDataString(keyword)}&size={size}";
        return ParseUnits(await GetHtmlAsync(url));
    }

    /// <summary>카테고리 대분류의 신간 목록. 검색 페이지와 동일한 itemUnit 구조라 파서 재사용.</summary>
    public async Task<List<Book>> NewByCategoryAsync(Category cat, int size = 24)
    {
        var url = $"https://www.yes24.com/product/category/newproduct?categoryNumber={cat.Code}&pageNumber=1&pageSize={size}";
        return ParseUnits(await GetHtmlAsync(url));
    }

    // 검색·신간 페이지 공통: itemUnit 블록을 잘라 책 정보 추출 (goodsId 기준 중복 제거)
    private static List<Book> ParseUnits(string html)
    {
        var books = new List<Book>();
        var seen = new HashSet<string>();   // 사이드바 추천 등 중복(같은 goodsId) 제거
        var units = html.Split(new[] { "class=\"itemUnit\"" }, StringSplitOptions.None);
        for (var i = 1; i < units.Length; i++)
        {
            var u = units[i];
            var gid = Match(u, @"/product/goods/(\d+)");
            if (string.IsNullOrEmpty(gid) || !seen.Add(gid)) continue;

            var title = Decode(Match(u, @"class=""gd_name""[^>]*>([^<]+)"));
            if (string.IsNullOrEmpty(title)) continue;

            var date = Decode(Match(u, @"info_date""[^>]*>\s*([^<]+)")).Trim();
            books.Add(new Book
            {
                GoodsId = gid,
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

    public async Task<BookDetail> GetDetailAsync(string goodsId)
    {
        var html = await GetHtmlAsync($"https://www.yes24.com/product/goods/{goodsId}");
        return new BookDetail
        {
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
