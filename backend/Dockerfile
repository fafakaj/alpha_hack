# Сборка API и mock-external из одного образа SDK. Версии зафиксированы: SDK 10.0.401, runtime 10.0.12.
FROM mcr.microsoft.com/dotnet/sdk:10.0.401 AS build
WORKDIR /src
COPY backend/global.json backend/Directory.Build.props backend/Directory.Packages.props ./
COPY backend/src ./src
# Материалы ленты вшиваются в сборку Application (путь ../../../seed от проекта)
COPY seed/feed.json /seed/feed.json
RUN dotnet restore src/AlfaVovremya.Api/AlfaVovremya.Api.csproj --locked-mode \
 && dotnet restore src/AlfaVovremya.MockExternal/AlfaVovremya.MockExternal.csproj --locked-mode
RUN dotnet publish src/AlfaVovremya.Api/AlfaVovremya.Api.csproj -c Release -o /out/api --no-restore \
 && dotnet publish src/AlfaVovremya.MockExternal/AlfaVovremya.MockExternal.csproj -c Release -o /out/mock --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.12 AS api
RUN apt-get update \
 && apt-get install -y --no-install-recommends poppler-utils tesseract-ocr tesseract-ocr-rus tesseract-ocr-eng util-linux \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/api ./
RUN install -d -m 0700 -o "$APP_UID" /var/lib/credit-pilot /var/lib/credit-pilot-witness
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0
EXPOSE 8080
# Непривилегированный пользователь из базового образа
USER $APP_UID
ENTRYPOINT ["dotnet", "AlfaVovremya.Api.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0.12 AS mock-external
WORKDIR /app
COPY --from=build /out/mock ./
COPY seed/personas.json ./seed/personas.json
ENV ASPNETCORE_HTTP_PORTS=5080 \
    Seed__Path=/app/seed/personas.json
EXPOSE 5080
USER $APP_UID
ENTRYPOINT ["dotnet", "AlfaVovremya.MockExternal.dll"]
