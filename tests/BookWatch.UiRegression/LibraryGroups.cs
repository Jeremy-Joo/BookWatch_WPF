using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using BookWatch;

internal static partial class Program
{
    private static async Task CheckGroups()
    {
        var directory = LibraryDirectory.Load();
        foreach (var group in LibraryNetwork.All)
            Check(group.CompleteIn(directory) && group.Codes.Distinct().Count() == group.Codes.Length, group.Name);
        var path = Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
        var state = AppState.Load(path);
        var api = new NationwideLibrary(new HttpClient(new NaruFixture { HeldCode="121013", MissingCode="126024" }));
        var main = new MainWindow(state,api) { Opacity=0,ShowInTaskbar=false,ShowActivated=false };
        try
        {
            main.Show();
            var scopes = (ComboBox)main.FindName("ScopeBox");
            void AddGroup(string id, string region, int count)
            {
                Exception? failure=null;
                _ = main.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var picker=main.OwnedWindows.OfType<LibrarySettings>().Single();
                    try
                    {
                        ((ComboBox)picker.FindName("Region")).SelectedItem=region;
                        var network=(ComboBox)picker.FindName("Network");
                        network.SelectedValue=id;
                        Check((string?)network.SelectedValue==id,"network in region");
                        Check(((ListBox)picker.FindName("Matches")).Items.Count==count,"exact branch roster");
                        ((Button)picker.FindName("AddNetwork")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        ((Button)picker.FindName("AddNetwork")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (id!="anyang") ((PasswordBox)picker.FindName("Key")).Password="test-fixture";
                        ((Button)picker.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception ex) { failure=ex; picker.Close(); }
                }));
                ((Button)main.FindName("LibrarySettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (failure!=null) throw failure;
                Check(AppState.Load(path).LibraryScope==id,"scope persisted");
            }
            AddGroup("anyang","경기도",11);
            Check(state.Libraries.Count==11 && state.LibraryKeyProtected=="","anyang without key");
            scopes.SelectedValue="141538";
            var branch=(ComboBox)((AnyangSearchView)main.FindName("LibraryView")).FindName("Branch");
            Check((string?)branch.SelectedValue=="MF" && !branch.IsEnabled,"scope restricts Anyang tab");
            AddGroup("group:busan-haeundae","부산광역시",2);
            Check(state.Libraries.Count==13,"bulk add deduplicated");
            typeof(MainWindow).GetField("_client",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(main,new NationalSource());
            ((TextBox)main.FindName("KeywordBox")).Text="시험";
            ((Button)main.FindName("BookSearchButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var grid=(DataGrid)main.FindName("SearchGrid");
            await WaitUntil(()=> grid.Items.Count==1 && ((Book)grid.Items[0]).LibraryStatus=="소장 1곳 · 대출 가능");
            grid.SelectedIndex=0;
            var details=(TextBlock)main.FindName("DLibrary");
            await WaitUntil(()=>details.Text.Contains("우동분관") && details.Text.Contains("미소장"));
            Check(!details.Text.Contains("안양") && details.Text.Split('\n').Length==3,"detail only shows group members");
            scopes.SelectedValue="anyang";
            Check(branch.IsEnabled && (string?)branch.SelectedValue=="ALL","citywide lookup restored");
            Console.WriteLine("PASS · 5 verified networks, Anyang 11 and Haeundae 2 via settings, per-branch scope, persistence, deduplication and filtered holdings");
        }
        finally
        {
            main.Close();
            File.Delete(Path.ChangeExtension(path,".libraries.json"));
        }
    }
}
