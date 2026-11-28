# HnHMapperServer.DesignTime

Startup project for `dotnet ef dbcontext optimize`, i.e. for `scripts/ef-aot-generate.{sh,ps1}`, which generate the EF
Core compiled model and the precompiled queries the Native AOT API runs on (`src/*/AotGenerated/`, gitignored, compiled
in only with `-p:HnHPrecompiledQueries=true`). **Nothing here ships**: the API never references this project, and it is
never published.

## Why it exists

Under Native AOT EF Core cannot build a model or translate LINQ at run time. `dbcontext optimize --precompile-queries
--nativeaot` generates both ahead of time, but EF Core's stock query precompiler (10.0.x, and still 11.0.0: 166 failures in Infrastructure alone) fails on most of this codebase's
queries (an `UnreachableException` for any query that uses a method parameter, wrong code for `ExecuteUpdate`, ...).
The fixes are merged on EF `main` for EF 12; they are not in 10.x or 11.0.0. This project carries them, **at design time
only**:

- `DesignTime.cs`
  - `DesignTimeDbContextFactory` builds the `ApplicationDbContext` the EF tools use, with
    `ReplaceService<IQueryCompiler, PrecompilingQueryCompiler>()`.
  - `DesignTimeServices` (an `IDesignTimeServices`) registers the patched `PrecompiledQueryCodeGenerator`.
- `EfCorePatches/` contains copies of EF Core v11.0.0 design-time sources (MIT, each file names its source path and the
  changes):
  - `PrecompiledQueryCodeGenerator.cs`, `QueryLocator.cs`, `CSharpToLinqTranslator.cs` and
    `ExpressionTreeFuncletizer.cs`.
  - Upstream fixes applied: dotnet/efcore#39149, #39297, #39298, #39305, #39314, #39331, #37323 (ExecuteUpdate setter
    order), #39478 (Skip/Take parameter aliasing), #39479 (branch folding on placeholder values) and #39820.
  - Local fixes not upstream as of 2026-11-28:
    - the evaluatable-root path state;
    - lifted-constant name sanitizing (cf. #39208);
    - the sealed `IInjectableService` check (cf. #39326);
    - every generated file imports all entity namespaces;
    - backticks are removed from `UnsafeAccessor_` names.
  - `SharedShims.cs` and `BidirectionalDictionary.cs` hold the internal EF helpers those files need.
- Upgrading EF: the copies were moved from 10.0.11 to 11.0.0 with a three-way merge (base = the stock 10.0.11 file,
  ours = the patched copy, theirs = the stock 11.0.0 file; `git merge-file`). Two conflicts, both trivial: EF 11 dropped
  the `UseOldBehavior37465` switch where #39305 had already moved the parameter naming, and added two helpers at the end
  of the code generator. Do the same for the next EF version, then run the script and the precompiled test run.

The runtime is untouched: the generated interceptors call only EF Core 11.0.0's public and `.Internal` runtime APIs,
which is what the stock tool would generate if it worked.

## When to revisit

Delete the patches once an EF Core release contains the fixes above (EF 12, or an 11.x servicing release) and the stock
`dotnet ef dbcontext optimize --precompile-queries` generates this repository's queries. To check, temporarily remove
the `ReplaceService` / `DesignTimeServices` registrations and run the script.

## Rules for code that queries the database (enforced by the script failing)

- No dynamic queries (`if (x) query = query.Where(...)`). Write one static query with `(!hasX || ...)` conditions.
- No query comprehension syntax; use method syntax (`LeftJoin`, `Join`).
- No `default` / `default(T)` literals inside a query: use `DateTime.MinValue`, explicit nullable casts, etc.
- No tuple types or private nested types in projections; project to a top-level `internal` type.
- No `DbSet.Find`/`FindAsync` and no `Entry.ReloadAsync` (both run non-precompiled queries): use
  `KeyLookupExtensions` (`FindTenantAsync`, `FindHmapSourceAsync`) or `FirstOrDefaultAsync`.
- Identity's stores are replaced with `PrecompilableUserStore` / `PrecompilableRoleStore` for the same reason.
- Tenant-scoped tables have **no global query filters**, because the compiled model cannot carry them: every query
  states `x.TenantId == tenantId` itself (`TenantIsolationTests`).
- The interceptors locate queries by file, line and column, so after **any** source edit, rerun the script before a
  precompiled build. Docker and CI always do.
