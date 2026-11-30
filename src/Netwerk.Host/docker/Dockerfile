FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
ENV DOTNET_RUNNING_IN_CONTAINER=true

COPY Directory.Build.props Directory.Build.targets Directory.Packages.props version.txt Netwerk.sln ./
COPY src/ src/

RUN dotnet publish src/Netwerk.Host/Netwerk.Host.csproj -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV DOTNET_RUNNING_IN_CONTAINER=true

COPY --from=build /app ./
COPY src/Netwerk.Dashboard/wwwroot ./wwwroot

EXPOSE 5000
ENTRYPOINT ["dotnet", "Netwerk.dll"]
