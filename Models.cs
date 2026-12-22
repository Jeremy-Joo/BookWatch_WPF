using System.ComponentModel;

namespace BookWatch;

public class Book : INotifyPropertyChanged
{
    private string _libraryStatus = "조회 대기";
    public string LibraryStatus
    {
        get => _libraryStatus;
        internal set
        {
            if (_libraryStatus == value) return;
            _libraryStatus = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LibraryStatus)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal IBookSource? DetailSource { get; set; }
    public string GoodsId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string PubDate { get; set; } = "";       // 표시용 "2023년 06월"
    public DateTime? PubOn { get; set; }             // 필터용
    public string Price { get; set; } = "";
    public bool HasEbook { get; set; }
    public string Category { get; set; } = "";       // 신간 탭: 어느 대분류에서 왔는지 / 관심 탭: 매칭 키워드
    public bool IsNew { get; set; }                  // 지난 확인 이후 처음 등장한 책
    public string NewMark => IsNew ? "🆕 NEW" : "";
    public string EbookMark => HasEbook ? "📱 있음" : "종이책";
    public string Link { get; set; } = "";           // 소스별 원본 URL(알라딘 등). 없으면 Yes24 링크.
    public string Url => string.IsNullOrEmpty(Link) ? $"https://www.yes24.com/product/goods/{GoodsId}" : Link;
}

// Yes24 국내도서 대분류 (categoryNumber는 신간 조회에 사용) — 코드 유효성 검증 완료
public record Category(string Code, string Name, int AladinId);

public record NewBooksResult(List<Book> Books, string Notice = "");

public static class Categories
{
    public static readonly Category[] All =
    {
        new("001001046", "소설/시/희곡", 1),
        new("001001047", "에세이", 55889),
        new("001001019", "인문", 656),
        new("001001025", "경제 경영", 170),
        new("001001026", "자기계발", 336),
        new("001001003", "IT 모바일", 351),
        new("001001002", "자연과학", 987),
        new("001001022", "사회 정치", 798),
        new("001001010", "역사", 74),
        new("001001009", "여행", 1196),
    };
}

public class BookDetail
{
    public string Isbn13 { get; set; } = "";
    public string Description { get; set; } = "";
    public string Toc { get; set; } = "";
    public bool HasEbook { get; set; }
}
