using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Xml.Linq;

namespace BookWatch;

internal static class LibraryDirectory
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly string Cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BookWatch", "participating.xlsx");

    public static List<MemberLibrary> Load()
    {
        if (File.Exists(Cache))
        {
            try { using var file = File.OpenRead(Cache); return Parse(file); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or FormatException or ArgumentException) { }
        }
        using var bundled = typeof(LibraryDirectory).Assembly.GetManifestResourceStream("BookWatch.ParticipatingLibraries.xlsx")!;
        return Parse(bundled);
    }

    public static async Task<List<MemberLibrary>> RefreshAsync(CancellationToken ct)
    {
        var bytes = await Http.GetByteArrayAsync("https://www.data4library.kr/libDataDownload", ct);
        using var stream = new MemoryStream(bytes);
        var libraries = Parse(stream);
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(Cache)!);
        var temp = Cache + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct);
            File.Move(temp, Cache, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return libraries;
    }

    private static List<MemberLibrary> Parse(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XElement Read(string path)
        {
            var entry = zip.GetEntry(path) ?? throw new InvalidDataException("도서관 목록 형식이 변경되었습니다.");
            using var part = entry.Open();
            return XElement.Load(part);
        }
        var strings = Read("xl/sharedStrings.xml").Elements(ns + "si").Select(s => s.Value).ToArray();
        string Value(XElement cell)
        {
            var raw = cell.Element(ns + "v")?.Value ?? "";
            if ((string?)cell.Attribute("t") != "s") return raw;
            if (!int.TryParse(raw, out var i) || i < 0 || i >= strings.Length) throw new InvalidDataException("목록의 문자를 읽지 못했습니다.");
            return System.Net.WebUtility.HtmlDecode(strings[i]).Trim();
        }
        string code = "", name = "", address = "";
        var libraries = new Dictionary<string, MemberLibrary>();
        foreach (var row in Read("xl/worksheets/sheet1.xml").Descendants(ns + "row"))
        {
            var cells = row.Elements(ns + "c").ToDictionary(c => new string(((string?)c.Attribute("r") ?? "").TakeWhile(char.IsLetter).ToArray()), Value);
            if (code == "")
            {
                if (!cells.ContainsValue("도서관코드")) continue;
                code = cells.First(p => p.Value == "도서관코드").Key;
                name = cells.FirstOrDefault(p => p.Value == "도서관명").Key ?? "";
                address = cells.FirstOrDefault(p => p.Value == "주소").Key ?? "";
            }
            else if (cells.TryGetValue(code, out var id) && id.Length > 0 && id.All(char.IsAsciiDigit) &&
                     cells.TryGetValue(name, out var title) && title.Length > 0)
                libraries[id] = new(id, title, cells.GetValueOrDefault(address, ""));
        }
        if (libraries.Count == 0) throw new InvalidDataException("참여 도서관 목록을 읽지 못했습니다.");
        return libraries.Values.OrderBy(l => l.Name).ToList();
    }
}
