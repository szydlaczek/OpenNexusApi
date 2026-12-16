# Context is the isolated publish subset prepared by build.sh.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble@sha256:70aed2775011f119f2f2cca25a498b252db7bd67e6a683fd2b76ac729c21e784
WORKDIR /app
COPY runtime/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "OpenNexusApi.dll"]
