# Provider portal image (Sprint 16). Build context = repository root:
#   docker compose -f deployment/cloud/docker-compose.yml build
# No secrets are baked in: the connection string comes from the environment (.env on the server).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Core/ src/Core/
COPY src/Infrastructure/ src/Infrastructure/
COPY src/Clients/UniversalPOS.Provider/ src/Clients/UniversalPOS.Provider/
# Its look (css, fonts) and some small helpers come from the owner portal.
COPY src/Clients/UniversalPOS.Admin/wwwroot/ src/Clients/UniversalPOS.Admin/wwwroot/
COPY src/Clients/UniversalPOS.Admin/Portal/Fmt.cs src/Clients/UniversalPOS.Admin/Portal/Qr.cs src/Clients/UniversalPOS.Admin/Portal/IconSet.cs src/Clients/UniversalPOS.Admin/Portal/PageProblems.cs src/Clients/UniversalPOS.Admin/Portal/
COPY src/Servers/UniversalPOS.Cloud.Api/LogFiles.cs src/Servers/UniversalPOS.Cloud.Api/
# install.sh downloads the code with files only its own user may read, and publish keeps that. The website runs as another user.
RUN dotnet publish src/Clients/UniversalPOS.Provider/UniversalPOS.Provider.csproj -c Release -o /app -p:UseAppHost=false && chmod -R a+rX /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The log files are on the tm-provider-logs volume.
# Cookie/antiforgery/authenticator-secret keys live on the tm-provider-keys volume, owned by the app user.
RUN mkdir /keys /logs && chown app:app /keys /logs
# Built-in non-root user of the .NET images.
USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0
EXPOSE 8080
ENTRYPOINT ["dotnet", "UniversalPOS.Provider.dll"]
