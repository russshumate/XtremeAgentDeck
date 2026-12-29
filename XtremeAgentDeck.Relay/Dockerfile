# The relay as a container image. Build from the repository root:
#   docker build -f XtremeAgentDeck.Relay/Dockerfile -t agentdeck-relay .
# It listens on $PORT (8080 by default). Put it behind a TLS-terminating proxy or ingress so companions use wss://.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY XtremeAgentDeck.Core/XtremeAgentDeck.Core.csproj XtremeAgentDeck.Core/
COPY XtremeAgentDeck.Relay/XtremeAgentDeck.Relay.csproj XtremeAgentDeck.Relay/
RUN dotnet restore XtremeAgentDeck.Relay/XtremeAgentDeck.Relay.csproj
COPY XtremeAgentDeck.Core/ XtremeAgentDeck.Core/
COPY XtremeAgentDeck.Relay/ XtremeAgentDeck.Relay/
RUN dotnet publish XtremeAgentDeck.Relay/XtremeAgentDeck.Relay.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app ./
ENV PORT=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "XtremeAgentDeck.Relay.dll"]
