# مقامی اور remote کام کا حفاظتی جائزہ — 18 دسمبر 2026

یہ رپورٹ صرف پڑھنے اور موازنہ کرنے کا نتیجہ ہے۔ اصل فولڈر `/home/user/AREA11a` کو reset، clean، checkout، commit، push، merge یا delete نہیں کیا گیا۔ اس رپورٹ کی تیاری کے علاوہ کوئی pre-existing فائل ہٹائی یا تبدیل نہیں کی گئی۔ تیار کی گئی یہ رپورٹ ایک نئی untracked artifact ہے۔

## 1. اصل حالت اب بھی محفوظ ہے

موجودہ اصل checkout کا HEAD:

`2e1146bc08ee36ca56d60ab1b4114cc7e2934b16`

اس رپورٹ کو شامل کرنے سے پہلے موجودہ full status:

| حالت | تعداد |
|---|---:|
| Modified | 290 |
| Deleted | 7 |
| Untracked | 301 |
| **کل entries** | **598** |

Staged entries: **0**۔

یہ رپورٹ شامل کرنے کے بعد اب full status `599 = 290 M + 7 D + 302 ??` ہے؛ اضافی entry اسی رپورٹ کی نئی untracked فائل ہے۔ Staged entries اب بھی **0** ہیں۔

حفاظتی snapshot `/tmp/area11-owner-review-flzug76q` میں 598 entries، موجود 591 files اور 7 deletions محفوظ ہیں۔ Restore test میں disposable copy نے اصل status دوبارہ بنائی۔ یہ copy اصل فولڈر نہیں ہے۔

رپورٹ شامل کرنے سے پہلے پرانے 581-entry snapshot سے موجودہ status کا raw-hash موازنہ کیا گیا: 573 entries unchanged، 1 text file (`README.md`) مختلف، 17 entries اس پرانے snapshot میں موجود نہیں، اور 7 deleted ہیں۔ اس comparison سے نئے local work کے متعلق کوئی final approval نہیں نکلتی؛ یہ صرف snapshot اور موجودہ حالت کا فرق ہے۔

## 2. remote copy سے موازنہ

Read-only remote detached copy `/tmp/area11-remote-clean-i4yiek1m/worktree` ہے۔ اس کا HEAD:

`880e8b5a94a370f62b3b80da8d67f6695b2a9557`

اس copy میں 8 remote heads fetched ہیں۔ موجودہ branch کے remote ref کا tip `880e…` ہے۔ موازنہ کے لیے تمام remote refs پڑھے گئے؛ کوئی push نہیں کیا گیا۔

101 candidate files میں سے:

| remote history میں normalized whole-file match | تعداد |
|---|---:|
| Yes | 59 |
| No، اب بھی review باقی | 42 |

Normalized match کا مطلب صرف BOM اور CR/CRLF کو LF میں normalize کرنے کے بعد برابر text ہے۔ یہ semantic equivalence یا commit کرنے کی اجازت نہیں ہے۔

Current `880e…` کی اپنی ancestry میں:

- raw exact match: **0**
- normalized match: **1** — `tools/SEND-REPORT.cmd`
- باقی 58 whole-file matches fetched repository کی دوسری remote refs میں ہیں، current tip کی ancestry میں نہیں۔

`tools/SEND-REPORT.cmd` کا normalized content برابر ہے؛ اصل فرق line endings کا ہے۔

## 3. باقی 42 files کا line-level signal

42 files کے لیے `/tmp/area11-line-vocabulary.json` میں line vocabulary comparison موجود ہے:

- 39 files میں کم از کم ایک nonblank normalized line ایسی ہے جو fetched remote history کے تمام blobs میں نہیں ملی۔
- 3 files میں ایسی unique line نہیں ملی:
  - `.github/workflows/windows-validation.yml`
  - `tools/WindowsPrintSmoke/Program.cs`
  - `tools/WindowsPrintSmoke/PhysicalAuditSmoke.cs`

اس سے صرف یہ معلوم ہوتا ہے کہ local lines کا set remote history کے lines کے set میں کہاں شامل یا مختلف ہے۔ یہ نہ new work ثابت کرتا ہے اور نہ old copy ثابت کرتا ہے۔

## 4. 11 files جو remote tree میں اس path پر موجود نہیں

Core = `dotnet/Area11.Core`، Desktop = `dotnet/Area11.Desktop`:

1. `Core/Data/Migrations/073_stock_batch_locations.sql`
2. `Core/Data/Migrations/074_owner_location_naming.sql`
3. `Core/Models/PhysicalAuditLocationModels.cs`
4. `Core/Models/ProductCatalogModels.cs`
5. `Core/Services/PhysicalAuditService.Names.cs`
6. `Core/Services/ProductService.Catalog.cs`
7. `Core/Services/ProductService.Close.cs`
8. `Core/Services/StockLocationService.cs`
9. `Desktop/ViewModels/ProductLocationsViewModel.cs`
10. `Desktop/Views/ProductLocationsView.xaml`
11. `Desktop/Views/ProductLocationsView.xaml.cs`

ان 11 files کے موجودہ raw hashes پرانے snapshot سے بھی برابر ہیں۔ یعنی یہ اس review کے دوران نہیں بدلے۔

لیکن remote-absent ہونا کافی نہیں ہے کہ یہ files safe additions ہوں۔ local migration numbering میں:

- local `073_stock_batch_locations.sql` اور `074_owner_location_naming.sql`
- remote `073_audit_layout_popup.sql` اور `074_part4_stock_operations.sql`

ایک ہی ordinal پر مختلف content رکھتے ہیں۔ local کے پاس 74 migrations ہیں، remote میں 78 ہیں (بشمول 900/901)۔

### Migration conflict

local `073` ایک `stock_batch_locations` table بناتی ہے۔ local `074` اسے backfill کر کے `physical_audit_locations` میں `assigned_qty_base` اور `active` شامل کرتی ہے، location names/history بناتی ہے اور assignment triggers بناتی ہے۔

remote کا related architecture مختلف ہے:

- `075_part5_stock_locations.sql`
- `900_part1_locations.sql`
- `901_product_locations.sql`

remote `075` میں `transaction_stock_allocations`، `physical_audit_movements` اور `physical_audit_run_unassigned` ہیں؛ remote `900/901` میں names، active assignments اور triggers کا الگ way ہے۔ local `073/074` ان files کو wholesale apply کرنے سے migration order، duplicate schema اور safety-rule differences پیدا ہو سکتے ہیں۔ اس لیے local migrations wholesale apply کرنے کی سفارش نہیں ہے۔

## 5. Code equivalents: ایک ہی نام، مختلف implementation

ان 11 files کے متعلقہ remote equivalents موجود ہیں، لیکن identical implementation نہیں:

| local file / concept | remote equivalent یا overlap | review result |
|---|---|---|
| `PhysicalAuditLocationModels.cs` | `Models/PhysicalAuditModels.cs` | `PhysicalAuditLocationNameInput` اور `PhysicalAuditLocationHistory` موجود ہیں؛ local اضافی naming logic بھی ہے۔ |
| `PhysicalAuditService.Names.cs` | `Services/PhysicalAuditService.Locations.cs` | `SaveLocationNames`، `RenameBin` اور `LocationHistory` دونوں میں ہیں؛ validation، guards، history اور limits مختلف ہیں۔ |
| `ProductCatalogModels.cs` | `Models/ProductCatalogDirectoryModels.cs` | `ProductCatalogFilter`، `ProductSortField`، `ProductSortDirection` دونوں versions میں ہیں؛ implementation مختلف ہے۔ |
| `ProductService.Catalog.cs` | `Services/ProductService.CatalogDirectory.cs` | catalog directory/filter/sort کا overlap ہے؛ local additional location and lifecycle behavior موجود ہے۔ |
| `ProductService.Close.cs` | `ProductService.cs` اور lifecycle location guards | `SetProductClosed`/`SetProductActive` کا overlap ہے؛ remote `DeactivateCore`/`SetProductActive` اور `LocationCloseGuard` ہے۔ |
| `StockLocationService.cs` اور `ProductLocationsViewModel.cs` | `ProductLocationModels.cs`، `ProductService.Locations.cs`، `LocationManagementService.cs`، `LocationStockService.cs` | batch-to-bin transfer، Unassigned logic، open-audit synchronization اور UI route مختلف designs ہیں۔ |

نمونے کے طور پر local `StockLocationService.Transfer` owner-only transfer، source/destination validation، inactive evidence، total-stock invariant اور open-run synchronization کرتا ہے۔ remote میں الگ `LocationManagementService` اور `LocationStockService` ہیں۔ declarations کے نام ایک جیسے ہونے سے equivalence ثابت نہیں ہوتی۔

## 6. سب سے اہم safety findings

ان findings کو merge/delete کا فیصلہ کرنے سے پہلے owner review چاہیے:

1. **Migration lineage conflict:** local `073/074` اور remote `073/074/075/900/901` ایک ہی schema کو مختلف order اور مختلف rules سے بناتے ہیں۔ wholesale copy unsafe ہے۔
2. **Duplicate lifecycle route:** local `SetProductClosed`/`SetProductActive` اور local `Deactivate` route کا overlap ہے؛ remote `DeactivateCore`/`SetProductActive` اور `LocationCloseGuard` ہے۔ کون سا canonical route ہوگا، یہ decide کرنا ہوگا۔
3. **Location architecture:** local `StockLocationService`/`ProductLocationsViewModel` اور remote `LocationManagementService`/`LocationStockService`/location editor ایک ہی feature کے مختلف versions ہیں، نہ کہ automatically safe separate additions۔
4. **Test-data isolation and guards:** local removal/differences میں `Program.cs`، `FocusGuardService.cs`، `BindingWatch.cs` اور `WhatsAppFlow.cs` میں remote test-data isolation/guards کا تحفظ موجود نہیں ہونا چاہیے—یعنی ان files کو بغیر review restore/commit کرنا safety regression کا باعث بن سکتا ہے۔
5. **Stock-write checks:** local `StockTakeService.cs`، `ProvisionalReturnService.cs` اور `SaleExceptionService.cs` میں active-batch اور affected-row checks remote سے کمزور ہیں؛ یہ review signals ہیں، final security audit نہیں۔
6. **Location removal:** local changes میں remote `LocationManage` removal/difference بھی موجود ہے؛ permission model کو الگ سے decide کرنا ہوگا۔

## 7. رپورٹ کا conclusion

- اصل dirty tree مکمل محفوظ ہے؛ کوئی destructive action نہیں ہوا۔
- 59/101 candidates کے whole-file normalized matches remote history میں ہیں، لیکن current tip کی ancestry میں صرف `tools/SEND-REPORT.cmd` normalized match ہے۔
- 42 candidates میں سے 39 میں remote-history lines سے غیر موجود lines ہیں؛ یہ review lead ہے، proof نہیں۔
- 11 remote-absent files موجود ہیں اور unchanged ہیں، مگر migrations اور service/UI architecture کی وجہ سے انہیں wholesale copy نہیں کرنا چاہیے۔
- کوئی candidate group، wholesale file set، deletion یا migration apply کرنا approved نہیں سمجھا جائے۔
- موجودہ checkout میں کوئی build/test result دستیاب نہیں۔ Windows/WPF، physical testing اور real-shop verification نہیں کی گئی۔ `RUN-TESTS.cmd` میں local `4969` اور remote `5040` test-count expectations ہیں؛ یہ current pass count نہیں۔

## 8. اگلا safe قدم

ابھی تک کوئی code change نہیں کیا گیا۔ اگلا قدم صرف owner کے ساتھ file-by-file decision ہے:

1. local `073/074` کا design remote `075/900/901` کے ساتھ reconcile کریں؛
2. lifecycle routes اور location services میں ایک canonical implementation منتخب کریں؛
3. test isolation، stock guards اور permission rules کو explicitly review کریں؛
4. صرف اس کے بعد separate clean worktree میں reviewed hunks تیار کریں اور tests چلائیں۔

اصل workspace کو ہاتھ لگانے کی ضرورت نہیں۔ تمام detailed machine-readable results `/tmp/area11-normalized-history.json`، `/tmp/area11-current-ancestry.json`، `/tmp/area11-line-vocabulary.json`، `/tmp/area11-active-review.json` اور `/tmp/area11-classification.json` میں محفوظ ہیں۔
