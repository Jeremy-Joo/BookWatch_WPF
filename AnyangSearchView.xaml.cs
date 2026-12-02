using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BookWatch;

public partial class AnyangSearchView : UserControl
{
    private readonly AnyangLibraryClient _client = new();
    private readonly Dictionary<string, string> _subjects = new();
    private CancellationTokenSource? _request;
    private LibraryQuery? _query;
    private LibraryPage? _result;
    private int _page;
    private List<LibraryRow> _rows = [];
    private int _failed;
    private readonly string? _finderPath;

    public AnyangSearchView()
    {
        InitializeComponent();
        Branch.ItemsSource = AnyangLibraryClient.Branches;
        Branch.SelectedIndex = 0;
        string[] majors = ["총류", "철학", "종교", "사회과학", "자연과학", "기술과학", "예술", "언어", "문학", "역사"];
        for (int i = 0; i < majors.Length; i++) _subjects.Add($"L{i}00", $"{i}00 {majors[i]} (대분류)");
        using var stream = typeof(AnyangSearchView).Assembly.GetManifestResourceStream("BookWatch.AnyangSubjects.json")!;
        foreach (var entry in JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!)
            _subjects.Add(entry.Key, entry.Key.StartsWith('M') ? entry.Value + " (중분류)" : entry.Value);
        Subject.ItemsSource = _subjects;
        Subject.SelectedValue = "S005";
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (!dir.Name.Equals("cs", StringComparison.OrdinalIgnoreCase) || dir.Parent == null) continue;
            var path = Path.Combine(dir.Parent.FullName, "py", "AnyangBookFinder", "dist", "안양 책찾기.exe");
            if (File.Exists(path)) { _finderPath = path; Advanced.Visibility = Visibility.Visible; }
            break;
        }
    }

    private void AdvancedClick(object sender, RoutedEventArgs e)
    {
        if (_finderPath == null) return;
        try { Process.Start(new ProcessStartInfo(_finderPath) { UseShellExecute = true }); }
        catch (Exception ex) { Status.Text = $"안양 책찾기 실행 실패 · {ex.Message}"; }
    }

    internal void ConfigureBranch(string branch)
    {
        Cancel();
        _request = null;
        _result = null;
        _query = null;
        _rows.Clear();
        Results.ItemsSource = null;
        Next.IsEnabled = Prev.IsEnabled = false;
        PageLabel.Text = "";
        Branch.IsEnabled = branch == "ALL";
        Branch.SelectedValue = branch;
        Status.Text = branch == "ALL" ? "키워드나 ISBN을 입력하거나 주제별 검색을 선택하세요." :
            $"{AnyangLibraryClient.Branches[branch]} 소장자료를 검색합니다.";
    }

    public void Cancel() => _request?.Cancel();

    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Term == null || Subject == null) return;
        bool bySubject = Mode.SelectedIndex == 1;
        Subject.Visibility = bySubject ? Visibility.Visible : Visibility.Collapsed;
        Term.Visibility = bySubject ? Visibility.Collapsed : Visibility.Visible;
    }

    private void TermKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SearchClick(sender, e);
    }

    private async void SearchClick(object sender, RoutedEventArgs e)
    {
        string term = Term.Text.Trim(), subject = "";
        if (Mode.SelectedIndex == 1)
        {
            var text = Subject.Text.Trim();
            if (text.Length > 0)
            {
                subject = Subject.SelectedValue as string ?? "";
                if (!_subjects.TryGetValue(subject, out var label) || label != text)
                {
                    var matches = _subjects.Where(s => s.Value.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
                    subject = matches.Count == 1 ? matches[0].Key : "";
                }
            }
            if (subject.Length == 0) { Status.Text = "목록에서 검색할 주제를 선택하세요."; return; }
            term = "";
        }
        else if (term.Length == 0) { Status.Text = "키워드 또는 ISBN을 입력하세요."; return; }
        string sort = Sort.SelectedIndex switch { 1 or 2 => "PUBYEAR", _ => "SCORE" };
        var query = new LibraryQuery(term, (string)Branch.SelectedValue, subject, sort,
            Sort.SelectedIndex == 1 ? "DESC" : "ASC", (string)((ComboBoxItem)Material.SelectedItem).Tag);
        await LoadAsync(query, 1);
    }

    private async void PreviousClick(object sender, RoutedEventArgs e)
    {
        if (_query != null && _page > 1) await LoadAsync(_query, _page - 1);
    }
    private async void NextClick(object sender, RoutedEventArgs e)
    {
        if (_query != null && _result != null && _page < _result.Last) await LoadAsync(_query, _page + 1);
    }

    private async Task LoadAsync(LibraryQuery query, int page)
    {
        Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        Next.IsEnabled = Prev.IsEnabled = false;
        Status.Text = $"{page}쪽 조회 중…";
        try
        {
            var result = await _client.SearchAsync(query, page, request.Token);
            using var slots = new SemaphoreSlim(3);
            int failed = 0;
            async Task<List<LibraryRow>> ReadCopies(LibraryEdition edition)
            {
                await slots.WaitAsync(request.Token);
                try
                {
                    var copies = await _client.CopiesAsync(edition, query.Branch, request.Token);
                    if (copies.Count == 0) copies.Add(new("", "소장정보 없음", "", "", "", ""));
                    return copies.Select(c => new LibraryRow(edition, c)).ToList();
                }
                catch (Exception) when (!request.IsCancellationRequested)
                {
                    failed++;
                    return [new(edition, new("", "소장 조회 실패", "", "", "", ""))];
                }
                finally { slots.Release(); }
            }
            var groups = await Task.WhenAll(result.Books.Select(ReadCopies));
            if (request.IsCancellationRequested) return;
            _query = query;
            _page = page;
            _result = result;
            _rows = groups.SelectMany(group => group).ToList();
            _failed = failed;
            PageLabel.Text = $"{page:N0} / {result.Last:N0}쪽";
            ShowRows();
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            string previous = _result == null ? "" : $" · 기존 {_page}쪽 결과 표시 중";
            Status.Text = $"조회 실패 · {ex.Message}{previous}";
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                Prev.IsEnabled = _page > 1;
                Next.IsEnabled = _result != null && _page < _result.Last;
            }
        }
    }
    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (_result != null && _request == null) ShowRows();
    }
    private void ShowRows()
    {
        var visible = _rows.Where(r => Available.IsChecked != true || r.Copy.Available).ToList();
        Results.ItemsSource = visible;
        string total = _result!.Total is int n ? $"전체 {n:N0}건 · " : "";
        Status.Text = _result.Books.Count == 0 ? "검색 결과가 없습니다." :
            $"{total}이 페이지 도서 {_result.Books.Count}건 · 표시 {visible.Count}행" +
            (_failed == 0 ? "" : $" · 소장 조회 실패 {_failed}건");
    }
    private void OpenClick(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is LibraryRow row)
            Process.Start(new ProcessStartInfo(row.Edition.Url) { UseShellExecute = true });
    }
}
