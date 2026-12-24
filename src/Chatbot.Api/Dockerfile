# Build context is the repository root, because the API project references Application,
# Infrastructure and Domain, and Central Package Management lives in the root props files.
FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /source

# Restore before copying the rest of the source, so a source-only change does not invalidate the
# restore layer. The props files are part of the restore graph and have to be copied with it.
COPY Directory.Build.props Directory.Packages.props ./
COPY src/Chatbot.Domain/Chatbot.Domain.csproj src/Chatbot.Domain/
COPY src/Chatbot.Application/Chatbot.Application.csproj src/Chatbot.Application/
COPY src/Chatbot.Infrastructure/Chatbot.Infrastructure.csproj src/Chatbot.Infrastructure/
COPY src/Chatbot.Api/Chatbot.Api.csproj src/Chatbot.Api/
RUN dotnet restore src/Chatbot.Api/Chatbot.Api.csproj

COPY .editorconfig ./
COPY src/ src/
RUN dotnet publish src/Chatbot.Api/Chatbot.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime
WORKDIR /app

# A non-root user, created before the files are copied so ownership can be set in one step.
# The staging directory is the only path the application writes to.
RUN adduser --disabled-password --no-create-home --uid 64198 chatbot \
    && mkdir -p /app/storage/staging \
    && chown -R chatbot:chatbot /app

COPY --from=build --chown=chatbot:chatbot /app ./

USER chatbot

EXPOSE 8080
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=1

# Reports unhealthy while the database is unreachable, which is what the compose file waits on.
HEALTHCHECK --interval=15s --timeout=5s --start-period=40s --retries=5 \
    CMD wget --quiet --tries=1 --spider http://127.0.0.1:8080/api/system/health || exit 1

ENTRYPOINT ["dotnet", "Chatbot.Api.dll"]
