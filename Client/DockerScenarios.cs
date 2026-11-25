using OnlineStore.Shared;

namespace OnlineStore.Client;

public static class DockerScenarios
{
    public static async Task<bool> RunAsync(Client client)
    {
        Console.WriteLine($"=== Проверка основных операций: сервер {client.Host}:{client.Port} ===");
        if (!await client.WaitForServerAsync(TimeSpan.FromSeconds(30), Console.WriteLine))
        {
            Console.WriteLine("FAIL: Сервер недоступен — проверьте, что контейнер сервера запущен и порт опубликован");
            return false;
        }

        var results = new List<(string Operation, bool Ok, string Details)>();

        async Task<Response> Step(string name, Request request, Func<Response, (bool, string)>? check = null)
        {
            var response = await client.SendAsync(request);
            var (ok, details) = check?.Invoke(response) ?? (response.Success, response.Message);
            results.Add((name, ok, details));
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} | {name} | {details}" +
                              (response.Instance is null ? "" : $" | экземпляр: {response.Instance}"));
            return response;
        }

        await Step("Reset", RequestBuilder.Reset());
        await Step("GetProducts", RequestBuilder.GetProducts(), response =>
            (response.Success, Products(response) is { } products
                ? string.Join(", ", products.Select(product => $"{product.Name}={product.Stock}"))
                : response.Message));
        await Step("CreateOrder (товар 1, 2 шт.)", RequestBuilder.CreateOrder(1, 1, 2));
        await Step("Остаток товара 1 после заказа", RequestBuilder.GetProducts(), response =>
            Products(response)?.SingleOrDefault(product => product.Id == 1) is { } product
                ? (product.Stock == 3, $"stock={product.Stock} (ожидается 3)")
                : (false, response.Message));
        await Step("PayOrder (заказ 1)", RequestBuilder.PayOrder(1));
        await Step("CreateOrder (товар 4, последний экземпляр)", RequestBuilder.CreateOrder(1, 4, 1));
        await Step("CreateOrder (товар 4, ресурс исчерпан)", RequestBuilder.CreateOrder(1, 4, 1), response =>
            (!response.Success && response.Message == "Недостаточно товара на складе", response.Message));
        await Step("CancelOrder (заказ 2)", RequestBuilder.CancelOrder(2));
        await Step("Остаток товара 4 после отмены", RequestBuilder.GetProducts(), response =>
            Products(response)?.SingleOrDefault(product => product.Id == 4) is { } product
                ? (product.Stock == 1, $"stock={product.Stock} (ожидается 1)")
                : (false, response.Message));
        await Step("Невалидный запрос", new Request("CreateOrder", new Dictionary<string, string> { ["customerId"] = "x" }),
            response => (!response.Success, response.Message));
        await Step("Primary / Replica", RequestBuilder.GetInstancesState(), response =>
            Deserialize<InstancesInfo>(response.Data) is { } info
                ? (info.Primary == InstanceStatus.Available, $"Primary={info.Primary}, Replica={info.Replica}, InSync={info.ReplicaInSync}")
                : (false, response.Message));
        await Step("Сравнение Primary и Replica", RequestBuilder.Compare());

        await Task.Delay(TimeSpan.FromSeconds(5));
        await Step("Pub/Sub: доставка событий", RequestBuilder.PubSubState(), response =>
            Deserialize<PubSubState>(response.Data) is { } state
                ? (state.BrokerAvailable && state.Subscribers.All(subscriber => subscriber.Delivered > 0),
                    $"{state.Broker}: " + string.Join(", ", state.Subscribers.Select(subscriber =>
                        $"{subscriber.Name} delivered={subscriber.Delivered} failed={subscriber.Failed}")))
                : (false, response.Message));
        await Step("Кластер: лидер и узлы", RequestBuilder.ClusterState(), response =>
            Deserialize<ClusterState>(response.Data) is { } cluster
                ? (cluster.LeaderId is not null,
                    $"Leader=Node {cluster.LeaderId}, " + string.Join(", ", cluster.Nodes.Select(node => $"{node.Id}:{node.Role}/{node.Status}")))
                : (false, response.Message));
        await Step("Кластер: голосование", RequestBuilder.ClusterPropose("DockerConfig=1"));

        var passed = results.Count(result => result.Ok);
        Console.WriteLine($"Итого: {passed} из {results.Count} проверок пройдено");
        return passed == results.Count;
    }

    private static List<Product>? Products(Response response) =>
        response.Success ? Deserialize<List<Product>>(response.Data) : null;

    private static T? Deserialize<T>(object? data) =>
        data is null ? default : JsonProtocol.Deserialize<T>(JsonProtocol.Serialize(data));
}
