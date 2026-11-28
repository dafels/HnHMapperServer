<#
  Generates the EF Core compiled model and the precompiled queries the Native AOT API needs, into
  src/HnHMapperServer.{Infrastructure,Services,Api}/AotGenerated/ (gitignored; compiled only with
  -p:HnHPrecompiledQueries=true, see src/Directory.Build.props). Windows counterpart of scripts/ef-aot-generate.sh,
  which docker/api.Dockerfile runs.

  Then, for example:
    dotnet test HnHMapperServer.sln -p:HnHPrecompiledQueries=true     # the suite through the precompiled queries
    dotnet publish src/HnHMapperServer.Api -c Release -r win-x64 -p:PublishAot=true -p:HnHPrecompiledQueries=true

  Do not run it while Visual Studio / Aspire has the solution open (the EF tools build every project).
  Fails when any query cannot be precompiled; the EF tools print the query and the reason.
#>
# Not 'Stop': Windows PowerShell turns every stderr line of a native command (e.g. a NuGet warning) into an error
# record when output is redirected, which 'Stop' would make fatal. Failures are detected through $LASTEXITCODE.
$ErrorActionPreference = 'Continue'
Set-Location (Join-Path $PSScriptRoot '..')

dotnet tool restore | Out-Null

$startup = 'src/HnHMapperServer.DesignTime'

# dotnet ef reads each project's metadata before it builds anything, which needs obj/project.assets.json: on a fresh
# checkout nothing has been restored yet. Restoring the design-time project restores every project it references.
dotnet restore $startup
if ($LASTEXITCODE -ne 0) { throw 'ef-aot-generate: restore failed' }

foreach ($p in 'Infrastructure', 'Services', 'Api') {
    $dir = "src/HnHMapperServer.$p/AotGenerated"
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
}

Write-Host 'ef-aot-generate: compiled model'
dotnet ef dbcontext optimize --project src/HnHMapperServer.Infrastructure --startup-project $startup `
    --context ApplicationDbContext --output-dir AotGenerated --namespace HnHMapperServer.Infrastructure.AotGenerated `
    --nativeaot
if ($LASTEXITCODE -ne 0) { throw 'ef-aot-generate: compiled model failed' }

foreach ($p in 'Infrastructure', 'Services', 'Api') {
    Write-Host "ef-aot-generate: precompiled queries of $p"
    dotnet ef dbcontext optimize --project "src/HnHMapperServer.$p" --startup-project $startup `
        --context ApplicationDbContext --output-dir AotGenerated --namespace "HnHMapperServer.$p.AotGenerated" `
        --no-scaffold --precompile-queries --nativeaot
    if ($LASTEXITCODE -ne 0) { throw "ef-aot-generate: precompiling the queries of $p failed" }
}

Write-Host 'ef-aot-generate: done'
