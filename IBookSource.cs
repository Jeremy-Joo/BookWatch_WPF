namespace BookWatch;

/// <summary>도서 데이터 소스 추상화 — Yes24 스크래핑 / 알라딘 OpenAPI 를 교체 가능하게.</summary>
public interface IBookSource
{
    string Name { get; }
    Task<List<Book>> SearchAsync(string keyword, int size = 24);
    Task<List<Book>> NewByCategoryAsync(Category cat, int size = 24);
    Task<BookDetail> GetDetailAsync(string id);
}
