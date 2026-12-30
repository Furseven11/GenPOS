# Cloud API image (Sprint 10). Build context = repository root:
#   docker compose -f deployment/cloud/docker-compose.yml build
# No secrets are baked in: connection string and signing key come from the environment (.env on the server).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Core/ src/Core/
COPY src/Infrastructure/ src/Infrastructure/
COPY src/Servers/ src/Servers/
# install.sh downloads the code with files only its own user may read, and publish keeps that. The website runs as another user.
RUN dotnet publish src/Servers/UniversalPOS.Cloud.Api/UniversalPOS.Cloud.Api.csproj -c Release -o /app -p:UseAppHost=false && chmod -R a+rX /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The log files are on the tm-api-logs volume; product pictures on their way to the counters on tm-pictures.
RUN mkdir /logs /pictures && chown app:app /logs /pictures
# Built-in non-root user of the .NET images.
USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0
EXPOSE 8080
ENTRYPOINT ["dotnet", "UniversalPOS.Cloud.Api.dll"]
