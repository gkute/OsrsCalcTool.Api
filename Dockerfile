# Red Hat Hardened Images (https://images.redhat.com). Both stages run as the
# non-root user 65532; the runtime image has no shell or package manager.

# Build stage
FROM registry.access.redhat.com/hi/dotnet-sdk:11.0 AS build
# /app is the directory the SDK image makes writable for its default user.
WORKDIR /app

COPY --chown=65532:0 OsrsCalcTool.Api/OsrsCalcTool.Api.csproj OsrsCalcTool.Api/
RUN dotnet restore OsrsCalcTool.Api/OsrsCalcTool.Api.csproj

COPY --chown=65532:0 . .
RUN dotnet publish OsrsCalcTool.Api/OsrsCalcTool.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

# Runtime stage
FROM registry.access.redhat.com/hi/aspnet-runtime:11.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "OsrsCalcTool.Api.dll"]
