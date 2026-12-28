FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/LoteCerto.Core/*.csproj src/LoteCerto.Core/
COPY src/LoteCerto.Api/*.csproj src/LoteCerto.Api/
COPY src/LoteCerto.Worker/*.csproj src/LoteCerto.Worker/
RUN dotnet restore src/LoteCerto.Api && dotnet restore src/LoteCerto.Worker
COPY src/ src/
RUN dotnet publish src/LoteCerto.Api -c Release --no-restore -o /publish/api && \
    dotnet publish src/LoteCerto.Worker -c Release --no-restore -o /publish/worker

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
RUN mkdir -p /app/keyring && chown "$APP_UID" /app/keyring
USER $APP_UID

FROM base AS api
COPY --from=build /publish/api .
EXPOSE 8080
ENTRYPOINT ["dotnet", "LoteCerto.Api.dll"]

FROM base AS worker
COPY --from=build /publish/worker .
ENTRYPOINT ["dotnet", "LoteCerto.Worker.dll"]
