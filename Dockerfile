# Stage 1: Build & Publish (.NET 10 LTS)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy solution and project files for layer-cached restore
COPY Directory.Build.props ./
COPY Phew.sln ./
COPY src/Phew.Client/Phew.Client.csproj src/Phew.Client/
COPY src/Phew.Core/Phew.Core.csproj src/Phew.Core/
COPY src/Phew.Infrastructure/Phew.Infrastructure.csproj src/Phew.Infrastructure/
COPY src/Phew.Web/Phew.Web.csproj src/Phew.Web/

RUN dotnet restore src/Phew.Web/Phew.Web.csproj

# Copy source code, publish, and verify critical static web assets exist
COPY src/ src/
RUN dotnet publish src/Phew.Web/Phew.Web.csproj -c Release -o /app/publish /p:UseAppHost=false && \
    test -f /app/publish/wwwroot/_framework/blazor.webassembly.js && \
    test -f /app/publish/wwwroot/Phew.Client.styles.css && \
    test -f /app/publish/wwwroot/app.html && \
    test -f /app/publish/Phew.Web.staticwebassets.endpoints.json

# Stage 2: Runtime (.NET 10 ASP.NET Core Linux container)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Install Tesseract OCR CLI with Swedish and English language packs (no background service)
RUN apt-get update && \
    apt-get install -y --no-install-recommends \
        tesseract-ocr \
        tesseract-ocr-swe \
        tesseract-ocr-eng && \
    rm -rf /var/lib/apt/lists/*

# Create persistent data directories with non-root permissions
RUN mkdir -p /app/data/images/recipes /app/data/keys /app/data/local-backups /app/external-backups && \
    chown -R app:app /app/data /app/external-backups

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production
ENV Storage__DataPath=/app/data

EXPOSE 8080
VOLUME ["/app/data"]

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "Phew.Web.dll", "--healthcheck"]

USER app
ENTRYPOINT ["dotnet", "Phew.Web.dll"]

