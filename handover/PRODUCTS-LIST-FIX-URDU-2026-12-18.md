# Stock → Products کی خرابی کا حل

## کیا ہوا

Products فہرست میں **“The product list could not be loaded.”** آنے کی وجہ مل گئی۔ اس کا حل اسی branch `arena/b6be4952-area11a` پر کمٹ `2525730114b20546edf8e66d500c0c9fc3af3a00` کے ساتھ push کر دیا گیا ہے۔ `main` branch نہیں بدلا گیا۔

## وجہ کیا تھی

جب product کی valid sale یا return نہ ہو تو SQLite میں `SUM` خالی ہوتا ہے اور `COALESCE(...,0)` صفر کو **Int64** کے طور پر دے دیتا ہے۔ Products metadata میں `GrossSoldBase` اور `ReturnedBase` **double** ہیں۔ Dapper اس Int64 صفر کو double میں تبدیل نہ کر سکا، اس لیے سارا Products page generic error پر چلا گیا۔ یہ خالی database یا filter کا مسئلہ نہیں تھا۔

## کیا بدلا

`ProductService.CatalogDirectory.cs` میں دونوں aggregate projections پر `CAST(... AS REAL)` لگایا گیا:

- `GrossSoldBase`
- `ReturnedBase`

اس سے اعشاریی quantities برقرار رہتی ہیں۔ کوئی migration، sale/return row، stock row یا اصل shop data تبدیل نہیں ہوا۔

## Regression test

`ProductCatalogDirectoryTests.DirectoryLoadsWhenAggregateSumsAreEmpty` شامل کیا گیا۔ یہ synthetic `TestDatabase` استعمال کرتا ہے:

- ایک product کی sale ہی نہیں،
- دوسرے product کی sale ہے مگر return نہیں،
- `CatalogDirectory` کامیاب load ہو، zero اور 4 net sold quantity درست ہوں، اور never-sold product پر **Never Sold** نظر آئے۔

`tools/RUN-TESTS.cmd` میں متوقع cases 5039 سے 5040 کر دیے گئے ہیں۔

## جانچ کا نتیجہ

- Windows CI run: [52614849372](https://github.com/Dr-Adil-Abdullah/AREA11a/actions/runs/52614849372)
- Commit: `2525730114b20546edf8e66d500c0c9fc3af3a00`
- Release build: **PASS**
- Synthetic xUnit tests: **5040/5040 PASS؛ 0 failed؛ 0 skipped**
- WPF smoke steps: **PASS**
- Fresh-copy static repository checks: **176 OK**؛ rules matrix بھی up to date ہے۔

قابلِ اطلاق patch: `handover/PRODUCTS-EMPTY-DAPER-FIX.patch`

## باقی قبولیت

اصل shop database، `ProgramData` اور physical owner PC کو چھیڑا یا test نہیں کیا گیا۔ پرانا dirty local workspace بھی preserve کیا گیا؛ fix ایک fresh copy میں exact remote branch پر لگایا گیا۔

مالک کے PC پر clean copy میں branch pull/build/test کے بعد **Stock → Products** کھول کر فہرست دیکھیں۔ CI کا green result physical shop acceptance کا متبادل نہیں ہے۔
