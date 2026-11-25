using System.Diagnostics;
using System.Net.Sockets;
using OnlineStore.Shared;

namespace OnlineStore.Server;

public sealed class RequestHandler(IRequestProcessor requestProcessor, int clientId, Action<string> log)
{
    public async Task HandleAsync(TcpClient client)
    {
        using var connection = client;
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream);
        using var writer = new StreamWriter(stream) { AutoFlush = true };

        var line = await ReadLineAsync(reader);
        if (line is null)
            return;

        var request = ParseRequest(line);
        if (request?.Operation == "Ping")
        {
            await SendResponseAsync(writer, await requestProcessor.HandleAsync(request, clientId));
            return;
        }

        var operation = request?.Operation ?? "Unknown";
        var taskId = Task.CurrentId;
        var threadId = Environment.CurrentManagedThreadId;
        log($"[{Timestamp()}] Client {clientId} START | Operation: {operation} | Task: {taskId} | Thread: {threadId}");

        var stopwatch = Stopwatch.StartNew();
        Response response;
        try
        {
            response = await requestProcessor.HandleAsync(request, clientId);
        }
        catch (Exception exception)
        {
            response = new(false, "Ошибка обработки запроса");
            log($"[{Timestamp()}] Client {clientId} ERROR | {exception.GetType().Name}: {exception.Message}");
        }
        stopwatch.Stop();

        log($"[{Timestamp()}] Client {clientId} END | Operation: {operation} | Task: {taskId} | Thread: {threadId} | Elapsed: {stopwatch.Elapsed.TotalSeconds:F1} s");

        await SendResponseAsync(writer, response);
    }

    private static string Timestamp() => DateTime.Now.ToString("HH:mm:ss.fff");

    private static async Task<string?> ReadLineAsync(StreamReader reader)
    {
        try
        {
            return await reader.ReadLineAsync();
        }
        catch
        {
            return null;
        }
    }

    private static Request? ParseRequest(string line)
    {
        try
        {
            return JsonProtocol.Deserialize<Request>(line);
        }
        catch
        {
            return null;
        }
    }

            private async Task SendResponseAsync(StreamWriter writer, Response response)
    {
        try
        {
            var writeTask = writer.WriteLineAsync(JsonProtocol.Serialize(response));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var completedTask = await Task.WhenAny(writeTask, Task.Delay(Timeout.Infinite, cts.Token));
            if (completedTask != writeTask)
                throw new TimeoutException("Запись ответа превышает таймаут — клиент отключился");

            await writeTask;
        }
        catch (Exception exception)
        {
            log($"[{Timestamp()}] Client {clientId} ОТКЛЮЧЁН | {exception.GetType().Name}: {exception.Message}");
        }
    }
}
