using System.Net;
using System.Net.Sockets;
using Npgsql;
using OnlineStore.Server;
using OnlineStore.Shared;

namespace OnlineStore.Tests;

public sealed class ServerSettingsTests
{
    private static ServerSettings Parse(params (string Name, string Value)[] values)
    {
        var map = values.ToDictionary(value => value.Name, value => value.Value);
        return ServerSettings.From(name => map.GetValueOrDefault(name));
    }

    [Fact]
    public void Defaults_UseLocalModeAndLoopback()
    {
        var settings = Parse();

        Assert.Equal(ServerSettings.LocalMode, settings.Mode);
        Assert.Equal(IPAddress.Loopback, settings.ListenAddress);
        Assert.Equal(5000, settings.Port);
        Assert.Equal(Db.DefaultConnectionString, settings.PrimaryConnectionString);
        Assert.Equal(Db.DefaultReplicaConnectionString, settings.ReplicaConnectionString);
    }

    [Fact]
    public void EnvironmentVariables_OverrideDefaults()
    {
        var settings = Parse(
            ("ONLINESTORE_MODE", "Docker"),
            ("ONLINESTORE_LISTEN", "0.0.0.0"),
            ("ONLINESTORE_PORT", "6000"),
            ("ONLINESTORE_DB", "Host=primary;Port=5432;Database=onlinestore;Username=u;Password=p"),
            ("ONLINESTORE_REPLICA_DB", "Host=replica;Port=5432;Database=onlinestore;Username=u;Password=p"),
            ("ONLINESTORE_DB_STARTUP_ATTEMPTS", "3"),
            ("ONLINESTORE_DB_STARTUP_DELAY_MS", "100"));

        Assert.Equal(ServerSettings.DockerMode, settings.Mode);
        Assert.Equal(IPAddress.Any, settings.ListenAddress);
        Assert.Equal(6000, settings.Port);
        Assert.Contains("Host=primary", settings.PrimaryConnectionString);
        Assert.Contains("Host=replica", settings.ReplicaConnectionString);
        Assert.Equal(3, settings.StartupAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(100), settings.StartupDelay);
    }

    [Fact]
    public void ReplicaNone_DisablesReplica()
    {
        Assert.Null(Parse(("ONLINESTORE_REPLICA_DB", "none")).ReplicaConnectionString);
    }

    [Theory]
    [InlineData("ONLINESTORE_PORT", "abc")]
    [InlineData("ONLINESTORE_PORT", "70000")]
    [InlineData("ONLINESTORE_PORT", "0")]
    [InlineData("ONLINESTORE_LISTEN", "not-an-ip")]
    [InlineData("ONLINESTORE_MODE", "Swarm")]
    [InlineData("ONLINESTORE_DB", "Port=5432;Database=onlinestore")]
    [InlineData("ONLINESTORE_DB", "Host=primary;Port=abc")]
    [InlineData("ONLINESTORE_DB_STARTUP_ATTEMPTS", "-1")]
    public void InvalidValue_ThrowsConfigurationExceptionWithVariableName(string name, string value)
    {
        var exception = Assert.Throws<ConfigurationException>(() => Parse((name, value)));

        Assert.Contains(name, exception.Message);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    public void DockerMode_RejectsLocalhostDatabase(string host)
    {
        var exception = Assert.Throws<ConfigurationException>(() => Parse(
            ("ONLINESTORE_MODE", "Docker"),
            ("ONLINESTORE_DB", $"Host={host};Port=5432;Database=onlinestore;Username=u;Password=p"),
            ("ONLINESTORE_REPLICA_DB", "none")));

        Assert.Contains("сам контейнер", exception.Message);
    }

    [Fact]
    public void Describe_MasksPassword()
    {
        var lines = Parse(("ONLINESTORE_DB", "Host=db;Database=onlinestore;Username=u;Password=secret")).Describe().ToList();

        Assert.DoesNotContain(lines, line => line.Contains("secret"));
        Assert.Contains(lines, line => line.Contains("Password=***"));
    }
}

public sealed class ContainerizationTests
{
    private static readonly Dictionary<string, string> OrderData = new()
    {
        ["customerId"] = "1", ["productId"] = "1", ["quantity"] = "1"
    };

    private static (string Host, int Port) Target(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        return (builder.Host!, builder.Port);
    }

    private static string ThroughProxy(string connectionString, TcpProxy proxy) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Host = "127.0.0.1", Port = proxy.Port, Pooling = true }.ConnectionString;

    private static TcpProxy CreateProxy(string connectionString)
    {
        var (host, port) = Target(connectionString);
        return new TcpProxy(host, port);
    }

    private static T? Data<T>(Response response) =>
        JsonProtocol.Deserialize<T>(JsonProtocol.Serialize(response.Data));

    [Fact]
    public async Task Server_ListensOnConfiguredAddress_AndAnswersPing()
    {
        DbFixture.EnsureInitialized();
        var port = TestServer.GetFreePort();
        using var cancellation = new CancellationTokenSource();
        var logic = new BusinessLogic(DbFixture.ConnectionString, TimeSpan.Zero, log: _ => { });
        var run = new OnlineStore.Server.Server(port, logic, _ => { }, address: IPAddress.Any).RunAsync(cancellation.Token);
        await Task.Delay(200);

        var ping = await TestServer.SendAsync(port, new Request("Ping"));
        var products = await TestServer.SendAsync(port, new Request("GetProducts"));

        Assert.True(ping.Success);
        Assert.Equal("PONG", ping.Message);
        Assert.True(products.Success);
        cancellation.Cancel();
        await run;
    }

    [Fact]
    public async Task PortAlreadyInUse_ThrowsServerStartupException()
    {
        await using var first = new TestServer();

        var exception = await Assert.ThrowsAsync<ServerStartupException>(() =>
            new OnlineStore.Server.Server(first.Port, first.Logic, _ => { }).RunAsync(CancellationToken.None));

        Assert.Contains($"Порт {first.Port}", exception.Message);
        Assert.Contains("занят", exception.Message);
    }

    [Fact]
    public async Task DatabaseStopped_ServerReturnsClearErrorAndStaysAlive()
    {
        DbFixture.Reset();
        await using var proxy = CreateProxy(DbFixture.ConnectionString);
        proxy.Start();
        var logic = new BusinessLogic(ThroughProxy(DbFixture.ConnectionString, proxy), TimeSpan.Zero, log: _ => { });
        await using var server = new TestServer(logic: logic);
        Assert.True((await TestServer.SendAsync(server.Port, new Request("GetProducts"))).Success);

        await proxy.StopAsync();
        var duringOutage = await TestServer.SendAsync(server.Port, new Request("GetProducts"));
        var ping = await TestServer.SendAsync(server.Port, new Request("Ping"));

        Assert.False(duringOutage.Success);
        Assert.Contains("сервис БД недоступен", duringOutage.Message);
        Assert.True(ping.Success);
    }

    [Fact]
    public async Task DatabaseRestarted_OperationsResume()
    {
        DbFixture.Reset();
        await using var proxy = CreateProxy(DbFixture.ConnectionString);
        proxy.Start();
        var logic = new BusinessLogic(ThroughProxy(DbFixture.ConnectionString, proxy), TimeSpan.Zero, log: _ => { });
        await using var server = new TestServer(logic: logic);
        Assert.True((await TestServer.SendAsync(server.Port, new Request("CreateOrder", OrderData))).Success);

        await proxy.StopAsync();
        Assert.False((await TestServer.SendAsync(server.Port, new Request("CreateOrder", OrderData))).Success);
        proxy.Start();

        var afterRestart = await TestServer.SendAsync(server.Port, new Request("CreateOrder", OrderData));

        Assert.True(afterRestart.Success, afterRestart.Message);
        Assert.Equal(2, DbFixture.Count("SELECT COUNT(*) FROM orders"));
        Assert.Equal(3, DbFixture.Stock(1));
    }

    [Fact]
    public async Task ServerRestarted_DataIsPreservedAndOperationsContinue()
    {
        DbFixture.Reset();
        await using (var first = new TestServer())
        {
            Assert.True((await TestServer.SendAsync(first.Port, new Request("CreateOrder",
                new Dictionary<string, string> { ["customerId"] = "1", ["productId"] = "2", ["quantity"] = "3" }))).Success);
        }

        await using var second = new TestServer();
        var state = Data<DatabaseState>(await TestServer.SendAsync(second.Port, new Request("GetState")))!;
        var pay = await TestServer.SendAsync(second.Port, new Request("PayOrder",
            new Dictionary<string, string> { ["orderId"] = "1" }));

        Assert.Single(state.Orders);
        Assert.Equal(5, state.Products.Single(product => product.Id == 2).Stock);
        Assert.True(pay.Success, pay.Message);
        Assert.Equal(1, DbFixture.Count("SELECT COUNT(*) FROM payments"));
    }

    [Fact]
    public async Task PrimaryNetworkFailure_RequestsGoToReplica_AndReturnAfterRestart()
    {
        DbFixture.Reset();
        DbFixture.EnsureReplicaInitialized();
        Db.ResetData(DbFixture.ReplicaConnectionString);
        await using var proxy = CreateProxy(DbFixture.ConnectionString);
        proxy.Start();
        var instances = new InstanceManager(ThroughProxy(DbFixture.ConnectionString, proxy), DbFixture.ReplicaConnectionString);
        IRequestProcessor logic = new BusinessLogic(instances, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);

        var before = await logic.HandleAsync(new Request("GetProducts"), 1);
        await proxy.StopAsync();
        var during = await logic.HandleAsync(new Request("GetProducts"), 1);
        var state = Data<InstancesInfo>(await logic.HandleAsync(new Request("GetInstancesState"), 1))!;
        proxy.Start();
        var after = await logic.HandleAsync(new Request("GetProducts"), 1);

        Assert.Equal("Primary", before.Instance);
        Assert.True(during.Success);
        Assert.Equal("Replica", during.Instance);
        Assert.Equal(InstanceStatus.Unavailable, state.Primary);
        Assert.True(after.Success);
        Assert.Equal("Primary", after.Instance);
    }

    [Fact]
    public async Task BothDatabasesUnavailable_ReturnsUnderstandableMessage()
    {
        var instances = new InstanceManager(
            "Host=127.0.0.1;Port=1;Database=onlinestore;Username=u;Password=p",
            "Host=127.0.0.1;Port=2;Database=onlinestore;Username=u;Password=p");
        IRequestProcessor logic = new BusinessLogic(instances, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);

        var response = await logic.HandleAsync(new Request("GetProducts"), 1);

        Assert.False(response.Success);
        Assert.Contains("Оба экземпляра недоступны", response.Message);
    }

    [Fact]
    public async Task DatabaseStartup_WaitsUntilDatabaseBecomesReady()
    {
        DbFixture.EnsureInitialized();
        await using var proxy = CreateProxy(DbFixture.ConnectionString);
        var instance = new DbInstance("Primary", ThroughProxy(DbFixture.ConnectionString, proxy));
        var logs = new List<string>();

        var wait = DatabaseStartup.WaitAsync([instance], 20, TimeSpan.FromMilliseconds(200), line => { lock (logs) logs.Add(line); });
        await Task.Delay(700);
        proxy.Start();
        var ready = await wait;

        Assert.Single(ready);
        Assert.True(instance.Initialized);
        Assert.Contains(logs, line => line.Contains("не готов"));
        Assert.Contains(logs, line => line.Contains("Primary готов"));
    }

    [Fact]
    public async Task DatabaseStartup_GivesUpAfterConfiguredAttempts()
    {
        var instance = new DbInstance("Primary", "Host=127.0.0.1;Port=1;Database=onlinestore;Username=u;Password=p;Timeout=1");
        var logs = new List<string>();

        var ready = await DatabaseStartup.WaitAsync([instance], 3, TimeSpan.Zero, logs.Add);

        Assert.Empty(ready);
        Assert.Equal(3, logs.Count(line => line.Contains("не готов")));
        Assert.Contains(logs, line => line.Contains("недоступен после 3 попыток"));
    }

    [Fact]
    public async Task Client_ServerStoppedDuringOperation_ReturnsInterruptedMessage()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serverSide = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(accepted.GetStream());
            await reader.ReadLineAsync();
        });

        var response = await new OnlineStore.Client.Client(port: port).SendAsync(new Request("CreateOrder", OrderData));
        await serverSide;
        listener.Stop();

        Assert.False(response.Success);
        Assert.Contains("прервано", response.Message);
    }

    [Fact]
    public async Task Client_UnknownServiceName_ReturnsServerUnavailable()
    {
        var response = await new OnlineStore.Client.Client(host: "no-such-service.invalid", port: 5000)
            .SendAsync(new Request("GetProducts"));

        Assert.False(response.Success);
        Assert.Equal("Сервер недоступен", response.Message);
    }

    [Fact]
    public async Task Client_WaitsForServerThatStartsLater()
    {
        DbFixture.EnsureInitialized();
        var port = TestServer.GetFreePort();
        var client = new OnlineStore.Client.Client(port: port);
        using var cancellation = new CancellationTokenSource();
        var logic = new BusinessLogic(DbFixture.ConnectionString, TimeSpan.Zero, log: _ => { });

        var wait = client.WaitForServerAsync(TimeSpan.FromSeconds(15));
        await Task.Delay(1500);
        var run = new OnlineStore.Server.Server(port, logic, _ => { }).RunAsync(cancellation.Token);

        Assert.True(await wait);
        cancellation.Cancel();
        await run;
    }

    [Fact]
    public async Task Client_ResponseTimeout_ReturnsTimeoutMessage()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accept = listener.AcceptTcpClientAsync();

        var response = await new OnlineStore.Client.Client(port: port, responseTimeout: TimeSpan.FromMilliseconds(500))
            .SendAsync(new Request("GetProducts"));
        (await accept).Dispose();
        listener.Stop();

        Assert.False(response.Success);
        Assert.Contains("не ответил", response.Message);
    }
}
