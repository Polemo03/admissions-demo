FROM python:3.12-slim AS pdf-font
# 保留官方字型的字形，建置時只固定 Regular 字重。
ADD --checksum=sha256:6b40dd16cf1b73b5a7a0ed2472d641b60e3e85e87211abd20009f67d841425da https://raw.githubusercontent.com/notofonts/noto-cjk/Sans2.004/Sans/Variable/TTF/NotoSansCJKtc-VF.ttf /source.ttf
RUN pip install --no-cache-dir fonttools==4.61.1 \
    && fonttools varLib.instancer /source.ttf wght=400 --update-name-table -o /NotoSansCJKtc-Regular.ttf

ADD --checksum=sha256:55138aa33b5f1f6f68809895338b947f395f344eb6381d424b2420d6daa6a844 https://github.com/mozilla/pdf.js/releases/download/v6.5.438/pdfjs-6.5.438-legacy-dist.zip /pdfjs.zip
RUN python -m zipfile -e /pdfjs.zip /pdfjs

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Admissions.Web/Admissions.Web.csproj src/Admissions.Web/
RUN dotnet restore src/Admissions.Web/Admissions.Web.csproj
COPY src/ src/
RUN dotnet publish src/Admissions.Web/Admissions.Web.csproj -c Release -o /out --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
RUN mkdir -p /app/data/uploads /app/data/keys && chown -R app:app /app/data
COPY --from=build /out .
COPY --from=pdf-font /NotoSansCJKtc-Regular.ttf /app/fonts/
COPY --from=pdf-font /pdfjs/ /app/wwwroot/pdfjs/
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Admissions.Web.dll"]
