using OnlineStore.Shared;

namespace OnlineStore.Client;

public static class KubernetesScenarios
{
    public static async Task<bool> RunAsync(Client client)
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
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} | {name} | {details}");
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
            response => (!response.Success && response.Message == "Некорректные входные данные", response.Message));
        await Step("Неизвестная операция", new Request("DeleteEverything"),
            response => (!response.Success && response.Message == "Неизвестная операция", response.Message));
        await Step("Сравнение Primary и Replica", RequestBuilder.Compare());

        var passed = results.Count(ok => ok);
        Console.WriteLine($"Итого: {passed} из {results.Count} проверок пройдено");
        return passed == results.Count;
    }

    private static List<Product>? Products(Response response) =>
        response.Success ? Deserialize<List<Product>>(response.Data) : null;

    private static T? Deserialize<T>(object? data) =>
        data is null ? default : JsonProtocol.Deserialize<T>(JsonProtocol.Serialize(data));
}
