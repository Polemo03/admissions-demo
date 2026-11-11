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
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Admissions.Web.dll"]
