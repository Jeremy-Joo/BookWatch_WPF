namespace BookWatch;

// Membership is cross-checked against each operator's published roster, 2026-12-02.
// Codes are Data4Library branch identifiers. A shared city or web host does not establish membership.
internal sealed record LibraryNetwork(string Scope, string Name, string Region, string Source, string[] Codes)
{
    public static readonly Dictionary<string,string> AnyangBranches = new()
    {
        ["141077"]="MA", ["141027"]="MI", ["141573"]="MH", ["141095"]="ME", ["141669"]="MO",
        ["141036"]="MB", ["141047"]="MD", ["141263"]="MC", ["141132"]="MJ", ["141538"]="MF", ["141571"]="MG"
    };

    public static readonly LibraryNetwork[] All =
    [
        new("anyang", "안양시립도서관", "경기도",
            "https://lib.anyang.go.kr/intro/40029/contents.do", AnyangBranches.Keys.ToArray()),
        new("group:suwon-direct", "수원시 직영도서관", "경기도",
            "https://www.suwonlib.go.kr/ct/html/02_search/search07.asp",
            ["141025","141024","141549","141572","141552","141093","141542","141550","141092",
             "141537","141557","141551","141061","141301","141595","141596","141612"]),
        new("group:seoul-gangseo", "서울특별시교육청 강서도서관 (본관·가양관)", "서울특별시",
            "https://gylib.sen.go.kr/gylib/html.do?menu_idx=43", ["111005","111548"]),
        new("group:busan-central", "부산광역시립중앙도서관 (본관·수정분관)", "부산광역시",
            "https://home.pen.go.kr/joonganglib/cm/cntnts/cntntsView.do?cntntsId=1247&mi=11095", ["121012","121010"]),
        new("group:busan-haeundae", "부산광역시립해운대도서관 (본관·우동분관)", "부산광역시",
            "https://home.pen.go.kr/haeundaelib/cm/cntnts/cntntsView.do?cntntsId=995&mi=12059", ["126024","121013"])
    ];

    public bool CompleteIn(IEnumerable<MemberLibrary> saved) => !Codes.Except(saved.Select(l => l.Code)).Any();
    public static LibraryNetwork? ForScope(string scope) => All.FirstOrDefault(g => g.Scope == scope);
}
