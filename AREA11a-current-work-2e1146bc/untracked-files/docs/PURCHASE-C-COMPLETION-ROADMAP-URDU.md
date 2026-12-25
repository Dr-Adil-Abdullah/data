# Purchase C — Supplier bill completion roadmap

**Owner-selected order (2026-12-18): A first — Purchase C = Supplier bill. B — PaymentPlan C1–C4 کا باقی C3 کام بعد میں، الگ اجازت پر۔**  
**Current state:** source changes written; Windows build, synthetic tests, WPF and owner-PC acceptance are still pending. This document does not claim physical completion.

## Scope boundary

- This is the **Purchase B–G / C = Supplier bill** roadmap in `docs/HANDOVER-2026-12-18.md`.
- It is **not** the PaymentPlan **C1/C2/C3/C4** roadmap in `docs/C1-PAYMENT-PLAN-VALIDATION-URDU.md`.
- Existing supplier-bill number/date, exact discount allocation, duplicate-bill protection and visible supplier advance behavior are preserved.
- No schema migration, production database write, real-data rewrite, D-stage past-expiry/PIN rule, or PaymentPlan C3/C4 work is included in this step.

## Status legend

- **✅ source/code:** the requested source behavior is present.
- **⏳ validation:** code/tests are written or static checks pass, but Windows/runtime/physical acceptance is not yet proven.
- **❌ not started:** explicitly outside this A step.

## A — Purchase C roadmap

| Requirement | Source/code | Tests / static evidence | Windows/WPF/physical acceptance |
|---|---|---|---|
| Supplier bill number and date | ✅ existing fields and persistence retained | ⏳ existing `PurchaseBillDetailsTests`; Windows run pending | ⏳ owner-PC check pending |
| Exact supplier discount allocation and discounted cost/profit | ✅ existing allocation retained | ⏳ existing discount/profit tests; Windows run pending | ⏳ owner-PC check pending |
| Same supplier + non-empty duplicate bill refused; blank bill number allowed | ✅ service and database triggers retained | ⏳ existing duplicate/blank tests; Windows run pending | ⏳ owner-PC check pending |
| Overpayment remains full payment and visible supplier advance | ✅ existing ledger behavior retained | ⏳ existing advance tests; Windows run pending | ⏳ owner-PC check pending |
| **New: expiry is mandatory for every new stock purchase line** | ✅ required in `PurchasesViewModel.AddLine`, final UI posting validation, and Core `PurchaseService.PlanLines`; blank and invalid values are refused before writes | ⏳ `PurchaseTests.MissingOrImpossibleExpiryIsRefusedWithoutPosting` covers null, empty and malformed values; valid-month coverage remains | ⏳ Windows xUnit/WPF and owner-PC entry test pending |
| **New: delivery/payment details are scrollable when split is selected** | ✅ `PurchaseDetailsScrollViewer` contains the bounded delivery grid and payment/split details | ✅ XML and repository source gate check the scroll/footer arrangement | ⏳ actual short-window WPF test pending |
| **New: Save purchase and Save as draft remain reachable** | ✅ both commands are in `PurchaseActionFooter`, outside the scrolling details area | ✅ source gate checks both commands remain in the fixed footer | ⏳ actual button click/visibility test pending |
| Past-expiry hard block and owner PIN + reason override | ❌ not started; belongs to D, not this mandatory-field step | — | — |
| PaymentPlan C3 remaining screens | ❌ not started in A; B is a later, separately approved step | — | — |

## Draft and legacy-data rule

- Saving an incomplete shared draft may remain possible so work is not lost.
- **Final purchase posting** validates every loaded line, including an old draft. A blank or malformed expiry refuses the post; it does not silently invent a date or post partial stock/payment rows.
- Existing saved rows remain readable. No historical expiry values are rewritten by this change.
- Past-expiry blocking is deliberately not added here; that is D's owner-PIN/override workflow.

## Validation actually available in this environment

- `python3 tools/check_repo.py --quiet` — **PASS, 176 checks**. The checker reports that tree-sitter-c-sharp is unavailable, so this is not a substitute for C# compilation.
- `git diff --check` — **PASS**.
- `PurchasesView.xaml` XML parse — **PASS**.
- `tools/RUN-TESTS.cmd` expectation remains **4880**; the existing expiry fact was strengthened with a loop rather than adding a new test case.
- Local `dotnet`, MSBuild, Mono and Windows/WPF runtime are unavailable here. **No new build, xUnit, WPF, installer or owner-PC pass is claimed.**

## Required acceptance before calling A complete

1. On Windows, run the Release build and complete synthetic suite; record the actual total and failures.
2. On a short WPF window, select **split**, scroll the delivery/payment details, and confirm **Save purchase (PINV)** and **Save as draft** are visible and clickable.
3. Try blank and malformed expiry in both **Add line** and an old draft's final post; confirm refusal with no purchase, batch, stock-movement or payment rows.
4. Confirm a valid-expiry purchase still posts and the existing supplier bill discount/advance behavior is unchanged.
5. Record owner-PC acceptance separately. Only then consider **B — PaymentPlan C3**, with its own instruction.

## Files in this A step

- `dotnet/Area11.Core/Services/PurchaseService.cs`
- `dotnet/Area11.Core/Models/PurchaseModels.cs`
- `dotnet/Area11.Desktop/ViewModels/PurchasesViewModel.cs`
- `dotnet/Area11.Desktop/Views/PurchasesView.xaml`
- `dotnet/Area11.Tests/PurchaseTests.cs`
- `dotnet/Area11.Tests/PurchaseCashReviewTests.cs`
- `dotnet/Area11.Tests/PurchasePreparationTests.cs`
- `dotnet/Area11.Tests/StockPostingIntegrityTests.cs`
- `tools/check_repo.py`
- `docs/PURCHASE-C-COMPLETION-ROADMAP-URDU.md`
