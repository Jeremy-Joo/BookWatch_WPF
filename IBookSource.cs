namespace BookWatch;

/// <summary>도서 데이터 소스 추상화 — Yes24 스크래핑 / 알라딘 OpenAPI 를 교체 가능하게.</summary>
public interface IBookSource
{
    string Name { get; }
    Task<List<Book>> SearchAsync(string keyword, int size = 24);
    Task<NewBooksResult> NewByCategoryAsync(Category cat,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default);
    Task<BookDetail> GetDetailAsync(string id, CancellationToken cancellationToken = default);
}
