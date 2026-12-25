# syntax=docker/dockerfile:1

# ---------------------------------------------------------------------------
# Build stage
# ---------------------------------------------------------------------------
# The build runs on the builder's own platform: the published app is portable, so an arm64 image needs no emulation here.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG Channel=local
ARG BuildNumber=0
ARG BuildDate=
WORKDIR /src

# Restore first (better layer caching).
COPY ["global.json", "Directory.Build.props", "./"]
COPY ["lib/MatUi/MatUi.csproj", "lib/MatUi/"]
COPY ["src/InvoiceMesh.Core/InvoiceMesh.Core.csproj", "src/InvoiceMesh.Core/"]
COPY ["src/InvoiceMesh/InvoiceMesh.csproj", "src/InvoiceMesh/"]
RUN dotnet restore "src/InvoiceMesh/InvoiceMesh.csproj"

COPY lib lib
COPY src src
# Fall back to today's date when BuildDate is not supplied, so the version never ends in "-".
RUN BUILD_DATE="${BuildDate:-$(date -u +%Y%m%d)}" && \
    dotnet publish "src/InvoiceMesh/InvoiceMesh.csproj" \
    -c Release -o /app/publish --no-restore \
    -p:UseAppHost=false \
    -p:Channel=$Channel -p:BuildNumber=$BuildNumber -p:BuildDate=$BUILD_DATE

# ---------------------------------------------------------------------------
# Runtime stage (ASP.NET Core base image)
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# The workflow adds the version, the commit and the date (.github/workflows/build.yml).
LABEL org.opencontainers.image.title="InvoiceMesh" \
      org.opencontainers.image.description="Rechnungen jedes Formats einlesen, vereinheitlichen, prüfen und als XRechnung ausgeben" \
      org.opencontainers.image.source="https://github.com/Real-TTX/InvoiceMesh"

WORKDIR /app

# libfontconfig1: the PDF renderer (QuestPDF, Skia) asks fontconfig for fonts; fonts-dejavu-core: a font with every letter of the European languages,
# Hebrew and Arabic; fonts-wqy-microhei (5 MB): Chinese, Japanese and Korean, which a supplier may be named in.
# tesseract-ocr with six languages: the text recognition of scans and images; poppler-utils: pdftoppm turns a scanned PDF into images for it.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 fonts-dejavu-core fonts-wqy-microhei poppler-utils \
       tesseract-ocr tesseract-ocr-deu tesseract-ocr-eng tesseract-ocr-fra tesseract-ocr-spa tesseract-ocr-ita tesseract-ocr-nld \
    && rm -rf /var/lib/apt/lists/*

# The three MALLOC values keep the memory outside .NET small (pictures, PDFs): two pools instead of eight per processor core, and large blocks go back to the
# system at once. Without them the container grows with every scan and does not shrink again.
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS="" \
    INVOICEMESH_PORT=2308 \
    INVOICEMESH_DATA=/data \
    TZ=Europe/Berlin \
    DOTNET_gcServer=0 \
    DOTNET_TieredPGO=1 \
    MALLOC_ARENA_MAX=2 \
    MALLOC_MMAP_THRESHOLD_=131072 \
    MALLOC_TRIM_THRESHOLD_=131072

# Configuration (JSON), the keys of the cookies and secrets, the originals and generated files, scratch space of the backup: one volume.
RUN mkdir -p /data && chown -R $APP_UID:$APP_UID /data
VOLUME ["/data"]

EXPOSE 2308

COPY --from=build /app/publish .
USER $APP_UID

# The app checks itself (/api/health: "down" while the database does not answer), so the image needs no extra tools.
HEALTHCHECK --interval=30s --timeout=8s --start-period=40s --retries=3 \
    CMD ["dotnet", "InvoiceMesh.dll", "--healthcheck"]

ENTRYPOINT ["dotnet", "InvoiceMesh.dll"]
