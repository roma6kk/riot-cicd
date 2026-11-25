using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using OnlineStore.Shared;

namespace OnlineStore.Client;

public sealed class Client(string? host = null, int? port = null, TimeSpan? clockOffset = null, TimeSpan? responseTimeout = null)
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    private readonly TimeSpan clockOffset = clockOffset ?? TimeSpan.Zero;
    private readonly TimeSpan responseTimeout = responseTimeout ?? TimeSpan.FromSeconds(60);

    public string Host { get; } = host ?? ClientSettings.Host;

    public int Port { get; } = port ?? ClientSettings.Port;

    public TimeSpan ClockOffset => clockOffset;

    public TimeSpan? Offset { get; private set; }

    public TimeSpan? Rtt { get; private set; }

    public TimeSpan RttHalf => Rtt.HasValue ? TimeSpan.FromTicks(Rtt.Value.Ticks / 2) : TimeSpan.Zero;

    public DateTime LocalTime => DateTime.UtcNow + clockOffset;

    public DateTime CorrectedTime => LocalTime + (Offset ?? TimeSpan.Zero);

    public async Task<Response> SendAsync(Request request)
    {
        using var client = new TcpClient();
        try
        {
            using (var connectTimeout = new CancellationTokenSource(ConnectTimeout))
                await client.ConnectAsync(Host, Port, connectTimeout.Token);
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            return new(false, "Сервер недоступен");
        }

        try
        {
            using var readTimeout = new CancellationTokenSource(responseTimeout);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            using var writer = new StreamWriter(stream) { AutoFlush = true };
            await writer.WriteLineAsync(JsonProtocol.Serialize(request));
            var line = await reader.ReadLineAsync(readTimeout.Token);
            if (line is null)
                return new(false, "Соединение с сервером прервано: ответ не получен (сервер остановлен во время операции?)");
            return JsonProtocol.Deserialize<Response>(line) ?? new(false, "Пустой ответ сервера");
        }
        catch (OperationCanceledException)
        {
            return new(false, $"Сервер не ответил за {responseTimeout.TotalSeconds:F0} с");
        }
        catch (IOException)
        {
            return new(false, "Ошибка сетевого взаимодействия: соединение с сервером прервано");
        }
        catch (System.Text.Json.JsonException)
        {
            return new(false, "Некорректный ответ сервера");
        }
    }

    public async Task<bool> WaitForServerAsync(TimeSpan timeout, Action<string>? log = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        var attempt = 0;
        while (DateTime.UtcNow < deadline)
        {
            attempt++;
            var response = await SendAsync(new Request("Ping"));
            if (response.Success)
            {
                log?.Invoke($"Сервер {Host}:{Port} доступен (попытка {attempt})");
                return true;
            }
            log?.Invoke($"Сервер {Host}:{Port} недоступен (попытка {attempt}): {response.Message}");
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
        return false;
    }

    public async Task<TimeSyncResult> SyncTimeAsync()
    {
        var requestTime = LocalTime;
        var stopwatch = Stopwatch.StartNew();
        var response = await SendAsync(new Request("TIME_REQUEST"));
        var rtt = stopwatch.Elapsed;
        var responseTime = requestTime + rtt;

        if (!response.Success || JsonProtocol.Deserialize<TimeInfo?>(JsonProtocol.Serialize(response.Data)) is not { } timeInfo)
            return new TimeSyncResult(false, LocalTime, null, null, null, null, response.Message);

        var serverTime = timeInfo.ServerTimeUtc;
        var delay = TimeSpan.FromTicks(rtt.Ticks / 2);
        var offset = serverTime + delay - responseTime;

        Offset = offset;
        Rtt = rtt;

        return new TimeSyncResult(true, LocalTime, serverTime, offset, rtt, delay, null);
    }

    public static string FormatTime(DateTime value) => value.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
}

public sealed record TimeSyncResult(
    bool Success,
    DateTime ClientLocalTime,
    DateTime? ServerTime,
    TimeSpan? Offset,
    TimeSpan? Rtt,
    TimeSpan? EstimatedDelay,
    string? Error)
{
    public static readonly TimeSyncResult Failed = new(false, default, null, null, null, null, "Ошибка синхронизации времени");
}