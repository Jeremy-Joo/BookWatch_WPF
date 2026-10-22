using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BookWatch;

public partial class MainWindow : Window
{
    private readonly AppState _state = AppState.Load();
    private IBookSource _client = new Yes24Client();

    private List<Book> _searchAll = new();   // 탭별 원본(필터 전) 목록
    private List<Book> _newAll = new();
    private List<Book> _watchAll = new();
    private Book? _current;                    // 상세/브라우저 대상
    private CancellationTokenSource? _newLoadCancellation;
    private string _newNotice = "";

    public MainWindow()
    {
        InitializeComponent();

        // 신간 탭 분류 체크박스 동적 생성
        foreach (var c in Categories.All)
            CategoryPanel.Children.Add(new CheckBox { Content = c.Name, Tag = c });

        WatchList.ItemsSource = _state.Keywords;
        RefreshWatchList();

        // 데이터 소스 설정 복원 + 클라이언트 구성
        SourceCombo.SelectedIndex = _state.Source == "aladin" ? 1 : 0;
        TtbKeyBox.Text = _state.TtbKey;
        BuildClient();
        Closed += (_, _) => _newLoadCancellation?.Cancel();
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
        SearchStatus.Text = "검색 중…";
        SearchGrid.ItemsSource = null;
        try
        {
            _searchAll = await _client.SearchAsync(kw, size);
        }
        catch (Exception ex)
        {
            SearchStatus.Text = "검색 실패: " + ex.Message;
            return;
        }
        ApplySearchFilter();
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
                    foreach (var b in result.Books) b.Category = c.Name;
                    collected.AddRange(result.Books);
                    if (result.Notice.Length > 0) notices.Add(result.Notice);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception ex) { notices.Add($"{c.Name} 조회 실패: {ex.Message}"); }
            }
            cancellation.Token.ThrowIfCancellationRequested();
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
            var tasks = _state.Keywords.Select(async kw =>
            {
                var books = await _client.SearchAsync(kw, 24);
                foreach (var b in books) b.Category = kw;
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

    private async void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (((DataGrid)sender).SelectedItem is not Book b) return;
        _current = b;
        DTitle.Text = b.Title;
        DMeta.Text = $"{b.Author} · {b.Publisher} · {b.PubDate} · {b.Price}원";
        DEbook.Text = "전자책: 확인 중…";
        DEbook.Foreground = System.Windows.Media.Brushes.Gray;
        DDesc.Text = "불러오는 중…";
        DToc.Text = "";
        try
        {
            var d = await _client.GetDetailAsync(b.GoodsId);
            DEbook.Text = d.HasEbook ? "📱 전자책(eBook) 있음" : "📕 종이책만";
            DEbook.Foreground = d.HasEbook
                ? System.Windows.Media.Brushes.LightGreen
                : System.Windows.Media.Brushes.LightGray;
            DDesc.Text = string.IsNullOrWhiteSpace(d.Description) ? "(책소개 없음)" : d.Description;
            DToc.Text = string.IsNullOrWhiteSpace(d.Toc) ? "(목차 없음)" : d.Toc;
        }
        catch (Exception ex)
        {
            DDesc.Text = "상세 불러오기 실패: " + ex.Message;
            DEbook.Text = "";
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
