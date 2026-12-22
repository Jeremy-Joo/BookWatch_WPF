using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using BookWatch;

internal static partial class Program
{
    /// <summary>안양도서관 + 정보나루 장서 목록 모의 응답. 책 1~120, 벌말은 전부, 석수는 짝수, 스마트도서관(MK)은 10의 배수를 소장한다.</summary>
    private sealed class RegisteredFixture : HttpMessageHandler
    {
        public int Month = 11, Downloads, Copies;
        public string FailCode = "";
        public static string Isbn(int id) => (9788900000000 + id).ToString();
        // 1~120번이 2025-01부터 12개월에 고르게 등록됨. 5번은 일괄 이관일, 6번은 석수에 두 번 등록, 7번은 자료 없음.
        public static string Date(int id) => id == 5 ? "2012-06-06" : $"2025-{(id - 1) % 12 + 1:00}-{id % 28 + 1:00}";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
            return new(HttpStatusCode.OK) { Content = new StringContent(Respond(uri, body), Encoding.UTF8) };
        }

        private string Respond(Uri uri, string body)
        {
            string query = Uri.UnescapeDataString(uri.Query);
            int Number(string name) => int.Parse(Regex.Match(query, name + @"=(\d+)").Groups[1].Value);
            var ids = Enumerable.Range(1, 120);
            switch (uri.AbsolutePath)
            {
                case "/openDataL": return "<input type=\"hidden\" name=\"_csrf\" value=\"token\" />";
                case "/openDataV":
                    Check(body.Contains("_csrf=token"), "csrf token is sent");
                    string code = Regex.Match(body, @"libcode=(\d+)").Groups[1].Value;
                    return code == FailCode ? "<html>오류</html>" : $"<a>장서 대출목록 (2026년 {Month}월)</a> <a data-url='/comn/fileDownload?cn={code}'></a><a>장서 대출목록 (2026년 01월)</a><a data-url='/comn/fileDownload?cn=1'></a>";
                case "/comn/fileDownload":
                    Interlocked.Increment(ref Downloads);
                    int source = Number("cn");
                    if (source == 20000) ids = ids.Where(id => id % 2 == 0);
                    return "\uFEFF\"번호\",\"도서명\",\"ISBN\",\"등록일자\",\r\n" + string.Concat(ids.Where(id => id != 7).Select(id =>
                        $"\"{id}\",\"제목, \"\"따옴표\"\"\n줄바꿈\",\"{Isbn(id)}\",\"{Date(id)}\",\r\n" +
                        (id == 6 && source == 20000 ? $"\"0\",\"복본\",\"{Isbn(id)}\",\"2026-10-15\",\r\n" : "")));
            }
            if (query.Contains("speciesKey="))
            {
                Interlocked.Increment(ref Copies);
                int id = Number("speciesKey");
                string Row(string branch, string name) => $"<tr class='{branch}'><td>{name}</td><td>{(id % 3 == 0 ? "대출가능" : "대출중")}</td><td>자료실</td><td>005</td></tr>";
                return "<div class='thisBook-libraryList'><table><thead><tr><th>도서관</th><th>대출상태</th><th>자료실</th><th>청구기호</th></tr></thead><tbody>" +
                    Row("MF", "벌말도서관(휴관)") + (id % 2 == 0 ? Row("MA", "석수도서관") : "") + (id % 10 == 0 ? Row("MK", "안양역스마트도서관") : "") + "</tbody></table></div>";
            }
            return "<span id='totalCnt'>120</span>" + string.Concat(ids.Skip((Number("currentPageNo") - 1) * Number("searchDisplay")).Take(Number("searchDisplay")).Select(id =>
                $"<div class='bookData'><a class='book_name kor on' onclick=\"fnDetail('{id}', '{Isbn(id)}', 'MO');\">책 {id}</a><ul><li><span>발행년도</span> : 2024</li></ul></div>"));
        }
    }

    private static void CheckRegisteredOrder(List<LibraryRow> rows, bool descending)
    {
        var dates = rows.Select(r => r.RegisteredDates.LastOrDefault()).ToList();
        var known = dates.TakeWhile(d => d != 0).ToList();
        Check(known.Count > 0 && dates.Skip(known.Count).All(d => d == 0), "rows without a registration date come last");
        Check(known.Zip(known.Skip(1)).All(p => descending ? p.First >= p.Second : p.First <= p.Second), "registration order");
    }

    private static async Task CheckAnyangRegistered()
    {
        string folder = Path.Combine(Path.GetTempPath(), "BookWatchTest-" + Guid.NewGuid());
        var fixture = new RegisteredFixture();
        var http = new HttpClient(fixture);
        var view = new AnyangSearchView { Client = new(http), Registrations = new(http, folder) };
        var window = new Window { Content = view, Width = 1200, Height = 700, Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            T Find<T>(string name) => (T)view.FindName(name);
            var status = Find<TextBlock>("Status");
            var note = Find<TextBlock>("RegistrationStatus");
            var stop = Find<Button>("Stop");
            var all = Find<CheckBox>("All");
            var sort = Find<ComboBox>("Sort");
            void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Task Idle() => WaitUntil(() => stop.Visibility != Visibility.Visible);
            async Task Update() { Click("RegistrationButton"); await WaitUntil(() => !note.Text.Contains("받는 중") && !Equals(Find<Button>("RegistrationButton").Content, "받기 중지")); }
            void Months(string from, string to) { Find<TextBox>("FromMonth").Text = from; Find<TextBox>("ToMonth").Text = to; }
            async Task Search() { Click("SearchButton"); await Idle(); }
            int Books() => RowsOf(view).Select(r => r.Index).Distinct().Count();

            await WaitUntil(() => note.Text.Contains("먼저 받으세요"));
            Find<TextBox>("Term").Text = "시험";
            Months("2025-03", "");
            await Search();
            Check(status.Text.Contains("등록일 자료 받기") && RowsOf(view).Count == 0, "data is required first: " + status.Text);
            Months("", "");
            sort.SelectedIndex = 3;
            Check(sort.SelectedIndex == 0 && status.Text.Contains("등록일 자료 받기"), "sort needs data: " + status.Text);

            await Search();
            Check(RowsOf(view).All(r => r.Registered == ""), "no dates before the download");
            fixture.FailCode = "20007";
            await Update();
            Check(fixture.Downloads == 10 && note.Text.Contains("벌말도서관") && note.Text.Contains("일부 지점"), "failed branch is named: " + note.Text);
            fixture.FailCode = "";
            await Update();
            Check(fixture.Downloads == 11 && note.Text.Contains("2026년 11월") && !note.Text.Contains("일부"), "only the missing branch is fetched: " + note.Text);
            Check(RowsOf(view)[0].Registered == "2025-01-02", "visible rows pick up dates: " + RowsOf(view)[0]);
            await Update();
            Check(fixture.Downloads == 11 && note.Text.Contains("이미 최신"), note.Text);
            fixture.Month = 12;
            await Update();
            Check(fixture.Downloads == 22 && note.Text.Contains("2026년 12월"), "a new month is fetched: " + note.Text);
            var reloaded = new AnyangRegistrations(http, folder);
            reloaded.Load();
            Check(reloaded.Complete && reloaded.Month == 202612 && reloaded.Find("MF", RegisteredFixture.Isbn(1)).SequenceEqual([20250102]), "saved data round trip");

            sort.SelectedIndex = 3;
            await Idle();
            var rows = RowsOf(view);
            Check(all.IsChecked == true && Books() == 120, "registration order switches to all books: " + status.Text);
            CheckRegisteredOrder(rows, true);
            Check(rows[0].Edition.Key == "6" && rows[0].Copy.Code == "MA" && rows[0].Registered == "2025-06-07, 2026-10-15", "several dates: " + rows[0].Registered);
            Check(rows.Single(r => r.Edition.Key == "5").Registered == "2012-06-06 이전", "migration date label");
            Check(rows.Where(r => r.Copy.Code == "MK" || r.Edition.Key == "7").All(r => r.Registered == ""), "unknown dates stay empty");
            sort.SelectedIndex = 4;
            CheckRegisteredOrder(RowsOf(view), false);
            all.IsChecked = false;
            Check(all.IsChecked == true && stop.Visibility != Visibility.Visible && status.Text.Contains("전체 보기에서만"), status.Text);

            int before = fixture.Copies;
            Months("2025-03", "2025.4");
            await Search();
            rows = RowsOf(view);
            Check(Books() == 20 && fixture.Copies - before == 20 && rows.All(r => r.RegisteredDates.Any(d => d / 100 is 202503 or 202504)), "month range, fewer copy requests: " + status.Text);
            Check(status.Text.StartsWith("등록월 2025-03~2025-04 · ") && rows.All(r => r.Copy.Code != "MK"), status.Text);
            Find<CheckBox>("Available").IsChecked = true;
            Check(RowsOf(view) is { Count: > 0 } loanable && loanable.All(r => r.Copy.Available), "available only within the range");
            Find<CheckBox>("Available").IsChecked = false;
            Months("202610", "");
            await Search();
            Check(RowsOf(view).Single() is { Copy.Code: "MA" }, "only the copy registered in the range");
            Months("", "2024");
            await Search();
            Check(RowsOf(view).Single().Edition.Key == "5", "a year alone covers the whole year");
            foreach (var (from, to) in new[] { ("2025-13", ""), ("25-01", ""), ("2025-05", "2025-04") })
            {
                Months(from, to);
                await Search();
                Check(status.Text.Contains("등록월") && RowsOf(view).Count == 1, "invalid month is rejected: " + status.Text);
            }
            Months("2025-01", "");
            Find<ComboBox>("Branch").SelectedValue = "MK";
            await Search();
            Check(status.Text.Contains("제공되지 않습니다"), "smart library: " + status.Text);
            Console.WriteLine("PASS · 안양 등록일: 자료 받기·갱신·일부 실패, 표시, 정렬, 등록월 범위, 전체 보기 연동");
        }
        finally { window.Close(); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    // Opt-in: 실제 정보나루 자료를 임시 폴더에 받아(약 220MB) 실제 검색 결과와 대조한다.
    private static async Task CheckLiveAnyangRegistered()
    {
        string folder = Path.Combine(Path.GetTempPath(), "BookWatchTest-" + Guid.NewGuid());
        var view = new AnyangSearchView { Registrations = new(null, folder) };
        var window = new Window { Content = view, Width = 1200, Height = 700, Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            T Find<T>(string name) => (T)view.FindName(name);
            var status = Find<TextBlock>("Status");
            var clock = Stopwatch.StartNew();
            var (updated, failed) = await Task.Run(() => view.Registrations.UpdateAsync(null, CancellationToken.None));
            Check(updated == 11 && failed.Count == 0, $"{updated}곳, 실패 {string.Join(", ", failed)}");
            Console.WriteLine($"11개관 {view.Registrations.Month} · {clock.Elapsed.TotalSeconds:N0}초 · 저장 {new DirectoryInfo(folder).GetFiles().Sum(f => f.Length) / 1048576.0:N1}MB");
            Find<TextBox>("Term").Text = "파이썬";
            Find<TextBox>("FromMonth").Text = "2026-01";
            Find<ComboBox>("Sort").SelectedIndex = 3;
            Find<Button>("SearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Find<Button>("Stop").Visibility != Visibility.Visible, () => status.Text);
            var rows = RowsOf(view);
            Check(rows.Count > 0 && rows.All(r => r.RegisteredDates.Any(d => d >= 20260101)), status.Text);
            CheckRegisteredOrder(rows, true);
            Console.WriteLine(status.Text);
            foreach (var r in rows.Take(5)) Console.WriteLine($"  {r.Registered} · {r.Copy.Branch} · {r.Edition.Year} · {r.Edition.Title}");
        }
        finally { window.Close(); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
