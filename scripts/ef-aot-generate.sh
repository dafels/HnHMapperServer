#!/bin/sh
# Generates the EF Core compiled model and the precompiled queries the Native AOT API needs, into
# src/HnHMapperServer.{Infrastructure,Services,Api}/AotGenerated/ (gitignored; compiled only with
# -p:HnHPrecompiledQueries=true, see src/Directory.Build.props). Used by docker/api.Dockerfile; on Windows use
# scripts/ef-aot-generate.ps1. The design-time project src/HnHMapperServer.DesignTime supplies the patched query
# precompiler (see its README.md).
#
# Fails (non-zero) when any query cannot be precompiled - the EF tools print the query and the reason.
set -eu

cd "$(dirname "$0")/.."

dotnet tool restore >/dev/null

startup=src/HnHMapperServer.DesignTime

# dotnet ef reads each project's metadata before it builds anything, which needs obj/project.assets.json: on a fresh
# checkout (CI) nothing has been restored yet. Restoring the design-time project restores every project it references
# (Infrastructure, Services, Api and theirs).
dotnet restore "$startup"

rm -rf src/HnHMapperServer.Infrastructure/AotGenerated \
       src/HnHMapperServer.Services/AotGenerated \
       src/HnHMapperServer.Api/AotGenerated

echo "ef-aot-generate: compiled model"
dotnet ef dbcontext optimize --project src/HnHMapperServer.Infrastructure --startup-project "$startup" \
    --context ApplicationDbContext --output-dir AotGenerated --namespace HnHMapperServer.Infrastructure.AotGenerated \
    --nativeaot

for project in Infrastructure Services Api; do
    echo "ef-aot-generate: precompiled queries of $project"
    dotnet ef dbcontext optimize --project "src/HnHMapperServer.$project" --startup-project "$startup" \
        --context ApplicationDbContext --output-dir AotGenerated --namespace "HnHMapperServer.$project.AotGenerated" \
        --no-scaffold --precompile-queries --nativeaot
done

echo "ef-aot-generate: done"
