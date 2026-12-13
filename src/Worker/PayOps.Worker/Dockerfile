# Build from the repo root: docker build -f src/Worker/PayOps.Worker/Dockerfile -t payops-worker .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Shared/PayOps.Database/PayOps.Database.csproj src/Shared/PayOps.Database/
COPY src/Services/BankFile/PayOps.BankFile.Data/PayOps.BankFile.Data.csproj src/Services/BankFile/PayOps.BankFile.Data/
COPY src/Services/Notifications/PayOps.Notifications.Data/PayOps.Notifications.Data.csproj src/Services/Notifications/PayOps.Notifications.Data/
COPY src/Worker/PayOps.Worker/PayOps.Worker.csproj src/Worker/PayOps.Worker/
RUN dotnet restore src/Worker/PayOps.Worker/PayOps.Worker.csproj
COPY src/Shared/ src/Shared/
COPY src/Services/BankFile/PayOps.BankFile.Data/ src/Services/BankFile/PayOps.BankFile.Data/
COPY src/Services/Notifications/PayOps.Notifications.Data/ src/Services/Notifications/PayOps.Notifications.Data/
COPY src/Worker/PayOps.Worker/ src/Worker/PayOps.Worker/
RUN dotnet publish src/Worker/PayOps.Worker/PayOps.Worker.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "PayOps.Worker.dll"]
