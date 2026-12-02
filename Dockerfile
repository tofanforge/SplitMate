# SplitMate API — used by Render (free web service, Docker runtime).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/SplitMate.Domain/SplitMate.Domain.csproj src/SplitMate.Domain/
COPY src/SplitMate.Application/SplitMate.Application.csproj src/SplitMate.Application/
COPY src/SplitMate.Infrastructure/SplitMate.Infrastructure.csproj src/SplitMate.Infrastructure/
COPY src/SplitMate.API/SplitMate.API.csproj src/SplitMate.API/
RUN dotnet restore src/SplitMate.API/SplitMate.API.csproj

COPY src/ src/
RUN dotnet publish src/SplitMate.API/SplitMate.API.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "SplitMate.API.dll"]
