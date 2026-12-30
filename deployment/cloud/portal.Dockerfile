# Owner portal image (Sprint 10 Step 2). Build context = repository root:
#   docker compose -f deployment/cloud/docker-compose.yml build
# No secrets are baked in: the connection string comes from the environment (.env on the server).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Core/ src/Core/
COPY src/Infrastructure/ src/Infrastructure/
COPY src/Clients/UniversalPOS.Admin/ src/Clients/UniversalPOS.Admin/
# The code that writes down server errors is shared with the Cloud API.
COPY src/Servers/UniversalPOS.Cloud.Api/ServerErrors.cs src/Servers/UniversalPOS.Cloud.Api/LogFiles.cs src/Servers/UniversalPOS.Cloud.Api/
# install.sh downloads the code with files only its own user may read, and publish keeps that. The website runs as another user.
RUN dotnet publish src/Clients/UniversalPOS.Admin/UniversalPOS.Admin.csproj -c Release -o /app -p:UseAppHost=false && chmod -R a+rX /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The log files are on the tm-portal-logs volume.
# Cookie/antiforgery/authenticator-secret keys live on the tm-portal-keys volume, owned by the app user.
# Product pictures on their way to the counters are on tm-pictures, shared with the Cloud API.
RUN mkdir /keys /logs /pictures && chown app:app /keys /logs /pictures
# Built-in non-root user of the .NET images.
USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0
EXPOSE 8080
# The version at the bottom of the menu, from install.sh: "2026-12-28 9d1fb2f". Last, so it doesn't rebuild what is above.
ARG TM_VERSION=
ENV TM_VERSION=$TM_VERSION
ENTRYPOINT ["dotnet", "UniversalPOS.Admin.dll"]
