# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/GlizzChat.Server/GlizzChat.Server.csproj src/GlizzChat.Server/
RUN dotnet restore src/GlizzChat.Server/GlizzChat.Server.csproj
COPY src/GlizzChat.Server/ src/GlizzChat.Server/
WORKDIR /src/src/GlizzChat.Server
RUN dotnet publish GlizzChat.Server.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish/ ./
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
ENV GLIZZ_DATA_PATH=/data
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "GlizzChat.Server.dll"]