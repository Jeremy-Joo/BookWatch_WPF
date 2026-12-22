using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;

namespace BookWatch;

public partial class LibrarySettings : Window
{
    private List<MemberLibrary> _directory = LibraryDirectory.Load();
    private readonly CancellationTokenSource _closed = new();
    public ObservableCollection<MemberLibrary> Libraries { get; }
    internal string? PreferredScope { get; private set; }
    private LibraryNetwork? SelectedNetwork => LibraryNetwork.ForScope(Network.SelectedValue as string ?? "");
    public string ProtectedKey { get; private set; } = "";

    public LibrarySettings(AppState state)
    {
        InitializeComponent();
        Libraries = new(state.Libraries);
        Saved.ItemsSource = Libraries;
        Key.Password = NationwideLibrary.ReadKey(state.LibraryKeyProtected);
        Closed += (_, _) => { _closed.Cancel(); _closed.Dispose(); };
        SetRegions();
    }

    private void SetRegions()
    {
        var region = Region.SelectedItem as string;
        Region.ItemsSource = new[] { "전국" }.Concat(_directory.Select(l => l.Region).Where(s => s.Length > 1).Distinct().Order());
        Region.SelectedItem = region;
        if (Region.SelectedIndex < 0) Region.SelectedIndex = 0;
    }

    private void RegionChanged(object sender, RoutedEventArgs e)
    {
        if (Network == null || Libraries == null) return;
        var previous = Network.SelectedValue as string;
        var networks = LibraryNetwork.All.Where(n => Region.SelectedIndex <= 0 || n.Region == Region.SelectedItem as string);
        var choices = new Dictionary<string,string> { [""] = "전체 도서관 (개별 선택)" };
        foreach (var n in networks) choices[n.Scope] = n.Name;
        Network.ItemsSource = choices;
        Network.SelectedValue = previous != null && choices.ContainsKey(previous) ? previous : "";
        FilterChanged(this,e);
    }

    private void AddNetworkClick(object sender, RoutedEventArgs e)
    {
        if (SelectedNetwork is not { } group || !group.CompleteIn(_directory)) return;
        foreach (var lib in _directory.Where(l => group.Codes.Contains(l.Code)))
            if (!Libraries.Any(l => l.Code == lib.Code)) Libraries.Add(lib);
        PreferredScope = group.Scope;
        Info.Text = $"{group.Name} {group.Codes.Length}곳 추가됨 · 저장하면 이 기관으로 조회합니다.";
    }

    private void SourceClick(object sender, RoutedEventArgs e)
    {
        if (SelectedNetwork is not { } group) return;
        try { Process.Start(new ProcessStartInfo(group.Source) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Info.Text = $"공식 안내 주소 · {group.Source}"; }
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        Refresh.IsEnabled = false;
        Info.Text = "정보나루 참여 도서관 목록을 갱신하는 중…";
        var token = _closed.Token;
        try
        {
            var directory = await LibraryDirectory.RefreshAsync(token);
            if (token.IsCancellationRequested) return;
            _directory = directory;
            SetRegions();
            FilterChanged(this, e);
            Info.Text = $"참여 목록 갱신 완료 · {_directory.Count:N0}곳";
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception) { Info.Text = "목록을 갱신하지 못했습니다. 기존 목록으로 선택할 수 있습니다."; }
        finally { if (!token.IsCancellationRequested) Refresh.IsEnabled = true; }
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (Matches == null || Libraries == null) return;
        var tokens = Term.Text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var network = SelectedNetwork;
        Source.IsEnabled = network != null;
        AddNetwork.IsEnabled = network?.CompleteIn(_directory) == true;
        var rows = _directory.Where(l => (Region.SelectedIndex <= 0 || l.Region == Region.SelectedItem as string)
            && (network == null || network.Codes.Contains(l.Code))
            && tokens.All(t => l.Label.Contains(t, StringComparison.CurrentCultureIgnoreCase) ||
                LibraryNetwork.All.Any(n => n.Codes.Contains(l.Code) && n.Name.Contains(t, StringComparison.CurrentCultureIgnoreCase)))).ToList();
        Matches.ItemsSource = rows;
        Info.Text = network == null ? $"검색 {rows.Count:N0}곳 · 내 도서관 {Libraries.Count}곳" :
            $"표시 {rows.Count}곳 / 기관 {network.Codes.Length}곳 · 전체 추가는 기관의 모든 지점을 포함합니다.";
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        PreferredScope = "favorites";
        foreach (var lib in Matches.SelectedItems.Cast<MemberLibrary>().ToArray())
            if (!Libraries.Any(l => l.Code == lib.Code)) Libraries.Add(lib);
        Info.Text = $"내 도서관 {Libraries.Count}곳";
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        PreferredScope = "favorites";
        foreach (var lib in Saved.SelectedItems.Cast<MemberLibrary>().ToArray()) Libraries.Remove(lib);
        Info.Text = $"내 도서관 {Libraries.Count}곳";
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        try { ProtectedKey = NationwideLibrary.Protect(Key.Password.Trim()); }
        catch (System.Security.Cryptography.CryptographicException) { Info.Text = "이 Windows 계정에서 인증키를 저장할 수 없습니다."; return; }
        DialogResult = true;
    }
}
