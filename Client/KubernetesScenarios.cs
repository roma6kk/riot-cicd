using OnlineStore.Shared;

namespace OnlineStore.Client;

public static class KubernetesScenarios
{
    public static async Task<bool> InfoAsync(Client client)
    {
        var response = await client.SendAsync(RequestBuilder.ServerInfo());
        if (!response.Success || Deserialize<ServerInfo>(response.Data) is not { } info)
        {
            Console.WriteLine($"FAIL: {response.Message}");
            return false;
        }

        Console.WriteLine($"Сервер: {client.Host}:{client.Port}");
        Console.WriteLine($"Режим ONLINESTORE_MODE (в Kubernetes — из ConfigMap riot-config, ключ APP_MODE): {info.Mode}");
        Console.WriteLine($"Экземпляр (Pod или хост): {info.Instance}");
        Console.WriteLine($"IP Pod: {info.PodIp ?? "—"}, узел: {info.NodeName ?? "—"}");
        Console.WriteLine($"Версия приложения: {info.Version}, сборка: {info.Build}, запущен: {info.StartedAtUtc.ToLocalTime():HH:mm:ss}");
        return true;
    }

    public static async Task<Dictionary<string, int>> DistributionAsync(Client client, int requests)
    {
        var counts = new Dictionary<string, int>();
        for (var i = 0; i < requests; i++)
        {
            var response = await client.SendAsync(RequestBuilder.ServerInfo());
            var key = response.Success ? response.Server ?? "?" : $"ошибка: {response.Message}";
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        Console.WriteLine($"Распределение {requests} запросов ServerInfo по экземплярам:");
        foreach (var (server, count) in counts.OrderBy(pair => pair.Key))
            Console.WriteLine($"  {server}: {count}");
        return counts;
    }

    public static async Task<bool> RunAsync(Client client, int distributionRequests = 30)
    {
        Console.WriteLine($"=== Проверка приложения в Kubernetes: сервер {client.Host}:{client.Port} ===");
        if (!await client.WaitForServerAsync(TimeSpan.FromSeconds(30), Console.WriteLine))
        {
            Console.WriteLine("FAIL: Сервер недоступен — проверьте Pod, Service и kubectl port-forward");
            return false;
        }

        var results = new List<bool>();

        async Task<Response> Step(string name, Request request, Func<Response, (bool, string)>? check = null)
        {
            var response = await client.SendAsync(request);
            var (ok, details) = check?.Invoke(response) ?? (response.Success, response.Message);
            results.Add(ok);
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} | {name} | {details} | Pod: {response.Server ?? "—"}" +
                              (response.Instance is null ? "" : $" | БД: {response.Instance}"));
            return response;
        }

        results.Add(await InfoAsync(client));
        var distribution = await DistributionAsync(client, distributionRequests);
        results.Add(distribution.Keys.All(key => !key.StartsWith("ошибка")));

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
            response => (!response.Success && response.Message == "Некорректные входные данные", response.Message));
        await Step("Неизвестная операция", new Request("DeleteEverything"),
            response => (!response.Success && response.Message == "Неизвестная операция", response.Message));
        await Step("Сравнение Primary и Replica", RequestBuilder.Compare());

        var passed = results.Count(ok => ok);
        Console.WriteLine($"Итого: {passed} из {results.Count} проверок пройдено");
        return passed == results.Count;
    }

    public static async Task<bool> RaceAsync(Client client, int parallel)
    {
        Console.WriteLine($"=== {parallel} клиентов одновременно заказывают последний экземпляр товара 4 ===");
        var reset = await client.SendAsync(RequestBuilder.Reset());
        Console.WriteLine($"Reset: {reset.Message}");

        var responses = await Task.WhenAll(Enumerable.Range(1, parallel).Select(_ =>
            Task.Run(() => new Client(client.Host, client.Port).SendAsync(RequestBuilder.CreateOrder(1, 4, 1)))));

        for (var i = 0; i < responses.Length; i++)
            Console.WriteLine($"Клиент {i + 1}: {(responses[i].Success ? "SUCCESS" : "FAIL")} — {responses[i].Message} | Pod: {responses[i].Server ?? "—"}");

        var state = Deserialize<DatabaseState>((await client.SendAsync(RequestBuilder.GetState())).Data);
        var stock = state?.Products.SingleOrDefault(product => product.Id == 4)?.Stock;
        var orders = state?.Orders.Count ?? -1;
        var succeeded = responses.Count(response => response.Success);
        var pods = responses.Select(response => response.Server).OfType<string>().Distinct().ToList();

        Console.WriteLine(pods.Count == 0
            ? "Экземпляр в ответах не указан (образ сервера до ЛР №9): распределение по Pod — по журналам kubectl logs"
            : $"Запросы обработали экземпляров: {pods.Count} ({string.Join(", ", pods)})");
        Console.WriteLine($"Успешных заказов: {succeeded} (ожидается 1), заказов в БД: {orders}, остаток товара 4: {stock} (ожидается 0)");
        var ok = succeeded == 1 && orders == 1 && stock == 0;
        Console.WriteLine(ok ? "Результат: корректно, товар не продан дважды" : "Результат: НАРУШЕНИЕ — товар продан больше одного раза");
        return ok;
    }

    private static List<Product>? Products(Response response) =>
        response.Success ? Deserialize<List<Product>>(response.Data) : null;

    private static T? Deserialize<T>(object? data) =>
        data is null ? default : JsonProtocol.Deserialize<T>(JsonProtocol.Serialize(data));
}
