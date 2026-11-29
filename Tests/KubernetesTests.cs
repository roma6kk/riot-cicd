using System.Diagnostics;
using OnlineStore.Client;
using OnlineStore.Server;
using OnlineStore.Shared;

namespace OnlineStore.Tests;

public sealed class KubernetesSettingsTests
{
    private const string ClusterDb = "Host=riot-db-primary;Port=5432;Database=onlinestore;Username=u;Password=p";

    private static ServerSettings Parse(params (string Name, string Value)[] values)
    {
        var map = values.ToDictionary(value => value.Name, value => value.Value);
        return ServerSettings.From(name => map.GetValueOrDefault(name));
    }

    [Theory]
    [InlineData("Kubernetes")]
    [InlineData("kubernetes")]
    [InlineData("KUBERNETES")]
    public void KubernetesMode_IsAcceptedCaseInsensitive(string value)
    {
        var settings = Parse(("ONLINESTORE_MODE", value), ("ONLINESTORE_DB", ClusterDb), ("ONLINESTORE_REPLICA_DB", "none"));

        Assert.Equal(ServerSettings.KubernetesMode, settings.Mode);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    public void KubernetesMode_RejectsLocalhostDatabase(string host)
    {
        var exception = Assert.Throws<ConfigurationException>(() => Parse(
            ("ONLINESTORE_MODE", "Kubernetes"),
            ("ONLINESTORE_DB", $"Host={host};Port=5432;Database=onlinestore;Username=u;Password=p"),
            ("ONLINESTORE_REPLICA_DB", "none")));

        Assert.Contains("сам Pod", exception.Message);
        Assert.Contains("riot-db-primary", exception.Message);
    }

    [Fact]
    public void UnknownMode_ListsKubernetesAsAllowed()
    {
        var exception = Assert.Throws<ConfigurationException>(() => Parse(("ONLINESTORE_MODE", "Swarm")));

        Assert.Contains("ONLINESTORE_MODE", exception.Message);
        Assert.Contains(ServerSettings.KubernetesMode, exception.Message);
    }

    [Fact]
    public void ModeFromConfigMap_IsWrittenToLog()
    {
        var settings = Parse(("ONLINESTORE_MODE", "kubernetes"), ("ONLINESTORE_DB", ClusterDb), ("ONLINESTORE_REPLICA_DB", "none"));

        Assert.Contains("[CONFIG] Режим: Kubernetes", settings.Describe());
    }

    [Fact]
    public void Build_DefaultsToLocal_AndComesFromEnvironment()
    {
        var settings = Parse(("ONLINESTORE_BUILD", "17"));

        Assert.Equal(ServerSettings.LocalBuild, Parse().Build);
        Assert.Equal("17", settings.Build);
        Assert.Contains(settings.Describe(), line => line.Contains("сборка: 17"));
    }

    [Theory]
    [InlineData("17 ; rm -rf")]
    [InlineData("a/b")]
    public void Build_InvalidValue_IsRejected(string value)
    {
        var exception = Assert.Throws<ConfigurationException>(() => Parse(("ONLINESTORE_BUILD", value)));

        Assert.Contains("ONLINESTORE_BUILD", exception.Message);
    }
}

public sealed class KubernetesFactAttribute : FactAttribute
{
    public KubernetesFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ONLINESTORE_K8S_TESTS") != "1")
            Skip = "Интеграционный тест с Kubernetes: задайте ONLINESTORE_K8S_TESTS=1 (нужны кластер, Deployment и Service riot-server)";
    }
}

internal static class Kubectl
{
    public static async Task<(int ExitCode, string Output)> RunAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo("kubectl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }

    public static async Task<string> OutputAsync(params string[] arguments)
    {
        var (exitCode, output) = await RunAsync(arguments);
        Assert.True(exitCode == 0, $"kubectl {string.Join(' ', arguments)}: {output}");
        return output.Trim();
    }
}

internal sealed class PortForward : IAsyncDisposable
{
    private readonly Process process;

    private PortForward(Process process, int port)
    {
        this.process = process;
        Port = port;
    }

    public int Port { get; }

    public OnlineStore.Client.Client Client() => new("127.0.0.1", Port);

    public static async Task<PortForward> StartAsync(string target = "service/riot-server", int remotePort = 5000)
    {
        var port = TestServer.GetFreePort();
        var info = new ProcessStartInfo("kubectl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "port-forward", target, $"{port}:{remotePort}" })
            info.ArgumentList.Add(argument);

        var process = Process.Start(info)!;
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var forward = new PortForward(process, port);
        if (await forward.Client().WaitForServerAsync(TimeSpan.FromSeconds(30)))
            return forward;

        await forward.DisposeAsync();
        throw new InvalidOperationException($"kubectl port-forward {target} не установил соединение");
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            process.Kill();
            await process.WaitForExitAsync();
        }
        process.Dispose();
    }
}

public sealed class KubernetesIntegrationTests
{
    private const string Deployment = "riot-server";

    private static T? Data<T>(Response response) =>
        JsonProtocol.Deserialize<T>(JsonProtocol.Serialize(response.Data));

    private static async Task<int> DesiredReplicasAsync() =>
        int.Parse(await Kubectl.OutputAsync("get", "deployment", Deployment, "-o", "jsonpath={.spec.replicas}"));

    private static async Task<int> ReadyReplicasAsync() =>
        int.TryParse(await Kubectl.OutputAsync("get", "deployment", Deployment, "-o", "jsonpath={.status.readyReplicas}"), out var ready)
            ? ready
            : 0;

    private static async Task<string[]> RunningPodsAsync() =>
        (await Kubectl.OutputAsync("get", "pods", "-l", "app=riot-server", "--field-selector=status.phase=Running",
            "-o", "jsonpath={.items[*].metadata.name}"))
        .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static async Task<int> StockAsync(OnlineStore.Client.Client client, int productId) =>
        Data<List<Product>>(await client.SendAsync(RequestBuilder.GetProducts()))!.Single(product => product.Id == productId).Stock;

    [KubernetesFact]
    public async Task Deployment_AllDesiredReplicasAreReady()
    {
        var desired = await DesiredReplicasAsync();

        Assert.True(desired >= 1);
        Assert.Equal(desired, await ReadyReplicasAsync());
        Assert.Equal(desired, (await RunningPodsAsync()).Length);
    }

    [KubernetesFact]
    public async Task Service_SelectorMatchesPodLabels_AndHasEndpoints()
    {
        var selector = await Kubectl.OutputAsync("get", "service", "riot-server", "-o", "jsonpath={.spec.selector.app}");
        var label = await Kubectl.OutputAsync("get", "deployment", Deployment, "-o", "jsonpath={.spec.template.metadata.labels.app}");
        var targetPort = await Kubectl.OutputAsync("get", "service", "riot-server", "-o", "jsonpath={.spec.ports[0].targetPort}");
        var containerPort = await Kubectl.OutputAsync("get", "deployment", Deployment, "-o",
            "jsonpath={.spec.template.spec.containers[0].ports[0].containerPort}");
        var endpoints = await Kubectl.OutputAsync("get", "endpointslices", "-l", "kubernetes.io/service-name=riot-server",
            "-o", "jsonpath={.items[*].endpoints[?(@.conditions.ready==true)].addresses[0]}");

        Assert.Equal(label, selector);
        Assert.Equal(containerPort, targetPort);
        Assert.Equal(await ReadyReplicasAsync(), endpoints.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [KubernetesFact]
    public async Task DomainOperations_WorkThroughService()
    {
        await using var forward = await PortForward.StartAsync();
        var client = forward.Client();
        Assert.True((await client.SendAsync(RequestBuilder.Reset())).Success);

        var create = await client.SendAsync(RequestBuilder.CreateOrder(1, 1, 2));
        var stockAfterCreate = await StockAsync(client, 1);
        var pay = await client.SendAsync(RequestBuilder.PayOrder(1));
        var lastItem = await client.SendAsync(RequestBuilder.CreateOrder(1, 4, 1));
        var cancel = await client.SendAsync(RequestBuilder.CancelOrder(2));

        Assert.True(create.Success, create.Message);
        Assert.Equal(3, stockAfterCreate);
        Assert.True(pay.Success, pay.Message);
        Assert.True(lastItem.Success, lastItem.Message);
        Assert.True(cancel.Success, cancel.Message);
        Assert.Equal(1, await StockAsync(client, 4));
    }

    [KubernetesFact]
    public async Task InvalidRequestAndExpectedError_AreHandledThroughService()
    {
        await using var forward = await PortForward.StartAsync();
        var client = forward.Client();
        Assert.True((await client.SendAsync(RequestBuilder.Reset())).Success);

        var invalid = await client.SendAsync(new Request("CreateOrder", new Dictionary<string, string> { ["customerId"] = "x" }));
        var unknown = await client.SendAsync(new Request("DeleteEverything"));
        var garbage = await TestServer.SendRawAsync(forward.Port, "not json");
        var first = await client.SendAsync(RequestBuilder.CreateOrder(1, 4, 1));
        var second = await client.SendAsync(RequestBuilder.CreateOrder(1, 4, 1));

        Assert.Equal("Некорректные входные данные", invalid.Message);
        Assert.Equal("Неизвестная операция", unknown.Message);
        Assert.Equal("Некорректный запрос", garbage.Message);
        Assert.True(first.Success, first.Message);
        Assert.False(second.Success);
        Assert.Equal("Недостаточно товара на складе", second.Message);
    }

    [KubernetesFact]
    public async Task ConfigMapParameter_IsUsedByApplication()
    {
        var configured = await Kubectl.OutputAsync("get", "configmap", "riot-config", "-o", "jsonpath={.data.APP_MODE}");
        var key = await Kubectl.OutputAsync("get", "deployment", Deployment, "-o",
            "jsonpath={.spec.template.spec.containers[0].env[?(@.name==\"ONLINESTORE_MODE\")].valueFrom.configMapKeyRef.key}");
        var pod = (await RunningPodsAsync())[0];
        var env = await Kubectl.OutputAsync("exec", pod, "--", "printenv", "ONLINESTORE_MODE");
        var logs = await Kubectl.OutputAsync("logs", pod);
        await using var forward = await PortForward.StartAsync();
        var products = await forward.Client().SendAsync(RequestBuilder.GetProducts());

        Assert.Equal("APP_MODE", key);
        Assert.Equal(configured, env);
        Assert.Contains($"[CONFIG] Режим: {ServerSettings.KubernetesMode}", logs);
        Assert.True(products.Success, products.Message);
    }

    [KubernetesFact]
    public async Task DeployedVersion_MatchesTestedCodeAndExpectedBuild()
    {
        var expected = Environment.GetEnvironmentVariable("ONLINESTORE_EXPECTED_BUILD");
        var deploymentImage = await Kubectl.OutputAsync("get", "deployment", Deployment,
            "-o", "jsonpath={.spec.template.spec.containers[0].image}");
        var pods = (await Kubectl.OutputAsync("get", "pods", "-l", "app=riot-server", "--field-selector=status.phase=Running",
                "-o", "jsonpath={range .items[*]}{.metadata.name}|{.spec.containers[0].image}|{.metadata.deletionTimestamp}{\"\\n\"}{end}"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('|'))
            .Where(parts => parts.Length < 3 || parts[2].Length == 0)
            .ToList();
        var log = await Kubectl.OutputAsync("logs", pods[0][0]);
        await using var forward = await PortForward.StartAsync();
        var products = await forward.Client().SendAsync(RequestBuilder.GetProducts());

        Assert.Contains($"версия {AppInfo.Version}", log);
        Assert.True(products.Success, products.Message);
        if (!string.IsNullOrEmpty(expected))
        {
            Assert.Equal($"riot-server:{expected}", deploymentImage);
            Assert.All(pods, pod => Assert.Equal($"riot-server:{expected}", pod[1]));
            Assert.Contains($"сборка Jenkins {expected}", log);
        }
    }

    [KubernetesFact]
    public async Task DeletedPod_IsReplaced_AndServiceStaysAvailable()
    {
        var desired = await DesiredReplicasAsync();
        var before = await RunningPodsAsync();
        var victim = before[0];

        Assert.Equal(0, (await Kubectl.RunAsync("delete", "pod", victim, "--wait=false")).ExitCode);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
        string[] after;
        do
        {
            await Task.Delay(1000);
            after = await RunningPodsAsync();
        } while (DateTime.UtcNow < deadline &&
                 (after.Contains(victim) || after.Length != desired || await ReadyReplicasAsync() != desired));

        Assert.DoesNotContain(victim, after);
        Assert.Equal(desired, after.Length);
        Assert.Contains(after, pod => !before.Contains(pod));
        await using var forward = await PortForward.StartAsync();
        Assert.True((await forward.Client().SendAsync(RequestBuilder.GetProducts())).Success);
    }
}
