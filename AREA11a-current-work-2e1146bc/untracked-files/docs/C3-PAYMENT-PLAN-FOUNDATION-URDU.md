# C3 PaymentPlan — schema-free foundation

**Scope:** B / remaining PaymentPlan C3 synthetic work. This is a bounded foundation, not a claim that all six C3 screens or C5 are complete.

## Added pure rule layer

- `ReturnPaymentPlanModels.cs` and `ReturnPaymentPlanValidator.cs`: return split parts are **Cash, Online, Credit and Goods**. Goods is a part of a split return, not a separate money method. Only a missing Credit remainder is filled automatically; Cash, Online and Goods remain manual. An entered Credit part is never silently rewritten. Short/over splits, unknown routes, nested splits, Advance parts and multiple online wallets are refused without a cash fallback. A zero-value return may have an empty plan.
- `AccountPaymentPlanModels.cs` and `AccountPaymentPlanValidator.cs`: standalone Supplier payment / Customer collection planning reconciles the amount against the existing signed balance. Cash and Online are real money; Credit only describes the unpaid remainder and never creates a new supplier payable or customer khata by itself. Credit-only splits, Goods/Advance parts, unknown routes and multiple wallets are refused. Excess money remains for the caller's existing Advance policy.
- `ReturnPaymentPlanValidatorTests.cs` and `AccountPaymentPlanValidatorTests.cs`: **34 synthetic cases** (pure rules only; no shop database).

The numeric return example remains: Cash Rs 2,000 + Goods Rs 2,000 + automatic Credit Rs 1,000 = Rs 5,000.

## Deliberately not done

- No `SaleService`, `PurchaseService`, `ReturnService`, `SupplierLedgerService`, `CustomerLedgerService`, `DoctorPointsService`, WPF screen, migration, production write, real-data rewrite, D-stage rule, C4/Money Flow or asset/expense accounting change was made in this foundation step.
- The historical supplier-return persistence layout needs a schema migration. **No migration was imported or run**, because migrations require separate authorization. Transactional/UI integration therefore remains pending; the pure planners do not claim those screens work.
- Existing Q6 Credit/Advance wording is unchanged.

## Verification actually run

- `python3 tools/check_repo.py --quiet`: **176 checks OK**.
- The same gate was run with the real tree-sitter C# grammar in `/tmp/area11-parser-venv`: **176 checks OK**. Grammar parsing is not type checking or compilation.
- `git diff --check`: **PASS**.
- Test inventory: **4,914 cases**; `tools/RUN-TESTS.cmd` `EXPECTED=4914` matches.
- Local `dotnet`, MSBuild, Mono and Windows/WPF are unavailable. **No xUnit, WPF, installer, physical-shop or real-database result is claimed.**

## Next bounded step

Integrate the approved pure planners into the relevant transactional/UI paths with synthetic regression tests, while preserving legacy direct routes and keeping the existing balance Advance rules separate from bill-based purchase splits. Any schema migration or real-data change remains outside this step until separately authorized.
