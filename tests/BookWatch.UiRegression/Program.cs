using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BookWatch;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var exitCode = 0;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.InvokeAsync(async () =>
        {
            MainWindow? window = null;
            try
            {
                // Instantiate real XAML and event handlers without displaying a window or saving user state.
                if (args.Contains("--live-directory"))
                {
                    var libraries = await LibraryDirectory.RefreshAsync(CancellationToken.None);
                    Check(libraries.Count > 1000 && LibraryDirectory.Load().Count == libraries.Count, "public directory refresh");
                    Console.WriteLine($"PASS · 정보나루 참여 도서관 목록 실시간 갱신 {libraries.Count:N0}곳");
                    return;
                }
                if (args.Contains("--anyang-all")) { await CheckAnyangAll(); return; }
                if (args.Contains("--live-anyang-all")) { await CheckLiveAnyangAll(); return; }
                if (args.Contains("--anyang-registered")) { await CheckAnyangRegistered(); return; }
                if (args.Contains("--live-anyang-registered")) { await CheckLiveAnyangRegistered(); return; }
                if (args.Contains("--groups")) { await CheckGroups(); return; }
                if (args.Contains("--nationwide")) { await CheckNationwide(); return; }
                window = new MainWindow(AppState.Load(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid()+".json")), new NationwideLibrary());
                T Find<T>(string name) => (T)window.FindName(name);
                if (args.Contains("--live-new")) { await CheckNewHoldings(window); return; }
                if (args.Contains("--live-anyang")) { await CheckAnyang(window); return; }
                var source = new StubSource();
                typeof(MainWindow).GetField("_client", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, source);
                var categories = Find<WrapPanel>("CategoryPanel").Children.OfType<CheckBox>().ToList();
                categories.Single(c => ((Category)c.Tag).Name == "IT 모바일").IsChecked = true;
                var load = Find<Button>("LoadNewButton");
                var cancel = Find<Button>("CancelNewButton");
                var grid = Find<DataGrid>("NewGrid");
                var status = Find<TextBlock>("NewStatus");
                load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!load.IsEnabled && cancel.IsEnabled && !Find<WrapPanel>("SourcePanel").IsEnabled, "busy controls");
                await WaitUntil(() => load.IsEnabled);
                Check(grid.Items.Count == 2 && status.Text.Contains("2권"), "completed list");
                var previous = grid.ItemsSource;
                source.Block = true;
                load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntil(() => load.IsEnabled);
                Check(ReferenceEquals(previous, grid.ItemsSource) && status.Text.Contains("중지됨"), "cancel retains previous list");
                Check(!cancel.IsEnabled && Find<WrapPanel>("SourcePanel").IsEnabled, "controls restored");
                source.Block = false;
                source.FailEssays = true;
                categories.Single(c => ((Category)c.Tag).Name == "에세이").IsChecked = true;
                load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntil(() => load.IsEnabled);
                Check(grid.Items.Count == 2 && status.Text.Contains("에세이 조회 실패"), "failed category is explicit; successful category retained");
                Console.WriteLine("PASS: real WPF XAML initialization, completion, cancellation, failure reporting, control restoration (hidden window, mocked source)");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); exitCode = 1; }
            finally { window?.Close(); dispatcher.InvokeShutdown(); }
        });
        Dispatcher.Run();
        return exitCode;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAILED: " + message);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("WPF event did not complete");
            await Task.Delay(10);
        }
    }

    private sealed class StubSource : IBookSource
    {
        public string Name => "Test";
        public bool Block { get; set; }
        public bool FailEssays { get; set; }
        public Task<List<Book>> SearchAsync(string keyword, int size = 24) => Task.FromResult(new List<Book>());
        public Task<BookDetail> GetDetailAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(new BookDetail());
        public async Task<NewBooksResult> NewByCategoryAsync(Category cat, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
        {
            progress?.Report(cat.Name + " loading");
            await Task.Delay(Block ? Timeout.Infinite : 30, cancellationToken);
            if (FailEssays && cat.Name == "에세이") throw new InvalidOperationException("simulated failure");
            return new NewBooksResult([new Book { GoodsId = "test-python", Title = "파이썬" }, new Book { GoodsId = "test-csharp", Title = "C#" }]);
        }
    }
}
