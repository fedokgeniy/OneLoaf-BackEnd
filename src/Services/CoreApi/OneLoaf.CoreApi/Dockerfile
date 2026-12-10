# Core API image. Build from the repository root:
#   docker build -f src/Services/CoreApi/OneLoaf.CoreApi/Dockerfile -t oneloaf-core-api .
# Configuration comes only from environment variables (see .env.example); the image contains no secrets.

FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src

# Restore first, from project files and lock files only, so the layer is cached while the code changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/OneLoaf.Domain/*.csproj src/OneLoaf.Domain/packages.lock.json src/OneLoaf.Domain/
COPY src/OneLoaf.SharedKernel/*.csproj src/OneLoaf.SharedKernel/packages.lock.json src/OneLoaf.SharedKernel/
COPY src/OneLoaf.Infrastructure/*.csproj src/OneLoaf.Infrastructure/packages.lock.json src/OneLoaf.Infrastructure/
COPY src/OneLoaf.ServiceDefaults/*.csproj src/OneLoaf.ServiceDefaults/packages.lock.json src/OneLoaf.ServiceDefaults/
COPY src/OneLoaf.Messaging/*.csproj src/OneLoaf.Messaging/packages.lock.json src/OneLoaf.Messaging/
COPY src/OneLoaf.Messaging.RabbitMq/*.csproj src/OneLoaf.Messaging.RabbitMq/packages.lock.json src/OneLoaf.Messaging.RabbitMq/
COPY src/Services/CoreApi/OneLoaf.CoreApi.Application/*.csproj src/Services/CoreApi/OneLoaf.CoreApi.Application/packages.lock.json src/Services/CoreApi/OneLoaf.CoreApi.Application/
COPY src/Services/CoreApi/OneLoaf.CoreApi.Infrastructure/*.csproj src/Services/CoreApi/OneLoaf.CoreApi.Infrastructure/packages.lock.json src/Services/CoreApi/OneLoaf.CoreApi.Infrastructure/
COPY src/Services/CoreApi/OneLoaf.CoreApi/*.csproj src/Services/CoreApi/OneLoaf.CoreApi/packages.lock.json src/Services/CoreApi/OneLoaf.CoreApi/
RUN dotnet restore src/Services/CoreApi/OneLoaf.CoreApi/OneLoaf.CoreApi.csproj --locked-mode

COPY src/ src/
RUN dotnet publish src/Services/CoreApi/OneLoaf.CoreApi/OneLoaf.CoreApi.csproj \
    --configuration Release --no-restore --output /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN apt-get update && apt-get upgrade -y --no-install-recommends && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app ./

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
EXPOSE 8080

# Crumb photos (US-51) live on a volume mounted here; the non-root user must own the directory.
RUN mkdir -p /data/photos && chown "$APP_UID" /data/photos

# Non-root user provided by the .NET images.
USER $APP_UID

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD ["dotnet", "OneLoaf.CoreApi.dll", "--healthcheck"]

ENTRYPOINT ["dotnet", "OneLoaf.CoreApi.dll"]
