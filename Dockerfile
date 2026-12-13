FROM node:24-bookworm-slim AS assets
WORKDIR /src
COPY Web/package.json Web/package-lock.json ./Web/
RUN npm ci --prefix Web
COPY Web/ ./Web/
RUN npm --prefix Web run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Web/AnalyseDocs.Web.csproj ./Web/
RUN dotnet restore Web/AnalyseDocs.Web.csproj
COPY . ./
COPY --from=assets /src/Web/wwwroot/ ./Web/wwwroot/
RUN dotnet publish Web/AnalyseDocs.Web.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends poppler-utils tesseract-ocr tesseract-ocr-deu tesseract-ocr-eng libreoffice-writer libglib2.0-bin gvfs ffmpeg \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app/publish/ ./
USER $APP_UID
ENTRYPOINT ["dotnet", "AnalyseDocs.Web.dll"]
