using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BookWatch;

public sealed record MemberLibrary(string Code, string Name, string Address)
{
    [JsonIgnore] public string Region => Address.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    [JsonIgnore] public string Label => $"{Name}  ·  {Address}";
}

internal record MemberHolding(MemberLibrary Library, bool? Owned, bool? Available, string Problem = "")
{
    public string Status => Owned switch
    {
        false => "미소장",
        null => Problem,
        _ => Available switch
        { true => "소장 · 대출 가능", false => "소장 · 대출 불가", _ => "소장 · 대출 상태 미제공" }
    };
}

internal record NaruBook(string Title, string Author, string Isbn);
internal sealed class NationwideLibrary
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(18) };
    private readonly HttpClient _http;
    internal NationwideLibrary(HttpClient? http = null) => _http = http ?? Http;

    public static string Protect(string value) => value.Length == 0 ? "" : Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    public static string ReadKey(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is FormatException or CryptographicException) { return ""; }
    }

    private async Task<JsonElement> GetAsync(string endpoint, string key, Dictionary<string, string> fields, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidDataException("도서관 설정에서 정보나루 인증키를 입력하세요.");
        fields["authKey"] = key;
        fields["format"] = "json";
        var url = "https://data4library.kr/api/" + endpoint + "?" +
            string.Join("&", fields.Select(x => x.Key + "=" + Uri.EscapeDataString(x.Value)));
        try
        {
            using var reply = await _http.GetAsync(url, token);
            if (reply.StatusCode == HttpStatusCode.TooManyRequests) throw new InvalidDataException("정보나루 호출 한도에 도달했습니다.");
            reply.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(token));
            var response = json.RootElement.GetProperty("response");
            if (response.TryGetProperty("error", out _) || response.TryGetProperty("errCode", out _))
                throw new InvalidDataException("정보나루가 요청을 거절했습니다. 인증키와 호출 한도를 확인하세요.");
            return response.Clone();
        }
        catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        { throw new InvalidDataException("정보나루에 연결하거나 응답을 읽지 못했습니다."); }
    }

    private static string Field(JsonElement node, string name) =>
        node.TryGetProperty(name, out var field) ? field.ToString().Trim() : "";

    public async Task<List<MemberHolding>> HoldingsAsync(string isbn, IReadOnlyList<MemberLibrary> libraries, string key, CancellationToken token)
    {
        var result = new List<MemberHolding>();
        foreach (var lib in libraries)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var response = await GetAsync("bookExist", key, new() { ["libCode"] = lib.Code, ["isbn13"] = isbn }, token);
                var data = response.GetProperty("result");
                bool? Flag(string name) => Field(data, name) switch { "Y" => true, "N" => false, _ => null };
                result.Add(new(lib, Flag("hasBook"), Flag("loanAvailable"), "소장 미확인"));
            }
            catch (Exception e) when (!token.IsCancellationRequested && e is InvalidDataException or KeyNotFoundException or InvalidOperationException)
            { result.Add(new(lib, null, null, e is InvalidDataException ? e.Message : "소장 미확인")); }
        }
        return result;
    }

    public async Task<(int Total, List<NaruBook> Books)> SearchAsync(string term, int page, string key, CancellationToken token)
    {
        string isbn = AnyangLibraryClient.Isbn13(term);
        var response = await GetAsync("srchBooks", key, new()
        {
            [isbn == "" ? "keyword" : "isbn13"] = isbn == "" ? string.Join(";", term.Split(' ', StringSplitOptions.RemoveEmptyEntries)) : isbn,
            ["pageNo"] = page.ToString(),
            ["pageSize"] = "10"
        }, token);
        if (!int.TryParse(Field(response, "numFound"), out int total) || total < 0) throw new InvalidDataException("도서 검색 건수를 읽지 못했습니다.");
        List<NaruBook> books = [];
        if (total != 0)
            foreach (var row in response.GetProperty("docs").EnumerateArray())
            {
                var doc = row.GetProperty("doc");
                books.Add(new(Field(doc, "bookname"), Field(doc, "authors"), Field(doc, "isbn13")));
            }
        return (total, books);
    }
}
