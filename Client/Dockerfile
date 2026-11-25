FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Shared/OnlineStore.Shared.csproj Shared/
COPY Client/OnlineStore.Client.csproj Client/
RUN dotnet restore Client/OnlineStore.Client.csproj
COPY Shared/ Shared/
COPY Client/ Client/
RUN dotnet publish Client/OnlineStore.Client.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0 AS runtime
COPY --from=build /usr/share/dotnet/dotnet /usr/share/dotnet/dotnet
COPY --from=build /usr/share/dotnet/host /usr/share/dotnet/host
COPY --from=build /usr/share/dotnet/shared/Microsoft.NETCore.App /usr/share/dotnet/shared/Microsoft.NETCore.App
RUN ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet && dotnet --list-runtimes
ENV DOTNET_ROOT=/usr/share/dotnet
WORKDIR /app
COPY --from=build /app .
ENV ONLINESTORE_SERVER_HOST=server \
    ONLINESTORE_SERVER_PORT=5000
USER $APP_UID
ENTRYPOINT ["dotnet", "OnlineStore.Client.dll"]
