namespace BookWatch;

public class Book
{
    public string GoodsId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string PubDate { get; set; } = "";       // 표시용 "2023년 06월"
    public DateTime? PubOn { get; set; }             // 필터용
    public string Price { get; set; } = "";
    public bool HasEbook { get; set; }
    public string EbookMark => HasEbook ? "📱 있음" : "종이책";
    public string Url => $"https://www.yes24.com/product/goods/{GoodsId}";
}

public class BookDetail
{
    public string Description { get; set; } = "";
    public string Toc { get; set; } = "";
    public bool HasEbook { get; set; }
}
