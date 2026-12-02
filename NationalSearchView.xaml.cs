using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BookWatch;

internal record NationalBookRow(NaruBook Book, MemberHolding Holding);
public partial class NationalSearchView : UserControl
{
    internal NationwideLibrary Api { get; set; } = new();
    private List<MemberLibrary> _libraries = [];
    private string _key = "", _term = "";
    private CancellationTokenSource? _request;
    private List<NationalBookRow> _rows = [];
    private int _page, _last, _total;
    public NationalSearchView() => InitializeComponent();
    internal void Configure(List<MemberLibrary> libraries, string key)
    {
        Cancel();
        _libraries = libraries;
        _key = key;
        _term = "";
        _rows.Clear();
        Results.ItemsSource = null;
        _page = _last = 0;
        PageLabel.Text = "";
        Prev.IsEnabled = Next.IsEnabled = false;
        Status.Text = key == "" ? "도서관 설정에서 정보나루 인증키를 입력하세요." : "정보나루 서지 검색 결과를 선택 도서관과 대조합니다.";
    }
    internal void Cancel() => _request?.Cancel();
    private void TermDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) SearchClick(sender, e); }
    private async void SearchClick(object sender, RoutedEventArgs e)
    {
        var term = Term.Text.Trim();
        if (term.Length == 0) { Status.Text = "키워드 또는 ISBN을 입력하세요."; return; }
        await Load(term, 1);
    }
    private async void PreviousClick(object sender, RoutedEventArgs e) => await Load(_term, _page - 1);
    private async void NextClick(object sender, RoutedEventArgs e) => await Load(_term, _page + 1);
    private void FilterClick(object sender, RoutedEventArgs e) { if (_request == null && _page > 0) ShowRows(); }

    private async Task Load(string term, int page)
    {
        if (_key.Length == 0 || _libraries.Count == 0) { Status.Text = "도서관 설정에서 조회할 도서관과 인증키를 지정하세요."; return; }
        Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        var token = request.Token;
        Prev.IsEnabled = Next.IsEnabled = false;
        Status.Text = "정보나루 검색 중…";
        var libs = _libraries;
        var key = _key;
        try
        {
            var (total, books) = await Api.SearchAsync(term, page, key, token);
            var rows = new List<NationalBookRow>();
            foreach (var book in books)
            {
                token.ThrowIfCancellationRequested();
                Status.Text = $"선택 도서관 소장 조회 중 · {book.Title}";
                var isbn = AnyangLibraryClient.Isbn13(book.Isbn);
                var holdings = isbn == "" ? libs.Select(l => new MemberHolding(l, null, null, "ISBN 미확인")).ToList()
                    : await Api.HoldingsAsync(isbn, libs, key, token);
                rows.AddRange(holdings.Select(h => new NationalBookRow(book, h)));
            }
            token.ThrowIfCancellationRequested();
            _rows = rows;
            _term = term;
            _page = page;
            _last = Math.Max(1, (int)Math.Ceiling(total / 10d));
            _total = total;
            PageLabel.Text = $"{page:N0} / {_last:N0}쪽";
            ShowRows();
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text = $"조회 실패 · {ex.Message}" + (_page > 0 ? $" · 기존 {_page}쪽 결과 표시 중" : ""); }
        finally
        {
            if (_request == request)
            {
                _request = null;
                Prev.IsEnabled = _page > 1;
                Next.IsEnabled = _page < _last;
            }
        }
    }
    private void ShowRows()
    {
        var rows = _rows.Where(r => OnlyHeld.IsChecked != true || r.Holding.Owned != false).ToList();
        Results.ItemsSource = rows;
        Status.Text = _total == 0 ? "검색 결과가 없습니다." :
            $"정보나루 서지 {_total:N0}건 · 이 페이지 소장 {_rows.Count(r => r.Holding.Owned == true)}건 · 미확인 {_rows.Count(r => r.Holding.Owned == null)}건";
    }
}
