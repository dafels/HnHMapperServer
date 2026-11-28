# Multi-stage Dockerfile for the HnH Mapper API service - a Native AOT binary.
#
# The API is published ahead-of-time compiled (no .NET runtime, no JIT): the build stage generates EF Core's compiled
# model and precompiled queries (scripts/ef-aot-generate.sh - EF Core cannot build a model or translate LINQ at run time
# under Native AOT), then publishes with PublishAot. The runtime image carries only the OS libraries the native
# executable needs (runtime-deps). See CLAUDE.md, "Native AOT API".

# ============================================================================
# Build stage: generate EF code, publish the native executable
# ============================================================================
# The -aot SDK image adds the native toolchain Native AOT links with (clang, lld, zlib).
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute-aot AS build

# Build arguments for version information (passed from docker build --build-arg)
ARG BUILD_VERSION="dev"
ARG BUILD_COMMIT="dev"
ARG BUILD_DATE="1970-01-01T00:00:00Z"

WORKDIR /src

# Project files first, so the restore layer is cached until a project file changes
COPY global.json ./
COPY .config/dotnet-tools.json ./.config/
COPY src/Directory.Build.props src/Directory.Build.targets ./src/
COPY src/HnHMapperServer.Core/HnHMapperServer.Core.csproj ./src/HnHMapperServer.Core/
COPY src/HnHMapperServer.Infrastructure/HnHMapperServer.Infrastructure.csproj ./src/HnHMapperServer.Infrastructure/
COPY src/HnHMapperServer.Services/HnHMapperServer.Services.csproj ./src/HnHMapperServer.Services/
COPY src/HnHMapperServer.ServiceDefaults/HnHMapperServer.ServiceDefaults.csproj ./src/HnHMapperServer.ServiceDefaults/
COPY src/HnHMapperServer.Api/HnHMapperServer.Api.csproj ./src/HnHMapperServer.Api/
COPY src/HnHMapperServer.DesignTime/HnHMapperServer.DesignTime.csproj ./src/HnHMapperServer.DesignTime/

RUN dotnet tool restore \
 && dotnet restore src/HnHMapperServer.DesignTime \
 && dotnet restore src/HnHMapperServer.Api -r linux-x64 -p:PublishAot=true -p:HnHPrecompiledQueries=true

# All source (this layer invalidates when code changes)
COPY src/ ./src/
COPY scripts/ef-aot-generate.sh ./scripts/

# EF Core compiled model + precompiled queries -> src/*/AotGenerated/. Fails the build when a query cannot be
# precompiled (the EF tools print the query and the reason).
RUN sh scripts/ef-aot-generate.sh

# The native executable. HnHPrecompiledQueries compiles the generated code in (src/Directory.Build.props/.targets).
RUN dotnet publish src/HnHMapperServer.Api -c Release -r linux-x64 \
        -p:PublishAot=true -p:HnHPrecompiledQueries=true \
        -p:InformationalVersion="${BUILD_VERSION}" \
        -o /app/publish \
 && rm -f /app/publish/*.dbg /app/publish/*.pdb

# ============================================================================
# Runtime stage: OS libraries only (ICU, tzdata, OpenSSL); no .NET runtime
# ============================================================================
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0-resolute

# Build arguments need to be re-declared in runtime stage to be accessible
ARG BUILD_VERSION="dev"
ARG BUILD_COMMIT="dev"
ARG BUILD_DATE="1970-01-01T00:00:00Z"

WORKDIR /app

# The native executable plus the files published beside it (appsettings*.json, libe_sqlite3.so, the bundled wiki
# food data under Data/)
COPY --from=build /app/publish .

# Copy Web static assets (wwwroot) into the API image so the icon catalog can scan them
COPY --from=build /src/src/HnHMapperServer.Web/wwwroot /app/wwwroot

# Port 8080, as in the aspnet images (runtime-deps sets ASPNETCORE_HTTP_PORTS=8080 too; stated here so the port never
# depends on the base image). Do not set ASPNETCORE_URLS: with both set the host logs an "Overriding HTTP_PORTS"
# warning at every start.
ENV ASPNETCORE_HTTP_PORTS=8080

# Set the data storage path (will be mounted as a volume in production)
ENV GridStorage=/data

# Set build version environment variables (read by BuildInfoProvider)
ENV BUILD_VERSION=${BUILD_VERSION}
ENV BUILD_COMMIT=${BUILD_COMMIT}
ENV BUILD_DATE=${BUILD_DATE}

# Expose port 8080 for the API service
EXPOSE 8080

# Run the API (native executable)
ENTRYPOINT ["/app/HnHMapperServer.Api"]
