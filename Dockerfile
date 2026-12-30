# Each digest is the tag's multi-platform index. Dependabot keeps them current (.github/dependabot.yml).
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src

COPY OnePieceMap.slnx ./
COPY src/OnePieceMap.Api.csproj src/packages.lock.json src/
RUN dotnet restore src/OnePieceMap.Api.csproj --locked-mode

COPY src/ src/
RUN dotnet publish src/OnePieceMap.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9 AS final

# Npgsql probes for Kerberos/GSSAPI support at connection time; without this lib
# it still connects fine, but logs a "Cannot load library" warning on every attempt.
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/publish .

EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "OnePieceMap.Api.dll"]
