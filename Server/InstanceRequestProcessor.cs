using OnlineStore.Shared;

namespace OnlineStore.Server;

public static class AppInfo
{
    public const string Version = "2.0";
}

public sealed class InstanceRequestProcessor(IRequestProcessor inner, ServerSettings settings) : IRequestProcessor
{
    private readonly DateTime startedAtUtc = DateTime.UtcNow;

    public ServerInfo Info => new(settings.Mode, settings.InstanceName, AppInfo.Version, settings.Build, startedAtUtc, settings.PodIp, settings.NodeName);

    public async Task<Response> HandleAsync(Request? request, int clientId)
    {
        var response = request?.Operation == "ServerInfo"
            ? new Response(true, $"Сервер {settings.InstanceName}: режим {settings.Mode}, версия {AppInfo.Version}, сборка {settings.Build}", Info, "ServerInfo")
            : await inner.HandleAsync(request, clientId);
        return response with { Server = settings.InstanceName };
    }
}
