using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace BookWatch;

public partial class MainWindow : Window
{
    private readonly AppState _state;
    private IBookSource _client = new Yes24Client();

    private List<Book> _searchAll = new();   // 탭별 원본(필터 전) 목록
    private List<Book> _newAll = new();
    private List<Book> _watchAll = new();
    private Book? _current;                    // 상세/브라우저 대상
    private CancellationTokenSource? _newLoadCancellation;
    private readonly NationwideLibrary _national;
    private List<MemberLibrary> _targets = [];
    private string _libraryKey = "";
    private string? _localBranch;
    private bool _settingScope;
    private readonly AnyangLibraryClient _library = new();
    private CancellationTokenSource? _detailRequest;
    private CancellationTokenSource? _searchRequest;
    private readonly Dictionary<Book, BookLookup> _searchLookups = new();
    private readonly Dictionary<Book, BookLookup> _newLookups = new();
    private readonly HashSet<DataGridRow> _newRows = new();
    private CancellationTokenSource? _newRowRequest;
    private bool _checkingNewRows;
    private readonly SemaphoreSlim _lookupSlots = new(3);

    private sealed record BookLookup(Task<BookDetail> Detail, Task<string> Holdings)
    {
        public DateTime CheckedAt { get; } = DateTime.UtcNow;
    }
    private string _newNotice = "";

    public MainWindow() : this(AppState.Load(), new NationwideLibrary()) { }

    internal MainWindow(AppState state, NationwideLibrary national)
    {
        _state = state;
        _national = national;
        InitializeComponent();
        NationalView.Api = national;

        // 신간 탭 분류 체크박스 동적 생성
        foreach (var c in Categories.All)
            CategoryPanel.Children.Add(new CheckBox { Content = c.Name, Tag = c });

        WatchList.ItemsSource = _state.Keywords;
        RefreshWatchList();

        // 데이터 소스 설정 복원 + 클라이언트 구성
        SourceCombo.SelectedIndex = _state.Source == "aladin" ? 1 : 0;
        TtbKeyBox.Text = _state.TtbKey;
        BuildClient();
        SetScopeOptions();
        ApplyScope();
        Closed += (_, _) => { _newLoadCancellation?.Cancel(); _detailRequest?.Cancel(); EndSearch(); ClearNewLookups(); LibraryView.Cancel(); NationalView.Cancel(); };
    }

    private void SetScopeOptions()
    {
        var options = new Dictionary<string,string> { ["anyang"] = "안양시립도서관 전체" };
        if (_state.Libraries.Count > 0) options["favorites"] = $"내 도서관 전체 ({_state.Libraries.Count}곳)";
        foreach (var network in LibraryNetwork.All.Where(n => n.Scope != "anyang" && n.CompleteIn(_state.Libraries)))
            options[network.Scope] = $"{network.Name} 전체 ({network.Codes.Length}곳)";
        foreach (var lib in _state.Libraries) options[lib.Code] = lib.Name;
        _settingScope = true;
        ScopeBox.ItemsSource = options;
        if (!options.ContainsKey(_state.LibraryScope)) _state.LibraryScope = "anyang";
        ScopeBox.SelectedValue = _state.LibraryScope;
        _settingScope = false;
    }

    private void LibrarySettingsClick(object sender, RoutedEventArgs e)
    {
        var settings = new LibrarySettings(_state) { Owner = this };
        if (settings.ShowDialog() != true) return;
        var previous = (_state.Libraries, _state.LibraryKeyProtected, _state.LibraryScope);
        _state.Libraries = settings.Libraries.ToList();
        _state.LibraryKeyProtected = settings.ProtectedKey;
        _state.LibraryScope = _state.Libraries.Count == 0 ? "anyang" : settings.PreferredScope ?? previous.LibraryScope;
        try { _state.SaveLibrarySettings(); }
        catch (Exception ex)
        {
            (_state.Libraries, _state.LibraryKeyProtected, _state.LibraryScope) = previous;
            MessageBox.Show(this, ex.Message, "도서관 설정 저장 실패");
            return;
        }
        SetScopeOptions();
        ApplyScope();
    }

    private void ScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingScope || ScopeBox.SelectedValue is not string scope || scope == _state.LibraryScope) return;
        var previous = _state.LibraryScope;
        _state.LibraryScope = scope;
        try { _state.SaveLibrarySettings(); }
        catch (Exception ex)
        {
            _state.LibraryScope = previous;
            SetScopeOptions();
            MessageBox.Show(this, ex.Message, "조회 범위 저장 실패");
            return;
        }
        ApplyScope();
    }

    private void ApplyScope()
    {
        var scope = _state.LibraryScope;
        var network = LibraryNetwork.ForScope(scope);
        _targets = _state.Libraries.Where(l => scope == "favorites" || l.Code == scope || network?.Codes.Contains(l.Code) == true).ToList();
        _localBranch = scope == "anyang" ? "ALL" : _targets.Count == 1 ? LibraryNetwork.AnyangBranches.GetValueOrDefault(_targets[0].Code) : null;
        bool local = _localBranch != null;
        _libraryKey = NationwideLibrary.ReadKey(_state.LibraryKeyProtected);
        string name = scope == "anyang" ? "안양도서관" : network?.Name ?? (_targets.Count == 1 ? _targets[0].Name : "내 도서관");
        SearchLibraryColumn.Header = NewLibraryColumn.Header = name;
        LibraryHeading.Text = name + " 소장정보";
        LibraryTab.Header = local ? "안양도서관" : "내 도서관 검색";
        ScopeInfo.Text = local ? "" : _libraryKey == "" ? "도서관 설정에서 정보나루 인증키를 입력하세요." : "정보나루 제공 · 실제 대출 상태와 시차가 있을 수 있습니다.";
        LibraryView.ConfigureBranch(_localBranch ?? "ALL");
        LibraryView.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        NationalView.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        NationalView.Configure(_targets, _libraryKey);
        _detailRequest?.Cancel();
        ClearNewLookups();
        if (_newAll.Count > 0) _newRowRequest = new CancellationTokenSource();
        foreach (var book in _newAll.Concat(_searchAll).Concat(_watchAll)) book.LibraryStatus = "조회 대기";
        if (_searchAll.Count > 0)
        {
            EndSearch();
            _searchRequest = new CancellationTokenSource();
            _ = CheckSearchRowsAsync(_searchAll, _searchRequest.Token);
        }
        CheckNewRows();
        ShowBook(ActiveGrid?.SelectedItem as Book);
    }

    // ══════════ 데이터 소스 ══════════

    private void BuildClient()
    {
        if (_state.Source == "aladin" && !string.IsNullOrWhiteSpace(_state.TtbKey))
        {
            _client = new AladinClient(_state.TtbKey);
            SourceStatus.Text = "소스: 알라딘 API";
        }
        else
        {
            if (_state.Source == "aladin")
                SourceStatus.Text = "알라딘 키가 없어 Yes24로 동작합니다.";
            else
                SourceStatus.Text = "소스: Yes24";
            _client = new Yes24Client();
        }
    }

    private void Source_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _state.Source = SourceCombo.SelectedIndex == 1 ? "aladin" : "yes24";
        BuildClient();
    }

    private void SaveSource_Click(object sender, RoutedEventArgs e)
    {
        _state.Source = SourceCombo.SelectedIndex == 1 ? "aladin" : "yes24";
        _state.TtbKey = TtbKeyBox.Text.Trim();
        _state.Save();
        BuildClient();
        SourceStatus.Text = "저장됨 · " + SourceStatus.Text;
    }

    // ══════════ 탭 1: 검색 ══════════

    private void Keyword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Search_Click(sender, e);
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        var kw = KeywordBox.Text.Trim();
        if (kw.Length == 0) return;

        var size = int.Parse(((ComboBoxItem)SizeCombo.SelectedItem).Content.ToString()!);
        EndSearch();
        _searchRequest = new CancellationTokenSource();
        var token = _searchRequest.Token;
        _searchAll = [];
        SearchGrid.ItemsSource = null;
        SearchStatus.Text = "검색 중…";
        try
        {
            var source = _client;
            var books = await source.SearchAsync(kw, size);
            if (token.IsCancellationRequested) return;
            _searchAll = books;
            foreach (var book in books) book.DetailSource = source;
            ApplySearchFilter();
            await CheckSearchRowsAsync(books, token);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex) { SearchStatus.Text = "검색 실패: " + ex.Message; }
    }

    private async Task CheckSearchRowsAsync(List<Book> books, CancellationToken token)
    {
        var queue = new Queue<Book>(books.OrderByDescending(b => b.PubOn));
        async Task CheckRowsAsync()
        {
            while (!token.IsCancellationRequested && queue.TryDequeue(out var book))
                await GetLookup(_searchLookups, book, token).Holdings;
        }
        await Task.WhenAll(CheckRowsAsync(), CheckRowsAsync());
    }

    private void EndSearch()
    {
        _searchRequest?.Cancel();
        _searchRequest?.Dispose();
        _searchRequest = null;
        _searchLookups.Clear();
    }

    private BookLookup GetLookup(Dictionary<Book, BookLookup> cache, Book book, CancellationToken token, bool selected = false)
    {
        if (!cache.TryGetValue(book, out var lookup) ||
            (selected && lookup.Holdings.IsCompleted &&
             (book.LibraryStatus.Contains("미확인") || book.LibraryStatus == "조회 실패" || DateTime.UtcNow - lookup.CheckedAt > TimeSpan.FromMinutes(2))))
            cache[book] = lookup = StartLookup(book, token);
        return lookup;
    }

    private BookLookup StartLookup(Book book, CancellationToken token)
    {
        var source = book.DetailSource ?? _client;
        async Task<BookDetail> ReadDetailAsync()
        {
            await _lookupSlots.WaitAsync(token);
            try { return await source.GetDetailAsync(book.GoodsId, token); }
            finally { _lookupSlots.Release(); }
        }
        var detail = ReadDetailAsync();
        return new(detail, ReadHoldingsAsync(book, detail, token));
    }

    private async Task<string> ReadHoldingsAsync(Book book, Task<BookDetail> detail, CancellationToken token)
    {
        book.LibraryStatus = "조회 중…";
        try
        {
            var isbn = AnyangLibraryClient.Isbn13((await detail).Isbn13);
            token.ThrowIfCancellationRequested();
            if (isbn.Length == 0)
            {
                book.LibraryStatus = "ISBN 미확인";
                return "ISBN을 확인할 수 없습니다. 안양도서관 탭에서 제목으로 검색하세요.";
            }
            await _lookupSlots.WaitAsync(token);
            List<LibraryCopy> copies;
            try
            {
                if (_localBranch == null)
                {
                    if (_libraryKey.Length == 0)
                    {
                        book.LibraryStatus = "인증키 필요";
                        return "도서관 설정에서 정보나루 인증키를 입력하세요.";
                    }
                    var holdings = await _national.HoldingsAsync(isbn, _targets, _libraryKey, token);
                    token.ThrowIfCancellationRequested();
                    int owned = holdings.Count(h => h.Owned == true);
                    int unknown = holdings.Count(h => h.Owned == null);
                    book.LibraryStatus = owned > 0 ? $"소장 {owned}곳" : unknown > 0 ? "소장 미확인" : "미소장 (동일 ISBN)";
                    if (holdings.Any(h => h.Available == true && h.Owned == true)) book.LibraryStatus += " · 대출 가능";
                    if (owned > 0 && unknown > 0) book.LibraryStatus += " · 일부 미확인";
                    var nationalLines = holdings.OrderByDescending(h => h.Owned).ThenByDescending(h => h.Available)
                        .Select(h => $"{h.Library.Name} · {h.Status}");
                    return $"ISBN {isbn}\n" + string.Join("\n", nationalLines);
                }
                copies = await _library.FindIsbnAsync(isbn, token, _localBranch);
            }
            finally { _lookupSlots.Release(); }
            token.ThrowIfCancellationRequested();
            if (copies.Count == 0)
            {
                book.LibraryStatus = "미소장 (동일 ISBN)";
                return $"ISBN {isbn}\n이 ISBN으로 조회된 소장본이 없습니다.";
            }
            var branches = copies.Select(c => c.Branch).Distinct().Count();
            book.LibraryStatus = copies.Any(c => c.Available) ? $"소장 {branches}곳 · 대출 가능" : $"소장 {branches}곳";
            var lines = copies.OrderByDescending(c => c.Available).ThenBy(c => c.Branch)
                .Select(c => $"{c.Branch} · {c.State}\n{c.Room}  {c.Shelf}");
            return $"ISBN {isbn}\n" + string.Join("\n\n", lines);
        }
        catch (Exception) when (token.IsCancellationRequested) { return ""; }
        catch (Exception ex)
        {
            book.LibraryStatus = "조회 실패";
            return $"소장 여부를 확인하지 못했습니다. {ex.Message}";
        }
    }

    private void SearchFilter_Changed(object sender, RoutedEventArgs e) => ApplySearchFilter();

    private void ApplySearchFilter()
    {
        var from = ParseMonth(FromBox.Text, false);
        var to = ParseMonth(ToBox.Text, true);
        var view = _searchAll.Where(b =>
        {
            if (SearchEbookOnly.IsChecked == true && !b.HasEbook) return false;
            if (from == null && to == null) return true;
            if (b.PubOn == null) return false;                 // 기간 지정 시 날짜 없는 책 제외
            if (from != null && b.PubOn < from) return false;
            if (to != null && b.PubOn > to) return false;
            return true;
        }).OrderByDescending(b => b.PubOn ?? DateTime.MinValue).ToList();

        SearchGrid.ItemsSource = view;
        SearchStatus.Text = $"{view.Count}권 (전체 {_searchAll.Count}권 중)";
    }

    // ══════════ 탭 2: 신간 (카테고리) ══════════

    private async void LoadNew_Click(object sender, RoutedEventArgs e)
    {
        if (_newLoadCancellation != null) return;
        var picked = CategoryPanel.Children.OfType<CheckBox>()
            .Where(cb => cb.IsChecked == true)
            .Select(cb => (Category)cb.Tag)
            .ToList();
        if (picked.Count == 0) { NewStatus.Text = "분류를 하나 이상 선택하세요."; return; }

        using var cancellation = new CancellationTokenSource();
        _newLoadCancellation = cancellation;
        var client = _client;
        LoadNewButton.IsEnabled = false;
        CancelNewButton.IsEnabled = true;
        SourcePanel.IsEnabled = false;
        CategoryPanel.IsEnabled = false;
        NewStatus.Text = "신간 전체 페이지를 불러오는 중…";
        var progress = new Progress<string>(message =>
        {
            if (_newLoadCancellation == cancellation && !cancellation.IsCancellationRequested)
                NewStatus.Text = message;
        });
        try
        {
            var collected = new List<Book>();
            var notices = new List<string>();
            // 분류별로 순서대로 읽어 동시 요청 폭주를 피한다. 실패한 분류는 명시한다.
            foreach (var c in picked)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                try
                {
                    var result = await client.NewByCategoryAsync(c, progress, cancellation.Token);
                    foreach (var b in result.Books) { b.Category = c.Name; b.DetailSource = client; }
                    collected.AddRange(result.Books);
                    if (result.Notice.Length > 0) notices.Add(result.Notice);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception ex) { notices.Add($"{c.Name} 조회 실패: {ex.Message}"); }
            }
            cancellation.Token.ThrowIfCancellationRequested();
            ClearNewLookups();
            _newRowRequest = new CancellationTokenSource();
            _newAll = collected
                .GroupBy(b => b.GoodsId).Select(g => g.First())   // 카테고리 간 중복 제거
                .ToList();
            _newNotice = string.Join(" / ", notices);
            _newLoadCancellation = null;
            ApplyNewFilter();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            NewStatus.Text = "조회 중지됨 · 이전 목록을 유지합니다.";
        }
        finally
        {
            _newLoadCancellation = null;
            LoadNewButton.IsEnabled = true;
            CancelNewButton.IsEnabled = false;
            SourcePanel.IsEnabled = true;
            CategoryPanel.IsEnabled = true;
        }
    }

    private void ClearNewLookups()
    {
        _newRowRequest?.Cancel();
        _newRowRequest?.Dispose();
        _newRowRequest = null;
        _newLookups.Clear();
    }

    private void NewGrid_LoadingRow(object sender, DataGridRowEventArgs e)
    {
        _newRows.Add(e.Row);
        CheckNewRows();
    }

    private void NewGrid_UnloadingRow(object sender, DataGridRowEventArgs e) => _newRows.Remove(e.Row);

    private void NewGrid_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue) CheckNewRows();
    }

    private void NewGrid_ScrollChanged(object sender, ScrollChangedEventArgs e) => CheckNewRows();

    private bool InNewViewport(DataGridRow row)
    {
        if (!row.IsVisible || !NewGrid.IsAncestorOf(row)) return false;
        var y = row.TranslatePoint(new Point(), NewGrid).Y;
        return y < NewGrid.ActualHeight && y + row.ActualHeight > 0;
    }

    private async void CheckNewRows()
    {
        if (_checkingNewRows) return;
        _checkingNewRows = true;
        try
        {
            // Wait for WPF to finish recycling rows before choosing the next book.
            await Dispatcher.Yield(DispatcherPriority.Background);
            async Task ReadVisibleRowsAsync()
            {
                while (_newRowRequest != null && NewGrid.IsVisible)
                {
                    var book = _newRows.Where(InNewViewport).OrderBy(row => row.GetIndex())
                        .Select(row => row.Item).OfType<Book>().FirstOrDefault(b => !_newLookups.ContainsKey(b));
                    if (book == null) return;
                    await GetLookup(_newLookups, book, _newRowRequest.Token).Holdings;
                }
            }
            await Task.WhenAll(ReadVisibleRowsAsync(), ReadVisibleRowsAsync());
        }
        finally { _checkingNewRows = false; }
    }

    private void CancelNew_Click(object sender, RoutedEventArgs e) => _newLoadCancellation?.Cancel();

    private void NewFilter_Changed(object sender, RoutedEventArgs e) => ApplyNewFilter();

    private void ApplyNewFilter()
    {
        _state.MarkNew(_newAll);
        var view = _newAll
            .Where(b => NewEbookOnly.IsChecked != true || b.HasEbook)
            .OrderByDescending(b => b.IsNew)                       // NEW 먼저
            .ThenByDescending(b => b.PubOn ?? DateTime.MinValue)
            .ToList();

        NewGrid.ItemsSource = view;
        if (_newLoadCancellation == null)
            NewStatus.Text = $"{view.Count}권 (수집 {_newAll.Count}권) · 🆕 새 책 {view.Count(b => b.IsNew)}권" +
                             (_newNotice.Length > 0 ? $" · {_newNotice}" : "");
    }

    private void MarkSeenNew_Click(object sender, RoutedEventArgs e)
    {
        _state.MarkSeen(_newAll);   // 본 집합에 추가 + 저장
        ApplyNewFilter();           // NEW 재판정(모두 해제) + 표시 갱신
    }

    // ══════════ 탭 3: 관심 키워드 ══════════

    private void WatchInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddWatch_Click(sender, e);
    }

    private void AddWatch_Click(object sender, RoutedEventArgs e)
    {
        var kw = WatchInput.Text.Trim();
        if (kw.Length == 0) return;
        if (!_state.Keywords.Contains(kw))
        {
            _state.Keywords.Add(kw);
            _state.Save();
            RefreshWatchList();
        }
        WatchInput.Clear();
    }

    private void RemoveWatch_Click(object sender, RoutedEventArgs e)
    {
        if (WatchList.SelectedItem is string kw)
        {
            _state.Keywords.Remove(kw);
            _state.Save();
            RefreshWatchList();
        }
    }

    private void RefreshWatchList() => WatchList.Items.Refresh();

    private async void CheckWatch_Click(object sender, RoutedEventArgs e)
    {
        if (_state.Keywords.Count == 0) { WatchStatus.Text = "관심 키워드를 먼저 추가하세요."; return; }

        WatchStatus.Text = "신간 확인 중…";
        WatchGrid.ItemsSource = null;
        try
        {
            var source = _client;
            var tasks = _state.Keywords.Select(async kw =>
            {
                var books = await source.SearchAsync(kw, 24);
                foreach (var b in books) { b.Category = kw; b.DetailSource = source; }
                return books;
            });
            _watchAll = (await Task.WhenAll(tasks))
                .SelectMany(x => x)
                .GroupBy(b => b.GoodsId).Select(g => g.First())
                .ToList();
        }
        catch (Exception ex)
        {
            WatchStatus.Text = "확인 실패: " + ex.Message;
            return;
        }
        ApplyWatchFilter();
    }

    private void ApplyWatchFilter()
    {
        var newCount = _state.MarkNew(_watchAll);
        var view = _watchAll
            .OrderByDescending(b => b.IsNew)
            .ThenByDescending(b => b.PubOn ?? DateTime.MinValue)
            .ToList();

        WatchGrid.ItemsSource = view;
        WatchStatus.Text = $"{view.Count}권 · 🆕 새 책 {newCount}권";
    }

    private void MarkSeenWatch_Click(object sender, RoutedEventArgs e)
    {
        _state.MarkSeen(_watchAll);
        ApplyWatchFilter();
    }

    // 확인 기록 전체 초기화 (신간·관심 공통) — 이후 모든 책이 다시 NEW
    private void ResetSeen_Click(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show(
            "확인 기록(이미 본 책)을 모두 지웁니다.\n신간·관심 키워드 목록의 책이 다시 NEW로 표시됩니다. 계속할까요?",
            "NEW 기록 초기화", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (r != MessageBoxResult.OK) return;

        _state.ClearSeen();
        ApplyNewFilter();
        ApplyWatchFilter();
    }

    // ══════════ 공유: 상세 / 브라우저 ══════════

    private DataGrid? ActiveGrid => MainTabs.SelectedIndex switch
    {
        0 => SearchGrid, 1 => NewGrid, 2 => WatchGrid, _ => null
    };

    private void MainTabs_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != MainTabs || DetailBorder == null) return;
        bool library = MainTabs.SelectedItem == LibraryTab;
        Grid.SetColumnSpan(MainTabs, library ? 3 : 1);
        DetailBorder.Visibility = DetailSplitter.Visibility = SourcePanel.Visibility =
            library ? Visibility.Collapsed : Visibility.Visible;
        ShowBook(ActiveGrid?.SelectedItem as Book);
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender == ActiveGrid) ShowBook(ActiveGrid.SelectedItem as Book);
    }

    private async void ShowBook(Book? b)
    {
        _detailRequest?.Cancel();
        _current = b;
        if (b == null)
        {
            DTitle.Text = DMeta.Text = DEbook.Text = DDesc.Text = DToc.Text = DLibrary.Text = "";
            return;
        }
        using var request = new CancellationTokenSource();
        _detailRequest = request;
        DLibrary.Text = "ISBN 확인 중…";
        DTitle.Text = b.Title;
        DMeta.Text = $"{b.Author} · {b.Publisher} · {b.PubDate} · {b.Price}원";
        DEbook.Text = "전자책: 확인 중…";
        DEbook.Foreground = System.Windows.Media.Brushes.Gray;
        DDesc.Text = "불러오는 중…";
        DToc.Text = "";
        try
        {
            var lookup = ActiveGrid switch
            {
                var grid when grid == NewGrid && _newRowRequest != null =>
                    GetLookup(_newLookups, b, _newRowRequest.Token, selected: true),
                var grid when grid == SearchGrid && _searchRequest != null =>
                    GetLookup(_searchLookups, b, _searchRequest.Token, selected: true),
                _ => StartLookup(b, request.Token)
            };
            var d = await lookup.Detail.WaitAsync(request.Token);
            if (request.IsCancellationRequested) return;
            DEbook.Text = d.HasEbook ? "📱 전자책(eBook) 있음" : "📕 종이책만";
            DEbook.Foreground = d.HasEbook
                ? System.Windows.Media.Brushes.LightGreen
                : System.Windows.Media.Brushes.LightGray;
            DDesc.Text = string.IsNullOrWhiteSpace(d.Description) ? "(책소개 없음)" : d.Description;
            DToc.Text = string.IsNullOrWhiteSpace(d.Toc) ? "(목차 없음)" : d.Toc;
            DLibrary.Text = "소장정보 조회 중…";
            var description = await lookup.Holdings.WaitAsync(request.Token);
            if (!request.IsCancellationRequested) DLibrary.Text = description;
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            DDesc.Text = "상세 불러오기 실패: " + ex.Message;
            DEbook.Text = "";
            DLibrary.Text = "서점 상세정보에서 ISBN을 가져오지 못했습니다.";
        }
        finally
        {
            if (_detailRequest == request) _detailRequest = null;
        }
    }

    private void OpenBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (_current is Book b)
            Process.Start(new ProcessStartInfo(b.Url) { UseShellExecute = true });
    }

    // "2025-01" / "2025.1" / "202501" → 시작일 또는 말일
    private static DateTime? ParseMonth(string s, bool endOfMonth)
    {
        s = s.Trim();
        if (s.Length == 0) return null;
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length < 4) return null;
        var year = int.Parse(digits[..4]);
        var month = digits.Length >= 6 ? int.Parse(digits.Substring(4, 2)) : (endOfMonth ? 12 : 1);
        month = Math.Clamp(month, 1, 12);
        return endOfMonth ? new DateTime(year, month, DateTime.DaysInMonth(year, month)) : new DateTime(year, month, 1);
    }
}
