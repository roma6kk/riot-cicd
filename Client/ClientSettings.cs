namespace OnlineStore.Client;

public static class ClientSettings
{
    public static string Host =>
        Environment.GetEnvironmentVariable("ONLINESTORE_SERVER_HOST") is { Length: > 0 } host ? host : "127.0.0.1";

    public static int Port =>
        int.TryParse(Environment.GetEnvironmentVariable("ONLINESTORE_SERVER_PORT"), out var port) && port is > 0 and < 65536
            ? port
            : 5000;

    public static string? Warning =>
        Environment.GetEnvironmentVariable("ONLINESTORE_SERVER_PORT") is { Length: > 0 } raw &&
        !(int.TryParse(raw, out var port) && port is > 0 and < 65536)
            ? $"ONLINESTORE_SERVER_PORT: некорректное значение «{raw}», используется порт 5000"
            : null;
}
