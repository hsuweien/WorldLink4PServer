# syntax=docker/dockerfile:1
# Multi-arch (.NET 8): builds natively for Apple Silicon (linux/arm64) & Intel Mac (linux/amd64)

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY WorldLink4PServer.csproj WorldLink4PServer.cs music_db.json ./
RUN dotnet publish WorldLink4PServer.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app

ENV TZ=Asia/Taipei \
    HTTP_PORT=20100 \
    RELAY_PORT=20101 \
    PUBLIC_HOST="" \
    BRIDGE_4P=true \
    MAX_PLAYERS=4 \
    DATA_DIR=/app/data \
    VERBOSE=false \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app ./
COPY --from=build /src/music_db.json ./music_db.json
RUN mkdir -p /app/data

EXPOSE 20100/tcp
EXPOSE 20101/tcp

ENTRYPOINT ["dotnet", "/app/WorldLink4PServer.dll"]
