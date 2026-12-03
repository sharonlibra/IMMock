FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY src/IMMock/IMMock.csproj src/IMMock/
RUN dotnet restore src/IMMock/IMMock.csproj

COPY src/IMMock/ src/IMMock/
RUN dotnet publish src/IMMock/IMMock.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    IMMOCK_DATA_DIR=/app/data \
    DOTNET_RUNNING_IN_CONTAINER=true

RUN mkdir -p /app/data && chown -R app:app /app
USER app

COPY --from=build --chown=app:app /app/publish .

VOLUME ["/app/data"]
EXPOSE 8080

ENTRYPOINT ["dotnet", "IMMock.dll"]