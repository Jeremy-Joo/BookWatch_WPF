using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using BookWatch;

internal static partial class Program
{
    private sealed class NationalSource : IBookSource
    {
        public string Name => "Fixture";
        public Task<List<Book>> SearchAsync(string keyword,int size=24) => Task.FromResult<List<Book>>([new Book { GoodsId="1",Title="전국 조회 시험" }]);
        public Task<BookDetail> GetDetailAsync(string id,CancellationToken cancellationToken=default) =>
            Task.FromResult(new BookDetail { Isbn13="9788966265138" });
        public Task<NewBooksResult> NewByCategoryAsync(Category cat,IProgress<string>? progress=null,CancellationToken cancellationToken=default) =>
            Task.FromResult(new NewBooksResult([new Book { GoodsId="2", Title="신간 시험" }]));
    }

    private sealed class NaruFixture : HttpMessageHandler
    {
        public string HeldCode = "", MissingCode = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Check(uri.Host == "data4library.kr" && uri.Scheme == "https" && uri.Query.Contains("authKey=test-fixture"), "official authenticated endpoint");
            object response = uri.AbsolutePath.EndsWith("/srchBooks")
                ? new { numFound=1, docs=new[] { new { doc=new { bookname="테스트", authors="저자", isbn13="9788966265138" } } } }
                : uri.Query.Contains("libCode="+HeldCode) ? new { result=new { hasBook="Y",loanAvailable="Y" } }
                : uri.Query.Contains("libCode="+MissingCode) ? new { result=new { hasBook="N",loanAvailable="N" } }
                : new { error="offline" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                JsonSerializer.Serialize(new { response }),Encoding.UTF8,"application/json") });
        }
    }

    private static async Task CheckNationwide()
    {
        string path = Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
        string prefsPath = Path.ChangeExtension(path,".libraries.json");
        MainWindow? window = null;
        try
        {
            File.WriteAllText(path,"{\"Keywords\":[\"기존 키워드\"]}");
            var state = AppState.Load(path);
            Check(state.LibraryScope=="anyang" && state.Libraries.Count==0, "old settings");
            var directory = LibraryDirectory.Load();
            var anyang = directory.First(l => l.Name.Contains("벌말") && l.Address.Contains("안양"));
            var seoul = directory.First(l => l.Region.Contains("서울"));
            var busan = directory.First(l => l.Region.Contains("부산"));
            var picker = new LibrarySettings(state) { Opacity=0, ShowInTaskbar=false, ShowActivated=false };
            _ = picker.Dispatcher.BeginInvoke(new Action(() =>
            {
                foreach (var lib in new[] { anyang,seoul,busan })
                {
                    ((ComboBox)picker.FindName("Region")).SelectedItem=lib.Region;
                    ((TextBox)picker.FindName("Term")).Text=lib.Name;
                    var matches=(ListBox)picker.FindName("Matches");
                    matches.SelectedItem=matches.Items.Cast<MemberLibrary>().Single(l => l.Code==lib.Code);
                    ((Button)picker.FindName("Add")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                ((PasswordBox)picker.FindName("Key")).Password="test-fixture";
                ((Button)picker.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Check(picker.ShowDialog()==true && picker.Libraries.Count==3,"cross-region selection");
            state.Libraries=picker.Libraries.ToList();
            state.LibraryScope="favorites";
            state.LibraryKeyProtected=picker.ProtectedKey;
            state.SaveLibrarySettings();
            state.Save();
            Check(!File.ReadAllText(prefsPath).Contains("test-fixture"),"encrypted saved key");
            var api=new NationwideLibrary(new HttpClient(new NaruFixture { HeldCode=anyang.Code,MissingCode=seoul.Code }));
            window=new MainWindow(AppState.Load(path),api) { Opacity=0, ShowInTaskbar=false, ShowActivated=false };
            window.Show();
            T Find<T>(string name) => (T)window.FindName(name);
            typeof(MainWindow).GetField("_client",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(window,new NationalSource());
            Find<TextBox>("KeywordBox").Text="시험";
            Find<Button>("BookSearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var grid=Find<DataGrid>("SearchGrid");
            await WaitUntil(() => grid.Items.Count==1 && ((Book)grid.Items[0]).LibraryStatus.Contains("일부 미확인"));
            grid.SelectedIndex=0;
            var detail=Find<TextBlock>("DLibrary");
            await WaitUntil(() => detail.Text.Contains(anyang.Name) && detail.Text.Contains(busan.Name) && detail.Text.Contains(seoul.Name));
            Find<ComboBox>("ScopeBox").SelectedValue=seoul.Code;
            await WaitUntil(() => ((Book)grid.Items[0]).LibraryStatus.StartsWith("미소장") && detail.Text.Contains(seoul.Name) && !detail.Text.Contains(anyang.Name));
            Check(AppState.Load(path).LibraryScope==seoul.Code,"individual scope persists");
            Find<ComboBox>("ScopeBox").SelectedValue="favorites";
            var tabs=Find<TabControl>("MainTabs");
            tabs.SelectedIndex=1;
            Find<WrapPanel>("CategoryPanel").Children.OfType<CheckBox>().First().IsChecked=true;
            Find<Button>("LoadNewButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var newGrid=Find<DataGrid>("NewGrid");
            await WaitUntil(() => newGrid.Items.Count==1 && ((Book)newGrid.Items[0]).LibraryStatus.Contains("소장 1곳"));
            tabs.SelectedIndex=3;
            var view=Find<NationalSearchView>("NationalView");
            ((TextBox)view.FindName("Term")).Text="시험";
            ((Button)view.FindName("SearchButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var results=(DataGrid)view.FindName("Results");
            await WaitUntil(() => results.Items.Count==2);
            Check(results.Items.Cast<NationalBookRow>().Any(r=>r.Holding.Owned==null),"unknowns are visible");
            Find<ComboBox>("ScopeBox").SelectedValue="anyang";
            await WaitUntil(() => Find<AnyangSearchView>("LibraryView").IsVisible && !view.IsVisible);
            Console.WriteLine($"PASS · {directory.Count} library directory, settings and protected key round trip, region picker, selected/all holdings, partial failure, list refresh, new books and separate catalogue");
        }
        finally { window?.Close(); if(File.Exists(path)) File.Delete(path); if(File.Exists(prefsPath)) File.Delete(prefsPath); }
    }
}
