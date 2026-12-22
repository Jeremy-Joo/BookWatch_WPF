using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace BookWatch;

internal record LibraryQuery(string Text, string Branch = "ALL", string Subject = "", string Sort = "SCORE", string Order = "ASC", string Form = "MO",
    int? FromYear = null, int? ToYear = null, int? FromMonth = null, int? ToMonth = null)
{
    /// <summary>등록월(yyyyMM) 범위. 사이트가 지원하지 않아 받은 목록에서 거른다.</summary>
    public bool HasMonths => FromMonth != null || ToMonth != null;
    public string MonthLabel => FromMonth == ToMonth ? Month(FromMonth) : $"{Month(FromMonth)}~{Month(ToMonth)}";
    private static string Month(int? month) => month is int m ? $"{m / 100}-{m % 100:00}" : "";
    public bool HasYears => FromYear != null || ToYear != null;
    public string YearLabel => FromYear == ToYear ? $"{FromYear}년" : $"{FromYear}{(FromYear == null ? "" : "년")}~{ToYear}{(ToYear == null ? "" : "년")}";
}
internal record LibraryEdition(string Title, string Author, string Publisher, string Year, string Isbn, string Key, string Form)
{
    public string Url => "https://lib.anyang.go.kr/intro/menu/10004/program/30002/searchResultDetail.do?" +
        $"speciesKey={Uri.EscapeDataString(Key)}&isbn={Uri.EscapeDataString(Isbn)}&pubFormCode={Uri.EscapeDataString(Form)}";
    public int? YearNumber { get; } = Regex.Match(Year, "[0-9]{4}") is { Success: true } m ? int.Parse(m.Value) : null;
}
internal record LibraryCopy(string Branch, string State, string Room, string Shelf, string Due, string Registration, string Code = "")
{
    public bool Available => State.Split('·')[0].Trim().Replace(" ", "") == "대출가능";
}
/// <param name="Index">검색 결과에서 책의 순서</param>
/// <param name="Part">같은 책 안에서 소장본의 순서</param>
internal record LibraryRow(int Index, int Part, LibraryEdition Edition, LibraryCopy Copy, AnyangRegistrations Registrations)
{
    public List<int> RegisteredDates => Registrations.Find(Copy.Code, Edition.Isbn);
    public string Registered => string.Join(", ", RegisteredDates.Select(AnyangRegistrations.Label));
}
internal record LibraryPage(List<LibraryEdition> Books, int? Total, int Last);

internal sealed class AnyangLibraryClient
{
    private const string Host = "https://lib.anyang.go.kr";
    internal const int PageSize = 10;
    /// <summary>전체 조회용. 사이트가 한 번에 500건을 정상 응답하는 것을 확인했다(2026-12-22).</summary>
    internal const int BulkPageSize = 500;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly HttpClient _http;
    public AnyangLibraryClient(HttpClient? http = null) => _http = http ?? Http;

    public static readonly Dictionary<string, string> Branches = new()
    {
        ["ALL"] = "전체 지점",
        ["MA"] = "석수도서관",
        ["MI"] = "만안도서관",
        ["MH"] = "삼덕도서관",
        ["ME"] = "박달도서관",
        ["MB"] = "평촌도서관",
        ["MG"] = "관양도서관",
        ["MC"] = "비산도서관",
        ["MD"] = "호계도서관",
        ["MJ"] = "안양어린이도서관",
        ["MF"] = "벌말도서관",
        ["MO"] = "큰샘어린이도서관",
        ["MK"] = "안양역스마트도서관",
        ["ML"] = "동안구청스마트도서관",
        ["MM"] = "범계스마트도서관",
        ["MN"] = "인덕원역스마트도서관"
    };

    private async Task<HtmlNode> FetchAsync(string path, Dictionary<string, string> fields, CancellationToken ct)
    {
        string query = string.Join("&", fields.Select(f => $"{f.Key}={Uri.EscapeDataString(f.Value)}"));
        var html = await _http.GetStringAsync($"{Host}{path}?{query}", ct);
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return doc.DocumentNode;
    }

    private static string Clean(HtmlNode? node) =>
        Regex.Replace(WebUtility.HtmlDecode(node?.InnerText ?? ""), @"\s+", " ").Trim();
    internal static string Isbn13(string text)
    {
        string digits = Regex.Replace(text, @"[\s-]", "");
        if (!Regex.IsMatch(digits, @"^97[89][0-9]{10}$")) return "";
        int sum = 0;
        for (int i = 0; i < digits.Length; i++) sum += (digits[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return sum % 10 == 0 ? digits : "";
    }

    internal async Task<LibraryPage> SearchAsync(LibraryQuery query, int page, CancellationToken ct, int pageSize = PageSize)
    {
        var fields = new Dictionary<string, string>
        {
            ["currentPageNo"] = page.ToString(),
            ["searchDisplay"] = pageSize.ToString(),
            ["searchPubFormCode"] = query.Form,
            ["searchArticle"] = query.Sort,
            ["searchOrder"] = query.Order,
            [query.Branch == "ALL" ? "searchManageCode" : "searchManageCodeArr"] = query.Branch
        };
        string path;
        if (query.Subject.Length != 0)
        {
            // 주제별 결과 페이지는 발행년 조건을 무시한다. 사이트의 결과 내 검색이 쓰는 주소로 보내야 걸러진다.
            path = query.HasYears ? "/search/include/aggsBookList.do" : "/intro/menu/10005/program/30003/searchKdcResultList.do";
            fields["searchClassNoCode"] = query.Subject;
        }
        else
        {
            path = "/intro/menu/10004/program/30002/searchResultList.do";
            fields["searchType"] = "DETAIL";
            fields["searchAdvContentsTypeArr"] = query.Form switch { "MM" => "멀티미디어", "SE" => "연속간행물", _ => "단행본" };
            string isbn = Isbn13(query.Text);
            if (isbn.Length != 0) fields["searchAdvIsbn"] = isbn;
            else fields["searchAdvSearchKeywordA"] = query.Text;
        }
        if (query.HasYears)
        {
            // 한쪽이 비면 사이트가 오류 페이지를 돌려주므로 항상 양쪽을 채운다.
            string group = query.Subject.Length != 0 ? "Aggs" : "Adv";
            fields[$"search{group}FromPubYear"] = (query.FromYear ?? 1000).ToString();
            fields[$"search{group}ToPubYear"] = (query.ToYear ?? 9999).ToString();
        }
        var root = await FetchAsync(path, fields, ct);
        // 주제별 검색은 건수를 스크립트로 채운다.
        var counter = root.SelectSingleNode("//*[@id='totalCnt']");
        var scripted = Regex.Match(root.InnerHtml, @"\$\('#totalCnt'\)\.text\('([\d,]+)'\)");
        if (counter == null && !scripted.Success) throw new InvalidDataException("도서관 검색 응답을 읽지 못했습니다.");
        string count = Clean(counter);
        if (count.Length == 0) count = scripted.Groups[1].Value;
        int? total = int.TryParse(count.Replace(",", ""), out int n) ? n : null;
        int last = total.HasValue ? Math.Max(1, (total.Value + pageSize - 1) / pageSize) : page;
        foreach (var a in root.SelectNodes("//*[contains(concat(' ',normalize-space(@class),' '),' paging ')]//a[@href]") ?? Enumerable.Empty<HtmlNode>())
        {
            var m = Regex.Match(a.GetAttributeValue("href", ""), @"fn(?:Aggs)?List\((\d+)\)");
            if (m.Success) last = Math.Max(last, int.Parse(m.Groups[1].Value));
        }
        List<LibraryEdition> books = [];
        foreach (var item in root.Descendants("div").Where(d => d.HasClass("bookData")))
        {
            var link = item.Descendants("a").FirstOrDefault(a => a.HasClass("book_name") && a.HasClass("kor"));
            var m = Regex.Match(link?.GetAttributeValue("onclick", "") ?? "", @"fnDetail\('([^']+)',\s*'([^']*)',\s*'([^']+)'\)");
            if (!m.Success) throw new InvalidDataException("도서 상세정보 연결을 읽지 못했습니다.");
            var meta = new Dictionary<string, string>();
            foreach (var li in item.Descendants("li").Where(x => !x.HasClass("han")))
                if (li.SelectSingleNode("./span") is HtmlNode label && Clean(li).Split(':', 2) is [_, var value])
                    meta[Clean(label)] = value.Trim(' ', ',');
            books.Add(new(Clean(link), meta.GetValueOrDefault("저자", ""), meta.GetValueOrDefault("발행처", ""),
                meta.GetValueOrDefault("발행년도", ""), m.Groups[2].Value, m.Groups[1].Value, m.Groups[3].Value));
        }
        if (total > 0 && books.Count == 0 && page <= last)
            throw new InvalidDataException("도서관 결과 목록이 비어 있습니다. 다시 조회하세요.");
        return new(books, total, last);
    }

    internal async Task<List<LibraryCopy>> CopiesAsync(LibraryEdition book, string branch, CancellationToken ct)
    {
        var path = book.Form == "SE" ? "/search/include/collectionSerialList.do" : "/search/include/collectionBookList.do";
        var root = await FetchAsync(path, new() { ["speciesKey"] = book.Key, ["pubFormCode"] = book.Form }, ct);
        var table = root.Descendants("div").FirstOrDefault(d => d.HasClass("thisBook-libraryList"))?.Descendants("table").FirstOrDefault()
            ?? throw new InvalidDataException("소장정보 표를 읽지 못했습니다.");
        var headers = table.SelectNodes(".//thead//th")?.Select(Clean).ToList() ?? [];
        string stateHeader = book.Form == "SE" ? "구독상태" : "대출상태";
        string[] required = ["도서관", stateHeader, "자료실", "청구기호"];
        if (required.Except(headers).Any()) throw new InvalidDataException("소장정보 표의 항목이 변경되었습니다.");
        List<LibraryCopy> copies = [];
        foreach (var row in table.SelectNodes(".//tbody/tr") ?? Enumerable.Empty<HtmlNode>())
        {
            var cells = row.Elements("td").ToList();
            if (cells.Count == 1 && Clean(cells[0]).Contains("없")) continue;
            if (cells.Count != headers.Count) throw new InvalidDataException("소장정보 행을 읽지 못했습니다.");
            foreach (var hidden in row.Descendants().Where(x => x.HasClass("blind") || x.HasClass("print")).ToList()) hidden.Remove();
            var values = headers.Zip(cells).ToDictionary(pair => pair.First, pair => Clean(pair.Second));
            if (branch != "ALL" && !row.HasClass(branch) && values["도서관"] != Branches[branch]) continue;
            var state = cells[headers.IndexOf(stateHeader)];
            var parts = state.Descendants().OfType<HtmlTextNode>().Select(Clean).Where(s => s.Length > 0);
            string status = string.Join(" · ", parts);
            if (status.Length == 0) status = "상태 미제공";
            else if (book.Form == "SE") status = "구독 · " + status;
            copies.Add(new(values["도서관"], status, values["자료실"], values["청구기호"],
                values.GetValueOrDefault("반납예정일", ""), values.GetValueOrDefault("등록번호", ""),
                row.GetClasses().FirstOrDefault(Branches.ContainsKey) ?? ""));
        }
        return copies;
    }

    internal async Task<List<LibraryCopy>> FindIsbnAsync(string isbn, CancellationToken ct, string branch = "ALL")
    {
        List<LibraryCopy> copies = [];
        var seen = new HashSet<string>();
        for (int page = 1; ; page++)
        {
            var result = await SearchAsync(new(isbn, branch), page, ct);
            foreach (var b in result.Books.Where(b => Isbn13(b.Isbn) == isbn && seen.Add(b.Key)))
                copies.AddRange(await CopiesAsync(b, branch, ct));
            if (page >= result.Last) break;
        }
        return copies.Distinct().ToList();
    }
}
