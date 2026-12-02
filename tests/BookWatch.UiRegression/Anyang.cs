using System.Windows;
using System.Windows.Controls;
using BookWatch;

internal static partial class Program
{
    // Opt-in public catalogue check. Runs on the WPF dispatcher without changing saved settings.
    private static async Task CheckAnyang(MainWindow window)
    {
        window.Opacity = 0;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Show();
        var source = typeof(MainWindow).GetField("_client", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        source.SetValue(window,new Yes24Client());
        var grid = (DataGrid)window.FindName("SearchGrid");
        var holdings = (TextBlock)window.FindName("DLibrary");
        ((TextBox)window.FindName("KeywordBox")).Text = "코틀린 스프링 부트로 개발은 처음인데요";
        ((Button)window.FindName("BookSearchButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var searchStatus = (TextBlock)window.FindName("SearchStatus");
        Book? BookRow() => grid.Items.OfType<Book>().FirstOrDefault(b => b.GoodsId == "171651782");
        await Until(() => BookRow()?.LibraryStatus.StartsWith("소장 ") == true,
            () => $"{searchStatus.Text} {string.Join(", ", grid.Items.OfType<Book>().Select(b => b.Title + " " + b.LibraryStatus))}");
        var book = BookRow()!;
        var column = grid.Columns.Single(c => c.Header?.ToString() == "안양도서관");
        Check(grid.SelectedIndex == -1 && column.OnCopyingCellClipboardContent(book)?.ToString() == book.LibraryStatus,
            "library status in the search list before selecting a row");
        Console.WriteLine($"YES24 검색 결과 · {book.Title} · {book.LibraryStatus}");
        grid.SelectedItem = book;
        await Until(() => holdings.Text.Contains("벌말도서관"), () => holdings.Text);
        Console.WriteLine(holdings.Text);
        var byBranch = await new AnyangLibraryClient().FindIsbnAsync("9788966265138", CancellationToken.None, "MF");
        Check(byBranch.Count > 0 && byBranch.All(c => c.Branch == "벌말도서관"), "public catalogue restricted to Beolmal");
        var tabs = (TabControl)window.FindName("MainTabs");
        tabs.SelectedIndex = 3;
        var view = (AnyangSearchView)window.FindName("LibraryView");
        T Find<T>(string n) => (T)view.FindName(n);
        var rows = Find<DataGrid>("Results");
        var status = Find<TextBlock>("Status");
        var label = Find<TextBlock>("PageLabel");
        var term = Find<TextBox>("Term");
        void Click(string n) => Find<Button>(n).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Loaded() => await Until(() => !status.Text.Contains("조회 중"), () => status.Text);
        string Title() => rows.Columns[0].OnCopyingCellClipboardContent(rows.Items[0])?.ToString() ?? "";
        term.Text = "PLC";
        Click("SearchButton");
        await Loaded();
        Check(rows.Items.Count > 0 && Find<Button>("Next").IsEnabled && !status.Text.Contains("실패"),status.Text);
        string first = Title();
        Click("Next");
        await Loaded();
        Check(label.Text.StartsWith("2 /") && rows.Items.Count > 0 && Title() != first, label.Text + " " + status.Text);
        Console.WriteLine($"페이지 이동: {first} → {Title()} ({label.Text})");
        Click("Prev");
        await Loaded();
        Check(Title() == first, "previous returns to first page");
        Find<ComboBox>("Mode").SelectedIndex = 1;
        Find<ComboBox>("Branch").SelectedValue = "MF";
        Click("SearchButton");
        await Loaded();
        Check(rows.Items.Count > 0 && !status.Text.Contains("실패"), status.Text);
        Find<CheckBox>("Available").IsChecked = true;
        foreach (var row in rows.Items)
        {
            Check(rows.Columns[1].OnCopyingCellClipboardContent(row)?.ToString() == "벌말도서관","branch filter");
            Check(rows.Columns[2].OnCopyingCellClipboardContent(row)?.ToString()?.StartsWith("대출가능") == true,"availability filter");
        }
        Console.WriteLine($"005 프로그래밍 · 벌말 · 대출 가능만: {status.Text}");
        Find<CheckBox>("Available").IsChecked = false;
        Find<ComboBox>("Mode").SelectedIndex = 0;
        Find<ComboBox>("Branch").SelectedValue = "ALL";
        Find<ComboBox>("Sort").SelectedIndex = 1;
        foreach (var (material, keyword) in new[] { (1, "음악"), (2, "과학") })
        {
            Find<ComboBox>("Material").SelectedIndex = material;
            term.Text = keyword;
            Click("SearchButton");
            await Loaded();
            Check(rows.Items.Count > 0 && !status.Text.Contains("실패"), $"{keyword} {status.Text}");
            Console.WriteLine($"{keyword}: {status.Text}");
        }
        Find<ComboBox>("Material").SelectedIndex = 0;
        term.Text = "978-89-6626-513-8";
        Click("SearchButton");
        await Loaded();
        Check(rows.Items.Count > 0 && Title().Contains("코틀린"), "ISBN search");
        term.Text = "zzqz20261202qzqznoresults";
        Click("SearchButton");
        await Loaded();
        Check(rows.Items.Count == 0 && !Find<Button>("Next").IsEnabled && status.Text.Contains("없습니다"), "empty results");

    }

    private static async Task CheckNewHoldings(MainWindow window)
    {
        window.Opacity = 0;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Show();
        T Find<T>(string name) => (T)window.FindName(name);
        typeof(MainWindow).GetField("_client", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(window, new Yes24Client());
        Find<TabControl>("MainTabs").SelectedIndex = 1;
        Find<WrapPanel>("CategoryPanel").Children.OfType<CheckBox>().Single(c => ((Category)c.Tag).Name == "경제 경영").IsChecked = true;
        var load = Find<Button>("LoadNewButton");
        var grid = Find<DataGrid>("NewGrid");
        load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => load.IsEnabled, () => Find<TextBlock>("NewStatus").Text);
        Check(grid.Items.Count > 30, Find<TextBlock>("NewStatus").Text);
        var column = grid.Columns.Single(c => Equals(c.Header, "안양도서관"));
        string Value(Book b) => (string)column.OnCopyingCellClipboardContent(b);
        bool Resolved(Book b) => Value(b).StartsWith("소장 ") || Value(b).StartsWith("미소장");
        var first = (Book)grid.Items[0];
        await Until(() => Resolved(first), () => Value(first));
        Check(grid.SelectedIndex == -1, "new row checked without selecting");
        Console.WriteLine($"{grid.Items.Count}권 · 선택 전 · {first.Title} · {Value(first)}");
        var last = (Book)grid.Items[grid.Items.Count - 1];
        Check(Value(last) == "조회 대기", "offscreen row waits");
        grid.ScrollIntoView(last);
        grid.UpdateLayout();
        await Until(() => Resolved(last), () => $"{Value(last)} · row {grid.ItemContainerGenerator.ContainerFromItem(last) != null} · " +
            $"resolved {grid.Items.OfType<Book>().Count(b => b.LibraryStatus != "조회 대기")}/{grid.Items.Count}");
        grid.SelectedItem = last;
        var details = Find<TextBlock>("DLibrary");
        await Until(() => details.Text.StartsWith("ISBN 9"), () => details.Text);
        Console.WriteLine($"스크롤 및 선택 · {last.Title} · {Value(last)} · {details.Text}");
    }

    private static async Task Until(Func<bool> predicate,Func<string> status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(70);
        while (!predicate())
        {
            if (DateTime.UtcNow > deadline || status().Contains("실패")) throw new Exception(status());
            await Task.Delay(100);
        }
    }
}
