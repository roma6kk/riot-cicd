FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Shared/OnlineStore.Shared.csproj Shared/
COPY Server/OnlineStore.Server.csproj Server/
RUN dotnet restore Server/OnlineStore.Server.csproj
COPY Shared/ Shared/
COPY Server/ Server/
RUN dotnet publish Server/OnlineStore.Server.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0 AS runtime
COPY --from=build /usr/share/dotnet/dotnet /usr/share/dotnet/dotnet
COPY --from=build /usr/share/dotnet/host /usr/share/dotnet/host
COPY --from=build /usr/share/dotnet/shared/Microsoft.NETCore.App /usr/share/dotnet/shared/Microsoft.NETCore.App
RUN ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet && dotnet --list-runtimes
ENV DOTNET_ROOT=/usr/share/dotnet
WORKDIR /app
COPY --from=build /app .
ARG APP_BUILD=local
ENV ONLINESTORE_BUILD=$APP_BUILD
ENV ONLINESTORE_MODE=Docker \
    ONLINESTORE_LISTEN=0.0.0.0 \
    ONLINESTORE_PORT=5000
EXPOSE 5000
USER $APP_UID
HEALTHCHECK --interval=10s --timeout=5s --start-period=60s --retries=3 \
    CMD ["dotnet", "OnlineStore.Server.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "OnlineStore.Server.dll"]
