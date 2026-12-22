using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace BookWatch;

/// <summary>
/// 안양 지점별 소장자료 등록일. 도서관 사이트는 등록일을 보여주지 않아, 도서관 정보나루가 매달 공개하는
/// 장서 목록 CSV(인증키 불필요, 11개관 약 220MB)에서 ISBN과 등록일자만 뽑아 저장해 두고 쓴다.
/// </summary>
internal sealed class AnyangRegistrations
{
    private const string Host = "https://www.data4library.kr";
    // 13자리 ISBN에 yyyyMMdd를 그대로 붙이면 long을 넘으므로 1900년부터의 일수로 줄인다.
    private const long DateRange = 100_000;
    private static readonly int Epoch = new DateOnly(1900, 1, 1).DayNumber;
    /// <summary>전산 이관 때 일괄로 들어간 날짜. 실제 등록은 이날이거나 더 이르다.</summary>
    private const int Migrated = 20120606;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>지점 코드 → 정보나루 데이터 제공 화면의 도서관 번호. 스마트도서관 4곳은 제공되지 않는다.</summary>
    public static readonly Dictionary<string, string> Sources = new()
    {
        ["MA"] = "20000", ["MI"] = "20002", ["MH"] = "20009", ["ME"] = "20001", ["MB"] = "20003", ["MG"] = "20008",
        ["MC"] = "20005", ["MD"] = "20004", ["MJ"] = "20006", ["MF"] = "20007", ["MO"] = "20072"
    };

    private readonly HttpClient _http;
    private readonly string _folder;
    // 지점별로 (ISBN × DateRange + 1900년부터의 일수)를 정렬해 둔다.
    private volatile Dictionary<string, (int Month, long[] Entries)> _data = new();

    public AnyangRegistrations(HttpClient? http = null, string? folder = null)
    {
        _http = http ?? Http;
        _folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookWatch", "registrations");
    }

    public bool Ready => _data.Count > 0;
    public bool Complete => _data.Count == Sources.Count;
    public bool Covers(string branch) => branch == "ALL" ? Ready : _data.ContainsKey(branch);
    /// <summary>가장 오래된 지점 자료의 기준월(yyyyMM).</summary>
    public int Month => _data.Count == 0 ? 0 : _data.Values.Min(d => d.Month);

    /// <summary>같은 지점에 복본이 있거나 다시 등록된 책은 날짜가 여러 개일 수 있다. 오래된 순.</summary>
    public List<int> Find(string branch, string isbn)
    {
        List<int> dates = [];
        if (!_data.TryGetValue(branch, out var data) || !TryIsbn(isbn, out long number)) return dates;
        int at = Array.BinarySearch(data.Entries, number * DateRange);
        for (int i = at < 0 ? ~at : at; i < data.Entries.Length && data.Entries[i] / DateRange == number; i++)
        {
            var day = DateOnly.FromDayNumber((int)(data.Entries[i] % DateRange) + Epoch);
            dates.Add(day.Year * 10000 + day.Month * 100 + day.Day);
        }
        return dates;
    }

    public bool AnyWithin(string branch, string isbn, int? from, int? to) =>
        (branch == "ALL" ? Sources.Keys.ToArray() : [branch]).Any(b => Find(b, isbn).Any(d => Within(d, from, to)));

    public static bool Within(int date, int? from, int? to) => (from == null || date / 100 >= from) && (to == null || date / 100 <= to);

    public static string Label(int date) => $"{date / 10000:0000}-{date / 100 % 100:00}-{date % 100:00}" + (date == Migrated ? " 이전" : "");

    private static bool TryIsbn(string text, out long number)
    {
        string digits = text.Replace("-", "").Trim();
        return long.TryParse(digits, System.Globalization.NumberStyles.None, null, out number) && digits.Length is 10 or 13;
    }

    public void Load()
    {
        var data = new Dictionary<string, (int, long[])>();
        foreach (var branch in Sources.Keys)
        {
            var path = FilePath(branch);
            if (!File.Exists(path)) continue;
            try
            {
                using var reader = new BinaryReader(File.OpenRead(path));
                int month = reader.ReadInt32();
                var entries = new long[reader.ReadInt32()];
                for (int i = 0; i < entries.Length; i++) entries[i] = reader.ReadInt64();
                data[branch] = (month, entries);
            }
            catch (Exception e) when (e is IOException or OverflowException or UnauthorizedAccessException) { } // 손상된 파일은 다시 받으면 된다.
        }
        _data = data;
    }

    private string FilePath(string branch) => Path.Combine(_folder, branch + ".bin");

    /// <summary>새 달 자료가 있는 지점만 받는다. 실패한 지점은 이전 자료를 유지하고 이름을 돌려준다.</summary>
    public async Task<(int Updated, List<string> Failed)> UpdateAsync(IProgress<string>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(_folder);
        int done = 0, updated = 0;
        List<string> failed = [];
        progress?.Report($"0/{Sources.Count}곳");
        // 지점마다 따로 받으면 동시에 새 세션이 생겨 토큰이 어긋나므로 한 번만 받아 같이 쓴다.
        var form = await _http.GetStringAsync(Host + "/openDataL", token);
        var csrf = Regex.Match(form, "name=\"_csrf\" value=\"([^\"]+)\"").Groups[1].Value;
        await Parallel.ForEachAsync(Sources, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token }, async (source, ct) =>
        {
            try
            {
                if (await UpdateBranchAsync(source.Key, source.Value, csrf, ct)) Interlocked.Increment(ref updated);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                lock (failed) failed.Add(AnyangLibraryClient.Branches[source.Key]);
            }
            progress?.Report($"{Interlocked.Increment(ref done)}/{Sources.Count}곳");
        });
        return (updated, failed);
    }

    private async Task<bool> UpdateBranchAsync(string branch, string code, string csrf, CancellationToken token)
    {
        using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["_csrf"] = csrf, ["libcode"] = code, ["ppn"] = "1" });
        using var page = await _http.PostAsync(Host + "/openDataV", body, token);
        page.EnsureSuccessStatusCode();
        // 목록은 최신 달부터 나온다.
        var latest = Regex.Match(await page.Content.ReadAsStringAsync(token),
            @"장서\s*대출목록\s*\((\d{4})년\s*(\d{1,2})월\).*?data-url=['""](/comn/fileDownload\?cn=\d+)['""]", RegexOptions.Singleline);
        if (!latest.Success) throw new InvalidDataException("장서 목록을 찾지 못했습니다.");
        int month = int.Parse(latest.Groups[1].Value) * 100 + int.Parse(latest.Groups[2].Value);
        if (_data.TryGetValue(branch, out var old) && old.Month >= month) return false;

        using var response = await _http.GetAsync(Host + latest.Groups[3].Value, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token), Encoding.UTF8);
        var entries = await Task.Run(() => Parse(reader, token), token);

        var path = FilePath(branch);
        using (var writer = new BinaryWriter(File.Create(path + ".tmp")))
        {
            writer.Write(month);
            writer.Write(entries.Length);
            foreach (long entry in entries) writer.Write(entry);
        }
        File.Move(path + ".tmp", path, true);
        lock (_folder) _data = new(_data) { [branch] = (month, entries) };
        return true;
    }

    private static long[] Parse(TextReader reader, CancellationToken token)
    {
        var header = ReadRecord(reader) ?? [];
        int isbn = header.IndexOf("ISBN"), date = header.IndexOf("등록일자");
        if (isbn < 0 || date < 0) throw new InvalidDataException("장서 목록의 항목이 변경되었습니다.");
        var entries = new List<long>();
        int rows = 0;
        while (ReadRecord(reader) is { } row)
        {
            if (++rows % 1000 == 0) token.ThrowIfCancellationRequested();
            if (row.Count > Math.Max(isbn, date) && TryIsbn(row[isbn], out long number) &&
                DateOnly.TryParseExact(row[date], "yyyy-MM-dd", out var day) && day.DayNumber >= Epoch)
                entries.Add(number * DateRange + day.DayNumber - Epoch);
        }
        // 날짜나 ISBN 형식이 바뀌면 조용히 빈 자료가 되지 않게 한다.
        if (entries.Count == 0 || entries.Count < rows / 2) throw new InvalidDataException("장서 목록의 형식이 변경되었습니다.");
        return entries.Distinct().Order().ToArray();
    }

    /// <summary>따옴표 안의 쉼표·줄바꿈을 지원하는 CSV 한 줄.</summary>
    private static List<string>? ReadRecord(TextReader reader)
    {
        if (reader.Peek() < 0) return null;
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        for (int c; (c = reader.Read()) >= 0;)
        {
            if (quoted)
            {
                if (c != '"') field.Append((char)c);
                else if (reader.Peek() == '"') field.Append((char)reader.Read());
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(field.ToString()); field.Clear(); }
            else if (c == '\n') break;
            else if (c != '\r') field.Append((char)c);
        }
        fields.Add(field.ToString());
        return fields;
    }
}
