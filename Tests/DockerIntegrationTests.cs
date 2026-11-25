using System.Diagnostics;
using OnlineStore.Client;
using OnlineStore.Shared;

namespace OnlineStore.Tests;

public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ONLINESTORE_DOCKER_TESTS") != "1")
            Skip = "Интеграционный тест с контейнерами: задайте ONLINESTORE_DOCKER_TESTS=1 и запустите docker compose up -d";
    }
}

internal static class DockerCompose
{
    public static string Directory { get; } = FindComposeDirectory();

    private static string FindComposeDirectory()
    {
        if (Environment.GetEnvironmentVariable("ONLINESTORE_COMPOSE_DIR") is { Length: > 0 } configured)
            return configured;

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "compose.yaml")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("compose.yaml не найден");
    }

    public static async Task<(int ExitCode, string Output)> RunAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo("docker")
        {
            WorkingDirectory = Directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("compose");
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }

    public static async Task<string> StateAsync(string service)
    {
        var (_, output) = await RunAsync("ps", "--all", "--format", "{{.State}}", service);
        return output.Trim();
    }
}

public sealed class DockerIntegrationTests
{
    private static OnlineStore.Client.Client NewClient() => new();

    private static T? Data<T>(Response response) =>
        JsonProtocol.Deserialize<T>(JsonProtocol.Serialize(response.Data));

    private static async Task<int> StockAsync(OnlineStore.Client.Client client, int productId) =>
        Data<List<Product>>(await client.SendAsync(RequestBuilder.GetProducts()))!.Single(product => product.Id == productId).Stock;

    [DockerFact]
    public async Task Compose_AllServicesRunning_ServerAcceptsRequests()
    {
        foreach (var service in new[] { "primary", "replica", "server" })
            Assert.Equal("running", await DockerCompose.StateAsync(service));

        var client = NewClient();
        Assert.True(await client.WaitForServerAsync(TimeSpan.FromSeconds(30)));
        var state = Data<InstancesInfo>(await client.SendAsync(RequestBuilder.GetInstancesState()))!;

        Assert.Equal(InstanceStatus.Available, state.Primary);
        Assert.Equal(InstanceStatus.Available, state.Replica);
    }

    [DockerFact]
    public async Task Compose_DomainOperations_WorkThroughContainers()
    {
        var client = NewClient();
        Assert.True(await client.WaitForServerAsync(TimeSpan.FromSeconds(30)));
        Assert.True((await client.SendAsync(RequestBuilder.Reset())).Success);

        var create = await client.SendAsync(RequestBuilder.CreateOrder(1, 1, 2));
        var stockAfterCreate = await StockAsync(client, 1);
        var pay = await client.SendAsync(RequestBuilder.PayOrder(1));
        var cancel = await client.SendAsync(RequestBuilder.CreateOrder(1, 4, 1));
        var cancelResult = await client.SendAsync(RequestBuilder.CancelOrder(2));
        var compare = Data<ConsistencyReport>(await client.SendAsync(RequestBuilder.Compare()))!;

        Assert.True(create.Success, create.Message);
        Assert.Equal(3, stockAfterCreate);
        Assert.True(pay.Success, pay.Message);
        Assert.True(cancel.Success, cancel.Message);
        Assert.True(cancelResult.Success, cancelResult.Message);
        Assert.Equal(1, await StockAsync(client, 4));
        Assert.True(compare.Consistent);
    }

    [DockerFact]
    public async Task Compose_PubSubAndCluster_WorkInsideContainer()
    {
        var client = NewClient();
        Assert.True(await client.WaitForServerAsync(TimeSpan.FromSeconds(30)));
        Assert.True((await client.SendAsync(RequestBuilder.Reset())).Success);
        Assert.True((await client.SendAsync(RequestBuilder.CreateOrder(1, 3, 1))).Success);
        await Task.Delay(TimeSpan.FromSeconds(4));

        var pubSub = Data<PubSubState>(await client.SendAsync(RequestBuilder.PubSubState()))!;
        var cluster = Data<ClusterState>(await client.SendAsync(RequestBuilder.ClusterState()))!;
        var proposal = await client.SendAsync(RequestBuilder.ClusterPropose("Docker=1"));

        Assert.True(pubSub.BrokerAvailable);
        Assert.Contains(pubSub.Subscribers, subscriber => subscriber.Name == "StockService" && subscriber.Delivered > 0);
        Assert.Equal(5, cluster.LeaderId);
        Assert.True(proposal.Success, proposal.Message);
    }

    [DockerFact]
    public async Task Compose_PrimaryContainerStopped_FailoverAndRecovery()
    {
        var client = NewClient();
        Assert.True(await client.WaitForServerAsync(TimeSpan.FromSeconds(30)));
        Assert.True((await client.SendAsync(RequestBuilder.Reset())).Success);

        try
        {
            Assert.Equal(0, (await DockerCompose.RunAsync("stop", "primary")).ExitCode);
            var read = await client.SendAsync(RequestBuilder.GetProducts());
            var write = await client.SendAsync(RequestBuilder.CreateOrder(1, 1, 1));

            Assert.True(read.Success, read.Message);
            Assert.Equal("Replica", read.Instance);
            Assert.True(write.Success, write.Message);
            Assert.Equal("Replica", write.Instance);
        }
        finally
        {
            await DockerCompose.RunAsync("start", "primary");
        }

        await WaitUntilAsync(async () =>
            Data<InstancesInfo>(await client.SendAsync(RequestBuilder.GetInstancesState()))?.Primary == InstanceStatus.Available);
        var recover = await client.SendAsync(RequestBuilder.RecoverPrimary());
        var afterRecovery = await client.SendAsync(RequestBuilder.GetProducts());

        Assert.True(recover.Success, recover.Message);
        Assert.Equal("Primary", afterRecovery.Instance);
        Assert.Equal(4, await StockAsync(client, 1));
    }

    [DockerFact]
    public async Task Compose_ServerContainerRestarted_DataPreserved()
    {
        var client = NewClient();
        Assert.True(await client.WaitForServerAsync(TimeSpan.FromSeconds(30)));
        Assert.True((await client.SendAsync(RequestBuilder.Reset())).Success);
        Assert.True((await client.SendAsync(RequestBuilder.CreateOrder(1, 2, 2))).Success);

        Assert.Equal(0, (await DockerCompose.RunAsync("stop", "server")).ExitCode);
        var duringStop = await client.SendAsync(RequestBuilder.GetProducts());
        Assert.Equal(0, (await DockerCompose.RunAsync("start", "server")).ExitCode);

        Assert.False(duringStop.Success);
        Assert.Equal("Сервер недоступен", duringStop.Message);
        Assert.True(await client.WaitForServerAsync(TimeSpan.FromSeconds(60)));
        var state = Data<DatabaseState>(await client.SendAsync(RequestBuilder.GetState()))!;
        Assert.Single(state.Orders);
        Assert.Equal(6, state.Products.Single(product => product.Id == 2).Stock);
        Assert.True((await client.SendAsync(RequestBuilder.PayOrder(1))).Success);
    }

    [DockerFact]
    public async Task Compose_LoadTest_NoErrors()
    {
        var client = NewClient();
        Assert.True(await client.WaitForServerAsync(TimeSpan.FromSeconds(30)));
        Assert.True((await client.SendAsync(RequestBuilder.Reset())).Success);

        var result = await LoadTester.RunAsync(NewClient, clients: 20, requestsPerClient: 25);

        Assert.Equal(0, result.Failed);
        Assert.Equal(result.Total, result.Succeeded + result.BusinessRejected);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return;
            await Task.Delay(1000);
        }
        Assert.Fail("Условие не выполнено за 60 с");
    }
}
