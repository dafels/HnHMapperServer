# HnHMapperServer.DesignTime

Startup project for `dotnet ef dbcontext optimize`, i.e. for `scripts/ef-aot-generate.{sh,ps1}`, which generate the EF
Core compiled model and the precompiled queries the Native AOT API runs on (`src/*/AotGenerated/`, gitignored, compiled
in only with `-p:HnHPrecompiledQueries=true`). **Nothing here ships**: the API never references this project, and it is
never published.

## Why it exists

Under Native AOT EF Core cannot build a model or translate LINQ at run time. `dbcontext optimize --precompile-queries
--nativeaot` generates both ahead of time, but EF Core 10.0.x's query precompiler fails on most of this codebase's
queries (an `UnreachableException` for any query that uses a method parameter, wrong code for `ExecuteUpdate`, ...).
The fixes are merged on EF `main` for EF 12 and were not backported to 10.x. This project carries them, **at design time
only**:

- `DesignTime.cs`
  - `DesignTimeDbContextFactory` builds the `ApplicationDbContext` the EF tools use, with
    `ReplaceService<IQueryCompiler, PrecompilingQueryCompiler>()`.
  - `DesignTimeServices` (an `IDesignTimeServices`) registers the patched `PrecompiledQueryCodeGenerator`.
- `EfCorePatches/` contains copies of EF Core v10.0.11 design-time sources (MIT, each file names its source path and the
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
  - `SharedShims.cs` holds the internal EF helpers those files need.

The runtime is untouched: the generated interceptors call only EF Core 10.0.11's public and `.Internal` runtime APIs,
which is what the stock tool would generate if it worked.

## When to revisit

Delete the patches once an EF Core release contains the fixes above (EF 12, or a 10.x servicing release) and the stock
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
