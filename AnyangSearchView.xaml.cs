using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace BookWatch;

public partial class AnyangSearchView : UserControl
{
    private static readonly LibraryCopy Unchecked = new("", "확인 전", "", "", "", "");
    internal AnyangLibraryClient Client { get; set; } = new();
    internal AnyangRegistrations Registrations { get; set; } = new();
    private CancellationTokenSource? _update;
    private bool _loaded, _syncing;
    private readonly Dictionary<string, string> _subjects = new();
    private CancellationTokenSource? _request;
    private LibraryQuery? _query, _pending;
    private LibraryPage? _result;
    private int _page;
    private ListCollectionView? _view;
    private bool _showingAll;
    private int _books, _received, _duplicates, _checked, _failed;
    private string _listError = "";
    private readonly string? _finderPath;

    public AnyangSearchView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (_loaded) return; // 탭을 오갈 때마다 Loaded가 다시 온다.
            _loaded = true;
            await Task.Run(Registrations.Load);
            if (_update == null) ShowRegistrations();
        };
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
        _query = _pending = null;
        _view = null;
        Stop.Visibility = Visibility.Collapsed;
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
        if (!TryYear(FromYear, out var from) || !TryYear(ToYear, out var to))
        { Status.Text = "발행년은 2020처럼 네 자리 연도로 입력하세요."; return; }
        if (from > to) { Status.Text = "발행년 시작이 끝보다 늦습니다."; return; }
        string form = (string)((ComboBoxItem)Material.SelectedItem).Tag;
        if (form == "SE" && (from ?? to) != null)
        { Status.Text = "연속간행물은 발행년 정보가 없어 기간으로 조회할 수 없습니다. 발행년을 비우세요."; return; }
        if (!TryMonth(FromMonth, 1, out var fromMonth) || !TryMonth(ToMonth, 12, out var toMonth))
        { Status.Text = "등록월은 2026-10처럼 입력하세요."; return; }
        if (fromMonth > toMonth) { Status.Text = "등록월 시작이 끝보다 늦습니다."; return; }
        var query = new LibraryQuery(term, (string)Branch.SelectedValue, subject, Form: form, FromYear: from, ToYear: to,
            FromMonth: fromMonth, ToMonth: toMonth);
        if (query.HasMonths || ByRegistration)
        {
            if (!Registrations.Covers(query.Branch)) { Status.Text = NoRegistrations(query.Branch); return; }
            SetAll();
        }
        await LoadAsync(query, 1);
    }

    private static bool TryYear(TextBox box, out int? year)
    {
        string text = box.Text.Trim();
        year = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value is >= 1000 and <= 9999 ? value : null;
        return text.Length == 0 || year != null;
    }

    /// <summary>연도만 입력하면 그해 전체로 본다(시작은 1월, 끝은 12월).</summary>
    private static bool TryMonth(TextBox box, int defaultMonth, out int? month)
    {
        string text = box.Text.Trim();
        month = null;
        if (text.Length == 0) return true;
        var m = Regex.Match(text, @"^([12][0-9]{3})(?:[-./]?([0-9]{1,2}))?$");
        int number = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : defaultMonth;
        if (!m.Success || number is < 1 or > 12) return false;
        month = int.Parse(m.Groups[1].Value) * 100 + number;
        return true;
    }

    private bool ByRegistration => Sort.SelectedIndex >= 3;

    private string NoRegistrations(string branch) => Registrations.Ready && !AnyangRegistrations.Sources.ContainsKey(branch)
        ? $"{AnyangLibraryClient.Branches[branch]}은 등록일 자료가 제공되지 않습니다."
        : "등록일로 조회하려면 먼저 '등록일 자료 받기'를 누르세요.";

    /// <summary>등록일은 받은 목록에서 거르고 정렬하므로 전체 보기여야 한다.</summary>
    private void SetAll()
    {
        _syncing = true;
        All.IsChecked = true;
        _syncing = false;
    }

    private async void RegistrationClick(object sender, RoutedEventArgs e)
    {
        if (_update != null) { _update.Cancel(); return; }
        using var update = new CancellationTokenSource();
        _update = update;
        RegistrationButton.Content = "받기 중지";
        string result = "";
        try
        {
            var progress = new Progress<string>(p => { if (_update == update) RegistrationStatus.Text = $"등록일 자료 받는 중 · {p}"; });
            var (updated, failed) = await Task.Run(() => Registrations.UpdateAsync(progress, update.Token));
            result = failed.Count > 0 ? $" · 받지 못한 지점: {string.Join(", ", failed)}" : updated == 0 ? " · 이미 최신입니다" : "";
        }
        catch (Exception) when (update.IsCancellationRequested) { result = " · 중지됨"; }
        catch (Exception ex) { result = $" · 받기 실패({ex.Message})"; }
        finally { _update = null; }
        ShowRegistrations(result);
    }

    private void ShowRegistrations(string result = "")
    {
        RegistrationButton.Content = Registrations.Ready ? "등록일 자료 갱신" : "등록일 자료 받기";
        int month = Registrations.Month;
        RegistrationStatus.Text = (month == 0 ? "등록일을 보려면 자료를 먼저 받으세요" :
            $"{month / 100}년 {month % 100}월까지 등록된 책" + (Registrations.Complete ? "" : " · 일부 지점 자료 없음")) + result;
        if (_view == null) return;
        // 이미 표시한 행의 등록일도 다시 읽게 한다.
        var selected = Results.SelectedItem;
        Results.ItemsSource = null;
        Results.ItemsSource = _view;
        Results.SelectedItem = selected;
        ApplySort();
    }

    private async void PreviousClick(object sender, RoutedEventArgs e)
    {
        if (_query != null && _page > 1) await LoadAsync(_query, _page - 1);
    }
    private async void NextClick(object sender, RoutedEventArgs e)
    {
        if (_query != null && _result != null && _page < _result.Last) await LoadAsync(_query, _page + 1);
    }
    private void StopClick(object sender, RoutedEventArgs e) => Cancel();

    private async void AllChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        if (All.IsChecked != true && (ByRegistration || (_pending ?? _query)?.HasMonths == true))
        {
            SetAll();
            Status.Text = "등록일 정렬과 등록월 조회는 전체 보기에서만 됩니다. 정렬을 바꾸거나 등록월을 비우고 검색하세요.";
            return;
        }
        if ((_pending ?? _query) is { } query) await LoadAsync(query, 1);
    }

    private async void SortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || Status == null) return;
        if (ByRegistration && !Registrations.Ready)
        {
            _syncing = true;
            Sort.SelectedIndex = 0;
            _syncing = false;
            ApplySort();
            Status.Text = NoRegistrations("ALL");
            return;
        }
        if ((_pending ?? _query) is not { } query) return;
        if (ByRegistration && All.IsChecked != true)
        {
            SetAll();
            await LoadAsync(query, 1);
            return;
        }
        // 전체를 받았으면 그 자리에서 정렬하고, 페이지 단위면 서버가 전체 기준으로 정렬하도록 다시 조회한다.
        if (All.IsChecked == true) ApplySort();
        else await LoadAsync(query, 1);
    }

    private void GridSorting(object sender, DataGridSortingEventArgs e)
    {
        int first = e.Column == YearColumn ? 1 : e.Column == RegisteredColumn ? 3 : 0;
        if (first == 0) return;
        e.Handled = true;
        Sort.SelectedIndex = Sort.SelectedIndex == first ? first + 1 : first;
    }

    private async Task LoadAsync(LibraryQuery query, int page)
    {
        Cancel();
        using var request = new CancellationTokenSource();
        var token = request.Token;
        bool all = All.IsChecked == true;
        // 전체 조회는 기본순으로 받아 두고 화면에서 정렬한다. 그래야 다시 조회하지 않고 기본순으로 돌아갈 수 있다.
        query = query with
        {
            Sort = all || Sort.SelectedIndex == 0 ? "SCORE" : "PUBYEAR",
            Order = !all && Sort.SelectedIndex == 1 ? "DESC" : "ASC"
        };
        _request = request;
        _pending = query;
        Next.IsEnabled = Prev.IsEnabled = false;
        Prev.Visibility = Next.Visibility = all ? Visibility.Collapsed : Visibility.Visible;
        Stop.Visibility = Visibility.Visible;
        Status.Text = all ? "전체 목록 조회 중…" : $"{page}쪽 조회 중…";
        bool shown = false;
        try
        {
            int size = all ? AnyangLibraryClient.BulkPageSize : AnyangLibraryClient.PageSize;
            var result = await Task.Run(() => Client.SearchAsync(query, page, token, size), token);
            token.ThrowIfCancellationRequested();
            var rows = new ObservableCollection<LibraryRow>();
            var keys = new HashSet<string>();
            void Add(LibraryPage part)
            {
                // 같은 책이 목록에 여러 번 나오는 경우가 실제로 있다.
                foreach (var book in part.Books)
                {
                    if (!keys.Add(book.Key)) { _duplicates++; continue; }
                    // 등록월이 맞지 않는 책은 대출 상태도 조회하지 않는다.
                    if (!query.HasMonths || Registrations.AnyWithin(query.Branch, book.Isbn, query.FromMonth, query.ToMonth))
                        rows.Add(new(rows.Count, 0, book, Unchecked, Registrations));
                }
                _received += part.Books.Count;
            }
            _received = _duplicates = _failed = _checked = 0;
            _listError = "";
            Add(result);
            _query = query;
            _page = page;
            _result = result;
            _showingAll = all;
            _books = rows.Count;
            _view = new ListCollectionView(rows) { Filter = IsVisibleRow };
            Results.ItemsSource = _view;
            ApplySort();
            PageLabel.Text = all ? "" : $"{page:N0} / {result.Last:N0}쪽";
            shown = true;

            for (int next = 2, last = result.Last; all && next <= last; next++)
            {
                Status.Text = $"전체 목록 조회 중 · {rows.Count:N0}권" + (result.Total is int n ? $" / {n:N0}건" : "");
                try
                {
                    int number = next;
                    var part = await Task.Run(() => Client.SearchAsync(query, number, token, size), token);
                    token.ThrowIfCancellationRequested();
                    if (part.Books.Count == 0) break;
                    last = Math.Max(last, part.Last);
                    Add(part);
                    _books = rows.Count;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    _listError = $" · 목록 일부만 조회됨({ex.Message})";
                    break;
                }
            }

            var pending = new Queue<LibraryRow>(rows);
            var clock = Stopwatch.StartNew();
            async Task ReadCopies()
            {
                while (pending.TryDequeue(out var row))
                {
                    List<LibraryCopy> copies;
                    try
                    {
                        copies = await Task.Run(() => Client.CopiesAsync(row.Edition, query.Branch, token), token);
                        if (copies.Count == 0) copies.Add(new("", "소장정보 없음", "", "", "", ""));
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        _failed++;
                        copies = [new("", "소장 조회 실패", "", "", "", "")];
                    }
                    token.ThrowIfCancellationRequested();
                    ShowCopies(rows, row, copies);
                    _checked++;
                    var left = clock.Elapsed / _checked * (_books - _checked);
                    Status.Text = $"대출 상태 조회 중 · {_checked:N0} / {_books:N0}권 · 표시 {_view.Count:N0}행" +
                        (left.TotalSeconds < 5 ? "" : left.TotalMinutes < 1 ? $" · 약 {left.TotalSeconds:N0}초 남음" : $" · 약 {Math.Ceiling(left.TotalMinutes):N0}분 남음");
                }
            }
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ReadCopies()));
            ShowSummary();
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            if (_request != request) return;
            if (shown) ShowSummary();
            else Status.Text = "중지됨" + Previous();
        }
        catch (Exception ex) { Status.Text = $"조회 실패 · {ex.Message}{Previous()}"; }
        finally
        {
            if (_request == request)
            {
                _request = null;
                _pending = null;
                Stop.Visibility = Visibility.Collapsed;
                Prev.IsEnabled = !_showingAll && _page > 1;
                Next.IsEnabled = !_showingAll && _result != null && _page < _result.Last;
            }
        }
    }

    private string Previous() => _result == null ? "" : _showingAll ? " · 기존 전체 결과 표시 중" : $" · 기존 {_page}쪽 결과 표시 중";

    private void ShowCopies(ObservableCollection<LibraryRow> rows, LibraryRow row, List<LibraryCopy> copies)
    {
        bool selected = ReferenceEquals(Results.SelectedItem, row);
        int at = rows.IndexOf(row);
        rows[at] = row with { Copy = copies[0] };
        if (selected) Results.SelectedItem = rows[at];
        for (int i = 1; i < copies.Count; i++) rows.Insert(at + i, row with { Part = i, Copy = copies[i] });
    }

    private bool IsVisibleRow(object item)
    {
        var row = (LibraryRow)item;
        if (Available.IsChecked == true && !row.Copy.Available) return false;
        // 지점이 정해지지 않은 행은 확인 전이거나 조회에 실패한 행이라 감추지 않는다.
        return _query?.HasMonths != true || row.Copy.Code.Length == 0 ||
            row.RegisteredDates.Any(d => AnyangRegistrations.Within(d, _query.FromMonth, _query.ToMonth));
    }

    private void ApplySort()
    {
        if (_view == null) return;
        _view.CustomSort = new RowOrder(Sort.SelectedIndex);
        foreach (var column in Results.Columns) column.SortDirection = null;
        YearColumn.SortDirection = Sort.SelectedIndex switch
        {
            1 => ListSortDirection.Descending, 2 => ListSortDirection.Ascending, _ => null
        };
        RegisteredColumn.SortDirection = Sort.SelectedIndex switch
        {
            3 => ListSortDirection.Descending, 4 => ListSortDirection.Ascending, _ => null
        };
    }

    /// <summary>발행년 또는 등록일(여럿이면 최근 날짜) 순. 값이 없으면 방향과 관계없이 맨 뒤, 같으면 검색 결과 순서.</summary>
    private sealed class RowOrder(int mode) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var (a, b) = ((LibraryRow)x!, (LibraryRow)y!);
            int? Value(LibraryRow row) => mode < 3 ? row.Edition.YearNumber : row.RegisteredDates is [.., var last] ? last : null;
            if (mode != 0 && (Value(a), Value(b)) is var (left, right) && left != right)
            {
                if (left == null) return 1;
                if (right == null) return -1;
                return mode is 1 or 3 ? right.Value.CompareTo(left.Value) : left.Value.CompareTo(right.Value);
            }
            return a.Index != b.Index ? a.Index.CompareTo(b.Index) : a.Part.CompareTo(b.Part);
        }
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (_view == null) return;
        _view.Refresh();
        if (_request == null) ShowSummary();
    }

    private void ShowSummary()
    {
        string years = _query!.HasYears ? $"발행년 {_query.YearLabel} · " : "";
        if (_query.HasMonths) years += $"등록월 {_query.MonthLabel} · ";
        if (_books == 0) { Status.Text = years + "검색 결과가 없습니다."; return; }
        int visibleBooks = _view!.Cast<LibraryRow>().Select(r => r.Index).Distinct().Count();
        string total = _result!.Total is int n ? $"전체 {n:N0}건 · " : "";
        string scope = !_showingAll ? $"이 페이지 도서 {_books}건" :
            $"도서 {_books:N0}권" + (_duplicates > 0 ? $"(중복 {_duplicates:N0}건 제외)" : "");
        Status.Text = $"{years}{total}{scope} · 표시 {visibleBooks:N0}권 {_view!.Count:N0}행" +
            (_checked < _books ? $" · 중지됨, 대출 상태 미확인 {_books - _checked:N0}권" : "") +
            (_showingAll && _listError == "" && _result.Total > _received ? $" · 목록 {_result.Total - _received:N0}건 미수신" : "") +
            _listError + (_failed == 0 ? "" : $" · 소장 조회 실패 {_failed:N0}건");
    }
    private void OpenClick(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is LibraryRow row)
            Process.Start(new ProcessStartInfo(row.Edition.Url) { UseShellExecute = true });
    }
}
