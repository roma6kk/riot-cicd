using OnlineStore.Client;
using OnlineStore.Shared;

namespace OnlineStore.Tests;

public sealed class LoadTests
{
    [Fact]
    public async Task ConcurrentClients_AllRequestsHandledWithoutErrors()
    {
        DbFixture.Reset();
        await using var server = new TestServer();

        var result = await LoadTester.RunAsync(() => new OnlineStore.Client.Client(port: server.Port), clients: 20, requestsPerClient: 25);

        Assert.Equal(500, result.Total);
        Assert.Equal(0, result.Failed);
        Assert.Equal(result.Total, result.Succeeded + result.BusinessRejected);
        Assert.True(result.Throughput > 10, $"Пропускная способность {result.Throughput:F1} запросов/с");
    }

    [Fact]
    public async Task ConcurrentOrders_StockStaysConsistent()
    {
        DbFixture.Reset();
        await using var server = new TestServer();

        var result = await LoadTester.RunAsync(() => new OnlineStore.Client.Client(port: server.Port), clients: 10, requestsPerClient: 3,
            (_, _) => RequestBuilder.CreateOrder(1, 2, 1));

        Assert.Equal(0, result.Failed);
        Assert.Equal(8, result.Succeeded);
        Assert.Equal(22, result.BusinessRejected);
        Assert.Equal(0, DbFixture.Stock(2));
        Assert.Equal(8, DbFixture.Count("SELECT COUNT(*) FROM orders"));
    }

    [Fact]
    public async Task ServerUnavailable_LoadTestReportsErrors()
    {
        var result = await LoadTester.RunAsync(() => new OnlineStore.Client.Client(port: TestServer.GetFreePort()), 2, 3,
            (_, _) => new Request("GetProducts"));

        Assert.Equal(6, result.Failed);
        Assert.Equal(6, result.Errors["Сервер недоступен"]);
    }
}
