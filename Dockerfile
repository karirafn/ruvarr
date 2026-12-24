FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props nuget.config .editorconfig ./
COPY src/Ruvarr/Ruvarr.csproj src/Ruvarr/
RUN dotnet restore src/Ruvarr/Ruvarr.csproj

COPY src/ src/
# The SDK writes SourceRevisionId into InformationalVersion, which the UI shows as the build version.
# .git/ is in .dockerignore, so the build cannot read the commit itself and needs it passed in.
ARG GIT_SHA
RUN dotnet publish src/Ruvarr -c Release -o /app/publish -p:SourceRevisionId=$GIT_SHA

FROM mcr.microsoft.com/dotnet/aspnet:11.0
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=120s --retries=3 CMD curl -fsS http://localhost:8080/health || exit 1
ENV Ruvarr__FfmpegPath=/usr/bin/ffmpeg
RUN mkdir -p /app/data && chown app:app /app/data
RUN mkdir -p /downloads/tv /downloads/movies && chown -R app:app /downloads
USER app
ENTRYPOINT ["dotnet", "Ruvarr.dll"]
