# Build from the repo root: docker build -f src/Services/BankFile/PayOps.BankFile.Api/Dockerfile -t payops-bankfile-api .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Shared/PayOps.Database/PayOps.Database.csproj src/Shared/PayOps.Database/
COPY src/Shared/PayOps.ServiceDefaults/PayOps.ServiceDefaults.csproj src/Shared/PayOps.ServiceDefaults/
COPY src/Services/BankFile/PayOps.BankFile.Data/PayOps.BankFile.Data.csproj src/Services/BankFile/PayOps.BankFile.Data/
COPY src/Services/BankFile/PayOps.BankFile.Api/PayOps.BankFile.Api.csproj src/Services/BankFile/PayOps.BankFile.Api/
RUN dotnet restore src/Services/BankFile/PayOps.BankFile.Api/PayOps.BankFile.Api.csproj
COPY src/Shared/ src/Shared/
COPY src/Services/BankFile/ src/Services/BankFile/
RUN dotnet publish src/Services/BankFile/PayOps.BankFile.Api/PayOps.BankFile.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PayOps.BankFile.Api.dll"]
