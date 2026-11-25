using System.Collections.Concurrent;
using System.Diagnostics;
using OnlineStore.Shared;

namespace OnlineStore.Client;

public sealed record LoadTestResult(
    int Clients,
    int RequestsPerClient,
    int Total,
    int Succeeded,
    int BusinessRejected,
    int Failed,
    TimeSpan Elapsed,
    double Throughput,
    double AverageMs,
    double P50Ms,
    double P95Ms,
    double MaxMs,
    IReadOnlyDictionary<string, int> Errors);

public static class LoadTester
{
    public static readonly string[] BusinessRejections = ["Недостаточно товара на складе"];

    public static async Task<LoadTestResult> RunAsync(Func<Client> clientFactory, int clients, int requestsPerClient,
        Func<int, int, Request>? requestFactory = null)
    {
        requestFactory ??= DefaultRequest;
        var latencies = new ConcurrentBag<double>();
        var errors = new ConcurrentDictionary<string, int>();
        var succeeded = 0;
        var rejected = 0;
        var failed = 0;

        var stopwatch = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, clients).Select(clientIndex => Task.Run(async () =>
        {
            var client = clientFactory();
            for (var i = 0; i < requestsPerClient; i++)
            {
                var started = Stopwatch.GetTimestamp();
                var response = await client.SendAsync(requestFactory(clientIndex, i));
                latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                if (response.Success)
                    Interlocked.Increment(ref succeeded);
                else if (BusinessRejections.Contains(response.Message))
                    Interlocked.Increment(ref rejected);
                else
                {
                    Interlocked.Increment(ref failed);
                    errors.AddOrUpdate(response.Message, 1, (_, count) => count + 1);
                }
            }
        })));
        stopwatch.Stop();

        var sorted = latencies.OrderBy(value => value).ToArray();
        var total = clients * requestsPerClient;
        return new LoadTestResult(
            clients, requestsPerClient, total, succeeded, rejected, failed, stopwatch.Elapsed,
            total / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001),
            sorted.Length == 0 ? 0 : sorted.Average(),
            Percentile(sorted, 0.50),
            Percentile(sorted, 0.95),
            sorted.Length == 0 ? 0 : sorted[^1],
            errors);
    }

    public static Request DefaultRequest(int clientIndex, int requestIndex) =>
        requestIndex % 5 == 4
            ? RequestBuilder.CreateOrder(1, 1 + (clientIndex + requestIndex) % 3, 1)
            : RequestBuilder.GetProducts();

    public static void Print(LoadTestResult result)
    {
        Console.WriteLine($"Клиентов: {result.Clients}, запросов на клиента: {result.RequestsPerClient}, всего: {result.Total}");
        Console.WriteLine($"Успешно: {result.Succeeded} | Отказ бизнес-логики: {result.BusinessRejected} | Ошибок: {result.Failed}");
        Console.WriteLine($"Время: {result.Elapsed.TotalSeconds:F2} с | Пропускная способность: {result.Throughput:F1} запросов/с");
        Console.WriteLine($"Задержка, мс: средняя {result.AverageMs:F1} | p50 {result.P50Ms:F1} | p95 {result.P95Ms:F1} | max {result.MaxMs:F1}");
        foreach (var (message, count) in result.Errors)
            Console.WriteLine($"  Ошибка ×{count}: {message}");
    }

    private static double Percentile(double[] sorted, double percentile) =>
        sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(percentile * sorted.Length) - 1, 0, sorted.Length - 1)];
}
