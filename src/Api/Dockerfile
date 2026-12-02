# The Api. Built from the repository's root, which holds global.json and the shared build props:
#   podman build -f src/Api/Dockerfile -t interlinea-api .

# The SDK global.json asks for, exactly: rollForward goes up, never down.
FROM mcr.microsoft.com/dotnet/sdk:10.0.402 AS build
WORKDIR /source

COPY global.json Directory.Build.props Directory.Packages.props BannedSymbols.txt .editorconfig ./
COPY src/Domain/Domain.csproj src/Domain/
COPY src/ServiceDefaults/ServiceDefaults.csproj src/ServiceDefaults/
COPY src/Api/Api.csproj src/Api/
RUN dotnet restore src/Api/Api.csproj

# The reference data, fetched once, at a pinned commit of OpenTravelData (CC BY 4.0): the image is
# the same whenever it is built, and the Api downloads nothing when it starts.
ARG OPENTRAVELDATA_REF=f1bc11d20089136d6717659b02a4fcfcba500796
COPY scripts/download-reference-data.sh scripts/
RUN scripts/download-reference-data.sh "${OPENTRAVELDATA_REF}"

COPY src/Domain/ src/Domain/
COPY src/ServiceDefaults/ src/ServiceDefaults/
COPY src/Api/ src/Api/
RUN dotnet publish src/Api/Api.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# Airports place their clocks in time with the system's time zones: without tzdata the Api stops
# loading its catalog. Checked here, at build, rather than at the first search.
RUN test -f /usr/share/zoneinfo/America/Lima

USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Api.dll"]
