using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BookWatch;

/// <summary>
/// 관심 키워드 목록과 "이미 본 책(GoodsId)" 집합을 로컬에 저장한다.
/// 저장 위치: %AppData%\BookWatch\state.json
/// 이미 본 집합에 없는 책 = NEW 로 강조 → 사용자가 확인하면 집합에 추가.
/// </summary>
public class AppState
{
    public List<string> Keywords { get; set; } = new();
    public HashSet<string> SeenIds { get; set; } = new();
    public string Source { get; set; } = "yes24";     // "yes24" | "aladin"
    public string TtbKey { get; set; } = "";           // 알라딘 OpenAPI 키

    [JsonIgnore] public List<MemberLibrary> Libraries { get; set; } = [];
    [JsonIgnore] public string LibraryScope { get; set; } = "anyang";
    [JsonIgnore] public string LibraryKeyProtected { get; set; } = "";

    private static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BookWatch");
    private static string FilePath => Path.Combine(Dir, "state.json");

    private sealed record LibraryPreferences(List<MemberLibrary> Libraries, string Scope, string ProtectedKey);
    private string? _path;
    private string LibraryPath => Path.ChangeExtension(_path ?? FilePath, ".libraries.json");
    public static AppState Load() => Load(FilePath);
    internal static AppState Load(string path)
    {
        AppState? state = null;
        try
        {
            if (File.Exists(path)) state = JsonSerializer.Deserialize<AppState>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        state ??= new();
        state._path = path;
        try
        {
            if (File.Exists(state.LibraryPath) &&
                JsonSerializer.Deserialize<LibraryPreferences>(File.ReadAllText(state.LibraryPath)) is { } prefs)
            {
                state.Libraries = prefs.Libraries ?? [];
                state.LibraryScope = prefs.Scope ?? "anyang";
                state.LibraryKeyProtected = prefs.ProtectedKey ?? "";
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return state;
    }

    public void Save() => SaveJson(_path ?? FilePath, this);
    internal void SaveLibrarySettings() => SaveJson(LibraryPath, new LibraryPreferences(Libraries, LibraryScope, LibraryKeyProtected));

    private static void SaveJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // 목록에서 아직 안 본 책은 IsNew=true 로 표시하고, NEW 개수를 돌려준다. (집합에는 아직 넣지 않음)
    public int MarkNew(IEnumerable<Book> books)
    {
        var n = 0;
        foreach (var b in books)
            if (b.IsNew = !SeenIds.Contains(b.GoodsId)) n++;
        return n;
    }

    // 현재 목록을 "확인함"으로 처리 — 모든 GoodsId를 본 집합에 넣고 저장.
    public void MarkSeen(IEnumerable<Book> books)
    {
        foreach (var b in books) SeenIds.Add(b.GoodsId);
        Save();
    }

    // 본 집합 전체 초기화 — 이후 모든 책이 다시 NEW로 판정된다. (신간·관심 탭 공통)
    public void ClearSeen()
    {
        SeenIds.Clear();
        Save();
    }
}
