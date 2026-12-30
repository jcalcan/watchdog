# Watchdog for Ring — production image for Render (one web service: API + client).
#
# Stages:
#   1. client  — build the React app (Vite) to static files.
#   2. build   — publish the .NET 8 API, then drop the client build into wwwroot.
#   3. runtime — ASP.NET 8 runtime, non-root, binds to Render's $PORT.
#
# No secrets are baked in; all config comes from environment variables at run time.

# ---- 1. Build the React client -------------------------------------------------
FROM node:22-bookworm-slim AS client
WORKDIR /client
# Install deps against the lockfile first for better layer caching.
COPY client/package.json client/package-lock.json ./
RUN npm ci
COPY client/ ./
# Vite outputs to /client/dist. VITE_API_BASE_URL is empty so the client calls the
# same origin that serves it (the API serves these files), avoiding a CORS hop.
ENV VITE_API_BASE_URL=""
RUN npm run build

# ---- 2. Publish the .NET API ---------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
# Restore against csproj/sln first for layer caching.
COPY *.sln Directory.Build.props global.json ./
COPY Watchdog.Api/Watchdog.Api.csproj Watchdog.Api/
COPY Watchdog.Core/Watchdog.Core.csproj Watchdog.Core/
COPY Watchdog.Infrastructure/Watchdog.Infrastructure.csproj Watchdog.Infrastructure/
COPY Watchdog.Tests/Watchdog.Tests.csproj Watchdog.Tests/
RUN dotnet restore Watchdog.Api/Watchdog.Api.csproj
# Copy the rest of the source and publish the API only.
COPY . .
RUN dotnet publish Watchdog.Api/Watchdog.Api.csproj -c Release -o /app/publish /p:UseAppHost=false
# Drop the built client into wwwroot so the API serves it as static files.
COPY --from=client /client/dist /app/publish/wwwroot

# ---- 3. Runtime ----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./

# Run as the built-in non-root user shipped with the runtime image.
USER $APP_UID

# Render provides $PORT; bind to it on all interfaces. ASPNETCORE_URLS wins over
# launch settings. HTTPS is terminated at Render's proxy (forwarded headers).
ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_HTTP_PORTS=""
# The entrypoint reads $PORT at start so the image needs no fixed port baked in.
ENTRYPOINT ["/bin/sh", "-c", "ASPNETCORE_URLS=http://0.0.0.0:${PORT:-8080} dotnet Watchdog.Api.dll"]
