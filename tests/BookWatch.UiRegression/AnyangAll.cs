using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BookWatch;

internal static partial class Program
{
    /// <summary>안양도서관 모의 응답. 1~1203번 책, 마지막 쪽에 1번 책이 한 번 더 나온다.</summary>
    private sealed class AnyangFixture : HttpMessageHandler
    {
        public const int Books = 1203;
        public int FailPage;
        public bool HoldCopies;
        public List<string> Searches { get; } = [];
        public static string Year(int id) => id % 100 == 0 ? "" : (2000 + id * 7 % 27).ToString();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string query = Uri.UnescapeDataString(request.RequestUri!.Query);
            int Number(string name) => int.Parse(Regex.Match(query, name + @"=(\d+)").Groups[1].Value);
            string html;
            if (query.Contains("speciesKey="))
            {
                int id = Number("speciesKey");
                if (HoldCopies && id > 20) await Task.Delay(Timeout.Infinite, token);
                string Row(string branch, string state) => $"<tr><td>{branch}</td><td>{state}</td><td>자료실</td><td>005</td></tr>";
                html = "<div class='thisBook-libraryList'><table><thead><tr><th>도서관</th><th>대출상태</th><th>자료실</th><th>청구기호</th></tr></thead><tbody>" +
                    Row("벌말도서관", id % 3 == 0 ? "대출가능" : "대출중") + (id % 2 == 0 ? Row("석수도서관", "대출불가") : "") + "</tbody></table></div>";
            }
            else
            {
                lock (Searches) Searches.Add(query);
                int page = Number("currentPageNo"), size = Number("searchDisplay");
                if (page == FailPage) throw new HttpRequestException("simulated failure");
                bool subject = request.RequestUri.AbsolutePath.EndsWith("/aggsBookList.do");
                string group = subject ? "Aggs" : "Adv";
                var years = Regex.Match(query, $@"search{group}FromPubYear=(\d+)&search{group}ToPubYear=(\d+)");
                var found = Enumerable.Range(1, Books).Append(1).Where(id => !years.Success ||
                    int.TryParse(Year(id), out int y) && y >= int.Parse(years.Groups[1].Value) && y <= int.Parse(years.Groups[2].Value)).ToList();
                var ids = found.Skip((page - 1) * size).Take(size);
                html = (subject ? $"<script>$('#totalCnt').text('{found.Count:N0}');</script>" : $"<span id='totalCnt'>{found.Count:N0}</span>") + string.Concat(ids.Select(id =>
                    $"<div class='bookData'><a class='book_name kor on' onclick=\"fnDetail('{id}', '', 'MO');\">책 {id}</a>" +
                    $"<ul><li><span>저자</span> : 저자</li><li><span>발행년도</span> : {Year(id)}</li></ul></div>"));
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8) };
        }
    }

    private static List<LibraryRow> RowsOf(AnyangSearchView view) => ((DataGrid)view.FindName("Results")).Items.Cast<LibraryRow>().ToList();

    private static void CheckYears(List<LibraryRow> rows, bool descending)
    {
        var years = rows.Select(r => r.Edition.YearNumber).ToList();
        var known = years.TakeWhile(y => y != null).Select(y => y!.Value).ToList();
        Check(years.Skip(known.Count).All(y => y == null), "books without a year come last");
        Check(known.Zip(known.Skip(1)).All(p => descending ? p.First >= p.Second : p.First <= p.Second), "year order across all results");
    }

    private static async Task CheckAnyangAll()
    {
        var fixture = new AnyangFixture();
        var view = new AnyangSearchView { Client = new AnyangLibraryClient(new HttpClient(fixture)) };
        var window = new Window { Content = view, Width = 1200, Height = 700, Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            T Find<T>(string name) => (T)view.FindName(name);
            var status = Find<TextBlock>("Status");
            var stop = Find<Button>("Stop");
            var all = Find<CheckBox>("All");
            var available = Find<CheckBox>("Available");
            var sort = Find<ComboBox>("Sort");
            var grid = Find<DataGrid>("Results");
            void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Task Idle() => Until(() => stop.Visibility != Visibility.Visible, () => status.Text.Replace("실패", "fail"));

            Find<TextBox>("Term").Text = "시험";
            Click("SearchButton");
            await Idle();
            Check(RowsOf(view).Select(r => r.Index).Distinct().Count() == 10 && Find<Button>("Next").IsEnabled, "page mode unchanged: " + status.Text);
            sort.SelectedIndex = 1;
            await Idle();
            Check(fixture.Searches[^1].Contains("searchArticle=PUBYEAR") && fixture.Searches[^1].Contains("searchOrder=DESC"), "page mode sorts on the server");
            sort.SelectedIndex = 0;
            await Idle();

            fixture.Searches.Clear();
            all.IsChecked = true;
            await Idle();
            var rows = RowsOf(view);
            Check(fixture.Searches.Count == 3 && fixture.Searches.All(q => q.Contains("searchDisplay=500")), "bulk requests");
            Check(rows.Count == 1203 + 601 && rows.Select(r => r.Edition.Key).Distinct().Count() == 1203, "every book and copy: " + status.Text);
            Check(rows.Select(r => r.Index).SequenceEqual(rows.Select(r => r.Index).Order()), "default order");
            Check(status.Text.Contains("중복 1건 제외") && !status.Text.Contains("미수신") && !status.Text.Contains("미확인"), status.Text);
            Check(Find<Button>("Next").Visibility == Visibility.Collapsed, "paging hidden");

            sort.SelectedIndex = 1;
            CheckYears(RowsOf(view), true);
            sort.SelectedIndex = 2;
            CheckYears(RowsOf(view), false);
            available.IsChecked = true;
            rows = RowsOf(view);
            Check(rows.Count == 401 && rows.All(r => r.Copy.Available), "available only, over all results: " + status.Text);
            CheckYears(rows, false);
            available.IsChecked = false;
            Check(RowsOf(view).Count == 1804 && fixture.Searches.Count == 3, "sort and filter do not query again");
            sort.SelectedIndex = 0;
            Check(RowsOf(view)[0].Edition.Key == "1", "back to default order");

            // 필터와 정렬을 켠 채로 조회해도 도착하는 행에 그대로 적용된다.
            available.IsChecked = true;
            sort.SelectedIndex = 1;
            Click("SearchButton");
            await Idle();
            Check(RowsOf(view).Count == 401, "filter while loading");
            CheckYears(RowsOf(view), true);
            available.IsChecked = false;

            fixture.HoldCopies = true;
            Click("SearchButton");
            await Until(() => status.Text.Contains("20 / 1,203"), () => status.Text);
            Click("Stop");
            await Idle();
            Check(RowsOf(view).Select(r => r.Index).Distinct().Count() == 1203 && status.Text.Contains("대출 상태 미확인 1,183권"), "stop keeps results: " + status.Text);
            fixture.HoldCopies = false;

            fixture.FailPage = 2;
            Click("SearchButton");
            await Idle();
            Check(RowsOf(view).Select(r => r.Index).Distinct().Count() == 500 && status.Text.Contains("목록 일부만 조회됨"), "partial list is explicit: " + status.Text);
            fixture.FailPage = 0;

            // 발행년 범위
            void Years(string from, string to) { Find<TextBox>("FromYear").Text = from; Find<TextBox>("ToYear").Text = to; }
            int InRange(int from, int to) => Enumerable.Range(1, AnyangFixture.Books).Count(id => int.TryParse(AnyangFixture.Year(id), out int y) && y >= from && y <= to);
            foreach (bool subject in new[] { false, true })
            {
                Find<ComboBox>("Mode").SelectedIndex = subject ? 1 : 0;
                foreach (var (from, to, label) in new[] { ("2010", "2012", "2010년~2012년"), ("2015", "", "2015년~"), ("", "2005", "~2005년"), ("2020", "2020", "2020년") })
                {
                    Years(from, to);
                    Click("SearchButton");
                    await Idle();
                    int low = from == "" ? 1000 : int.Parse(from), high = to == "" ? 9999 : int.Parse(to);
                    rows = RowsOf(view);
                    Check(rows.All(r => r.Edition.YearNumber >= low && r.Edition.YearNumber <= high) &&
                        rows.Select(r => r.Index).Distinct().Count() == InRange(low, high) && status.Text.StartsWith($"발행년 {label} · "), $"{label}: {status.Text}");
                    CheckYears(rows, true);
                }
                available.IsChecked = true;
                Check(RowsOf(view).All(r => r.Copy.Available && r.Edition.YearNumber == 2020), "available only within the range");
                available.IsChecked = false;
            }
            Find<ComboBox>("Mode").SelectedIndex = 0;
            int sent = fixture.Searches.Count;
            foreach (var (from, to) in new[] { ("20", ""), ("abcd", ""), ("2022", "2020") })
            {
                Years(from, to);
                Click("SearchButton");
                Check(fixture.Searches.Count == sent && stop.Visibility != Visibility.Visible && status.Text.Contains("발행년"), "invalid range is rejected: " + status.Text);
            }
            Years("2010", "2012");
            all.IsChecked = false;
            await Idle();
            Click("SearchButton");
            await Idle();
            Click("Next");
            await Idle();
            Check(RowsOf(view).All(r => r.Edition.YearNumber is >= 2010 and <= 2012) && Find<TextBlock>("PageLabel").Text.StartsWith("2 /"), "range is kept across pages");
            Years("", "");
            Click("SearchButton");
            await Idle();
            Check(RowsOf(view).Select(r => r.Index).Distinct().Count() == 10 && Find<Button>("Next").IsVisible && Find<Button>("Next").IsEnabled, "back to pages");
            Console.WriteLine("PASS · 안양 전체 조회: 500건 단위 수집, 중복 제외, 발행년 정렬, 대출 가능 필터, 발행년 범위, 중지, 일부 실패, 페이지 복귀");
        }
        finally { window.Close(); }
    }

    // Opt-in: 실제 안양도서관 사이트로 전체 조회를 확인한다.
    private static async Task CheckLiveAnyangAll()
    {
        var view = new AnyangSearchView();
        var window = new Window { Content = view, Width = 1200, Height = 700, Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            T Find<T>(string name) => (T)view.FindName(name);
            var status = Find<TextBlock>("Status");
            var stop = Find<Button>("Stop");
            Find<CheckBox>("All").IsChecked = true;
            Find<ComboBox>("Sort").SelectedIndex = 1;
            foreach (bool subject in new[] { false, true })
            {
                Find<ComboBox>("Mode").SelectedIndex = subject ? 1 : 0;
                Find<ComboBox>("Branch").SelectedValue = subject ? "MF" : "ALL";
                Find<TextBox>("Term").Text = "파이썬";
                Find<CheckBox>("Available").IsChecked = false;
                var clock = Stopwatch.StartNew();
                Find<Button>("SearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => stop.Visibility != Visibility.Visible, () => status.Text);
                var rows = RowsOf(view);
                Check(rows.Select(r => r.Index).Distinct().Count() > 100 && !status.Text.Contains("미수신"), status.Text);
                CheckYears(rows, true);
                Console.WriteLine($"{(subject ? "주제 005 · 벌말" : "파이썬 · 전체 지점")} · {clock.Elapsed.TotalSeconds:N0}초 · {status.Text}");
                // 서버가 거른 결과를, 전체 결과에서 직접 센 것과 비교한다.
                int expected = rows.Where(r => r.Edition.YearNumber is >= 2020 and <= 2022).Select(r => r.Edition.Key).Distinct().Count();
                Find<TextBox>("FromYear").Text = "2020";
                Find<TextBox>("ToYear").Text = "2022";
                Find<Button>("SearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => stop.Visibility != Visibility.Visible, () => status.Text);
                rows = RowsOf(view);
                Check(rows.All(r => r.Edition.YearNumber is >= 2020 and <= 2022) && rows.Select(r => r.Index).Distinct().Count() == expected, $"live range {expected}: {status.Text}");
                Console.WriteLine($"  {status.Text} (직접 센 값 {expected}권)");
                Find<TextBox>("FromYear").Text = Find<TextBox>("ToYear").Text = "";
                Find<CheckBox>("Available").IsChecked = true;
                Check(RowsOf(view) is { Count: > 0 } loanable && loanable.All(r => r.Copy.Available), "available only");
                CheckYears(RowsOf(view), true);
                Console.WriteLine($"  대출 가능만 · {status.Text}");
            }
        }
        finally { window.Close(); }
    }
}
