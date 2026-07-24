using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BookWatch;

public partial class MainWindow : Window
{
    private readonly Yes24Client _client = new();
    private List<Book> _all = new();

    public MainWindow()
    {
        InitializeComponent();
    }

    private void Keyword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Search_Click(sender, e);
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        var kw = KeywordBox.Text.Trim();
        if (kw.Length == 0) return;

        var size = int.Parse(((ComboBoxItem)SizeCombo.SelectedItem).Content.ToString()!);
        StatusText.Text = "검색 중…";
        Grid.ItemsSource = null;
        try
        {
            _all = await _client.SearchAsync(kw, size);
        }
        catch (Exception ex)
        {
            StatusText.Text = "검색 실패: " + ex.Message;
            return;
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var from = ParseMonth(FromBox.Text, false);
        var to = ParseMonth(ToBox.Text, true);
        var view = _all.Where(b =>
        {
            if (from == null && to == null) return true;
            if (b.PubOn == null) return false;                 // 기간 지정 시 날짜 없는 책 제외
            if (from != null && b.PubOn < from) return false;
            if (to != null && b.PubOn > to) return false;
            return true;
        }).OrderByDescending(b => b.PubOn ?? DateTime.MinValue).ToList();

        Grid.ItemsSource = view;
        StatusText.Text = $"{view.Count}권 (전체 {_all.Count}권 중)";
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

    private async void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Grid.SelectedItem is not Book b) return;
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
        if (Grid.SelectedItem is Book b)
            Process.Start(new ProcessStartInfo(b.Url) { UseShellExecute = true });
    }
}
