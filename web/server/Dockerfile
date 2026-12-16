FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY web/server/YTSaver.Web.csproj web/server/
RUN dotnet restore web/server/YTSaver.Web.csproj -r linux-x64
COPY YTSaver/Services/ YTSaver/Services/
COPY YTSaver/Models/ YTSaver/Models/
COPY web/server/Program.cs web/server/
RUN dotnet publish web/server/YTSaver.Web.csproj -c Release -r linux-x64 --no-self-contained --no-restore -o /out
RUN mkdir -p /seed && XDG_DATA_HOME=/seed dotnet /out/YTSaver.Web.dll --prepare

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
COPY --from=build --chown=app:app /seed/YTSaver/ /home/app/.local/share/YTSaver/
ENV XDG_DATA_HOME=/home/app/.local/share
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet","YTSaver.Web.dll"]
