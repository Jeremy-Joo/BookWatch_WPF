# BookWatch — 도서 검색/신간 감시 (WPF)

Yes24·알라딘에서 책을 검색해 목차·책소개·전자책 유무·가격을 정리해 보여주는 개인용 WPF 도구.

## 빌드 / 실행

```
dotnet build BookWatch.sln      # net10.0-windows
dotnet run --project BookWatch.csproj
```

Windows 전용(WPF). 알라딘 API를 쓰려면 앱 내 설정에서 **TTB 키**를 입력해야 하며, 입력값은 영속화된다.

## 구조

| 파일 | 역할 |
|---|---|
| `IBookSource.cs` | 도서 소스 공통 인터페이스 |
| `AladinClient.cs` | 알라딘 OpenAPI (ItemSearch / ItemLookUp) |
| `Yes24Client.cs` | Yes24 HTML 스크래핑 |
| `AnyangRegistrations.cs` | 안양 지점별 등록일(정보나루 월간 장서 CSV → `%LocalAppData%\BookWatch\registrations`) |
| `Models.cs` | 도서 모델 |
| `AppState.cs` | 설정·상태 영속화 |
| `MainWindow.xaml(.cs)` | 검색/신간/관심 키워드 탭 UI |

## 진행 중

- `Yes24Client`, `AladinClient` 모두 `IBookSource` 구현. 신간은 `NewBooksResult`로 목록과 조회 범위 알림을 반환하며 취소·진행 보고를 지원한다.
- 두 소스 결과를 합칠 때 **제목 기준 dedupe는 피할 것** — 표기 흔들림이 많다. ISBN 기준이 안전.

## 주의

- 알라딘은 공식 API, Yes24는 **HTML 스크래핑**이다. Yes24 쪽은 사이트 마크업이 바뀌면 조용히 깨진다.
  전자책 유무 판별도 검색 결과 HTML의 eBook 판형 링크에 의존한다.
- Yes24 신간은 `yesNewList`의 `data-goods-no` 행과 페이지 이동 정보를 사용한다. 펀딩 도서는 링크에 상품 ID가 없을 수 있다. 테스트: `dotnet run --project tests/BookWatch.Regression/BookWatch.Regression.csproj`.
- 알라딘 API는 2026-10-30 종료 예정(공식 공지: https://blog.aladin.co.kr/openapi/5353304). 새 키 발급을 안내하지 말 것.
- 안양도서관 `모든 책 한 번에 보기`는 목록을 500건씩 받고 정렬·필터는 화면에서 한다. 대출 상태는 목록에 없어 책마다 요청하므로(동시 3개) 동시 수를 함부로 늘리지 말 것. 서버 목록에 같은 책이 중복으로 나와 `speciesKey`로 제거한다.
- 안양도서관 발행년 범위: 키워드 검색은 `searchAdvFromPubYear`/`ToPubYear`, 주제별은 `/search/include/aggsBookList.do` + `searchAggsFromPubYear`/`ToPubYear`여야 걸러진다. 시작을 비우면 오류 페이지가 오므로 1000·9999로 채운다.
- 안양 등록일은 도서관 사이트에서 못 얻는다: `WDATE` 정렬은 서버 오류, MARC 005는 2020-06-24 일괄값, 008은 목록 작성일이라 등록일이 아니다. 정보나루 다운로드는 `_csrf`를 한 번만 받아 11곳이 같이 써야 한다(동시에 따로 받으면 세션이 어긋나 실패).
