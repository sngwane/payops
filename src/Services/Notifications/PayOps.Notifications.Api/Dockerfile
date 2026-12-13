# Build from the repo root: docker build -f src/Services/Notifications/PayOps.Notifications.Api/Dockerfile -t payops-notifications-api .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Shared/PayOps.Database/PayOps.Database.csproj src/Shared/PayOps.Database/
COPY src/Shared/PayOps.ServiceDefaults/PayOps.ServiceDefaults.csproj src/Shared/PayOps.ServiceDefaults/
COPY src/Services/Notifications/PayOps.Notifications.Data/PayOps.Notifications.Data.csproj src/Services/Notifications/PayOps.Notifications.Data/
COPY src/Services/Notifications/PayOps.Notifications.Api/PayOps.Notifications.Api.csproj src/Services/Notifications/PayOps.Notifications.Api/
RUN dotnet restore src/Services/Notifications/PayOps.Notifications.Api/PayOps.Notifications.Api.csproj
COPY src/Shared/ src/Shared/
COPY src/Services/Notifications/ src/Services/Notifications/
RUN dotnet publish src/Services/Notifications/PayOps.Notifications.Api/PayOps.Notifications.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PayOps.Notifications.Api.dll"]
