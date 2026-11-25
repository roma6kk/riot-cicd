using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using OnlineStore.Server;
using OnlineStore.Shared;

ServerSettings settings;
try
{
    settings = ServerSettings.FromEnvironment();
}
catch (ConfigurationException exception)
{
    Console.WriteLine($"[CONFIG] Ошибка конфигурации: {exception.Message}");
    return 2;
}

if (args.Length > 0 && args[0] == "healthcheck")
    return await HealthCheckAsync(settings);

foreach (var line in settings.Describe())
    Console.WriteLine(line);

using var shutdown = new CancellationTokenSource();
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    Console.WriteLine($"[SERVER] Получен сигнал SIGTERM ({settings.StopReason}): завершение работы");
    shutdown.Cancel();
});
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    Console.WriteLine("[SERVER] Получен Ctrl+C: завершение работы");
    shutdown.Cancel();
};

var instances = new InstanceManager(settings.PrimaryConnectionString, settings.ReplicaConnectionString, Console.WriteLine);
var all = new List<DbInstance> { instances.Primary };
if (instances.Replica is not null)
    all.Add(instances.Replica);

IReadOnlyList<DbInstance> ready;
try
{
    ready = await DatabaseStartup.WaitAsync(all, settings.StartupAttempts, settings.StartupDelay, Console.WriteLine, shutdown.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine("[SERVER] Остановлен во время ожидания БД");
    return 0;
}

if (ready.Count == 0)
{
    Console.WriteLine("[DB] Ни один экземпляр БД не доступен. Проверьте, что сервисы БД запущены, " +
                      "и параметры ONLINESTORE_DB / ONLINESTORE_REPLICA_DB (Host — имя сервиса в сети Docker или Service в Kubernetes, порт — внутренний порт БД)");
    return 1;
}

Console.WriteLine("[DB] Начальное состояние: выполните операцию Reset (пункт 7 клиента), чтобы Primary и Replica совпали.");

var logic = new BusinessLogic(instances, timeResponseDelay: TimeSpan.FromMilliseconds(200), log: Console.WriteLine);

var pubSub = new PubSubSystem(Console.WriteLine);
pubSub.Start();
Console.WriteLine("[Cluster] 5 узлов, лидер выбран по максимальному ID");
Console.WriteLine("[PubSub] Broker запущен, подписчики: Logger, StockService, NotificationService");

var cluster = new ClusterCoordinator(Console.WriteLine);
cluster.Elect();

var processor = new InstanceRequestProcessor(new ClusterRequestProcessor(
    new PubSubRequestProcessor(logic, pubSub, Console.WriteLine), cluster, Console.WriteLine), settings);

Console.WriteLine($"[SERVER] Сервис заказов запущен: версия {AppInfo.Version}, сборка Jenkins {settings.Build}, режим {settings.Mode}");

try
{
    await new Server(settings.Port, processor, Console.WriteLine, address: settings.ListenAddress)
        .RunAsync(shutdown.Token);
}
catch (ServerStartupException exception)
{
    Console.WriteLine($"[NET] {exception.Message}");
    return 3;
}

return 0;

static async Task<int> HealthCheckAsync(ServerSettings settings)
{
    try
    {
        var host = settings.ListenAddress.Equals(IPAddress.Any) ? IPAddress.Loopback : settings.ListenAddress;
        using var client = new TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await client.ConnectAsync(host, settings.Port, timeout.Token);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        using var writer = new StreamWriter(stream) { AutoFlush = true };
        await writer.WriteLineAsync(JsonProtocol.Serialize(new Request("Ping")));
        var response = JsonProtocol.Deserialize<Response>(await reader.ReadLineAsync(timeout.Token) ?? "");
        return response is { Success: true } ? 0 : 1;
    }
    catch
    {
        return 1;
    }
}
