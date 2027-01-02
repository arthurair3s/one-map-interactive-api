# Each digest is the tag's multi-platform index. Dependabot keeps them current (.github/dependabot.yml).
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /src

COPY OnePieceMap.slnx ./
COPY src/OnePieceMap.Api.csproj src/packages.lock.json src/
RUN dotnet restore src/OnePieceMap.Api.csproj --locked-mode

COPY src/ src/
RUN dotnet publish src/OnePieceMap.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS final

# Npgsql probes for Kerberos/GSSAPI support at connection time; without this lib
# it still connects fine, but logs a "Cannot load library" warning on every attempt.
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/publish .

EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "OnePieceMap.Api.dll"]
