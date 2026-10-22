# BookWatch

Yes24에서 책을 검색하고 목차·책소개·전자책 유무·가격을 정리해 보여주는 WPF 도구.

## 기능
탭 3개로 구성:

- **🔍 검색** — 키워드 검색(Yes24 실시간), **출판 기간 필터**(`2025-01` ~ `2026-12`), 전자책만 토글
- **🆕 신간** — 국내도서 대분류(소설·인문·경제경영·IT 등 10종)를 **체크박스로 골라** 신간 조회. Yes24는 최근 2개월 등록 신상품의 **마지막 페이지까지** 읽는다(120권씩, 신상품순). 페이지 진행 표시·중지 지원. 지난 확인 이후 처음 나온 책은 **🆕 NEW**로 강조
- **⭐ 관심 키워드** — 키워드를 저장해 두고 `신간 확인`을 누르면 모두 검색해 **새로 나온 책만 NEW로 표시**. `읽음 처리`로 강조 해제

공통: 책 선택 시 상세(**📱 전자책 유무 · 책소개 · 목차 · 가격**), Yes24 원본 페이지 열기

## 알림(NEW 강조) 동작
- "이미 본 책"의 GoodsId를 `%AppData%\BookWatch\state.json`에 저장
- 목록에 그 집합에 없는 책이 있으면 해당 행을 노란 배경 + `🆕 NEW`로 강조하고 상단에 "새 책 N권" 표시
- `✓ 읽음 처리`를 누르면 현재 목록을 본 집합에 추가 → 다음부터는 강조되지 않음
- 관심 키워드도 같은 파일에 저장되어 재실행 시 유지

## 데이터
- 출처: Yes24 검색/상세 페이지 (개인 학습용 스크래핑)
- 서버사이드 렌더링 HTML을 정규식으로 파싱 (별도 API 키 불필요)
- ⚠ Yes24가 페이지 구조를 바꾸면 파서 수정이 필요할 수 있음
- 신간은 Yes24 사이트가 제공하는 **최근 2개월 등록 상품** 범위다. 출판일 기준의 임의 기간 검색과 다르며 예약판매도 포함된다. 그 이전 도서는 검색 탭을 사용한다.
- 신간의 추천 영역은 제외하며, 펀딩 도서도 행의 상품 ID로 수집한다. 중복은 제목이 아닌 상품 ID로 제거한다.
- 특정 분류의 요청 실패·페이지 반복·파싱 누락은 상태에 표시한다. 중지하면 이전 목록을 유지한다. 한 분류가 200페이지(최대 24,000행)를 넘으면 불완전한 결과 대신 오류를 표시한다.
- `전자책만`은 목록에서 전자책 판형이 확인된 책만 보여준다. 신간 전체를 확인할 때는 해제한다.

## 실행
```
dotnet run
```

## 향후
- Windows 토스트 알림, 백그라운드 주기 확인, CSV 내보내기

## 데이터 소스 (Yes24 / 알라딘)
상단 "데이터 소스"에서 선택:
- **Yes24** (기본): 키 불필요, HTML 스크래핑. 사이트 개편 시 파서 영향 가능.
- **알라딘(API)**: 기존 TTB 키로 이용하는 공식 OpenAPI(JSON).
  - [공식 종료 공지](https://blog.aladin.co.kr/openapi/5353304): 신규 키 발급은 2026-09-04 종료, 기존 API는 2026-10-30 종료 예정.
  - 검색: ItemSearch, 신간: ItemList + ItemNewAll + 실제 CategoryId,
    상세: ItemLookUp(OptResult=Toc,Story,ebookList)로 목차·책소개·전자책 유무.
  - [공식 매뉴얼](https://docs.google.com/document/d/1mX-WxuoGs8Hy-QalhHcvuV17n50uGI2Sg_GHofgiePE/edit)에 따라 신간은 50권씩 최대 200권까지 조회한다. 상한 도달 시 목록이 제한되었음을 표시한다.
  - 키 미입력 시 자동으로 Yes24로 동작.

## 검증

외부 테스트 패키지 없이 실행하는 회귀 검사:

```powershell
dotnet run --project tests/BookWatch.Regression/BookWatch.Regression.csproj
dotnet run --project tests/BookWatch.UiRegression/BookWatch.UiRegression.csproj
dotnet build BookWatch.sln
```

Yes24 10개 분류를 실제 조회하고 원본 HTML 상품 ID와 결과를 비교하려면 아래 명령을 별도로 실행한다. HTML·결과 JSON이 지정 폴더에 저장된다.

```powershell
dotnet run --project tests/BookWatch.Regression/BookWatch.Regression.csproj -- --live D:\BookWatch-check
```

알라딘 회귀 검사는 모의 HTTP 응답을 사용하며 실제 키를 사용한 조회 성공을 의미하지 않는다.
WPF 회귀 검사는 창을 표시하지 않고 실제 XAML과 이벤트를 구성해 완료·중지·분류별 실패 처리를 검사한다(모의 소스, 설정 저장 없음).
