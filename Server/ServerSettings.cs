using System.Net;
using Npgsql;

namespace OnlineStore.Server;

public sealed class ConfigurationException(string message) : Exception(message);

public sealed record ServerSettings(
    IPAddress ListenAddress,
    int Port,
    string Mode,
    string PrimaryConnectionString,
    string? ReplicaConnectionString,
    int StartupAttempts,
    TimeSpan StartupDelay,
    string InstanceName,
    string? PodIp = null,
    string? NodeName = null,
    string Build = ServerSettings.LocalBuild)
{
    public const string LocalMode = "Local";
    public const string DockerMode = "Docker";
    public const string KubernetesMode = "Kubernetes";
    public const string LocalBuild = "local";

    private static readonly string[] Modes = [LocalMode, DockerMode, KubernetesMode];

    public static ServerSettings FromEnvironment() => From(Environment.GetEnvironmentVariable);

    public static ServerSettings From(Func<string, string?> read)
    {
        string? Value(string name) => read(name) is { } raw && !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : null;

        var listenRaw = Value("ONLINESTORE_LISTEN") ?? "127.0.0.1";
        if (!IPAddress.TryParse(listenRaw, out var listenAddress))
            throw new ConfigurationException($"ONLINESTORE_LISTEN: некорректный IP-адрес «{listenRaw}»");

        var port = ParseInt(Value("ONLINESTORE_PORT"), 5000, 1, 65535, "ONLINESTORE_PORT");

        var modeRaw = Value("ONLINESTORE_MODE") ?? LocalMode;
        var mode = Modes.FirstOrDefault(known => known.Equals(modeRaw, StringComparison.OrdinalIgnoreCase))
                   ?? throw new ConfigurationException(
                       $"ONLINESTORE_MODE: неизвестный режим «{modeRaw}» (допустимо: {string.Join(", ", Modes)})");

        var primary = Value("ONLINESTORE_DB") ?? Db.DefaultConnectionString;
        ValidateConnectionString(primary, "ONLINESTORE_DB", mode);

        var replicaRaw = Value("ONLINESTORE_REPLICA_DB");
        var replica = replicaRaw switch
        {
            null => Db.DefaultReplicaConnectionString,
            "none" => null,
            _ => replicaRaw
        };
        if (replica is not null)
            ValidateConnectionString(replica, "ONLINESTORE_REPLICA_DB", mode);

        var attempts = ParseInt(Value("ONLINESTORE_DB_STARTUP_ATTEMPTS"), 30, 1, 1000, "ONLINESTORE_DB_STARTUP_ATTEMPTS");
        var delay = ParseInt(Value("ONLINESTORE_DB_STARTUP_DELAY_MS"), 2000, 0, 60000, "ONLINESTORE_DB_STARTUP_DELAY_MS");

        var instanceName = Value("POD_NAME") ?? Environment.MachineName;

        var build = Value("ONLINESTORE_BUILD") ?? LocalBuild;
        if (build.Length > 64 || !build.All(symbol => char.IsLetterOrDigit(symbol) || symbol is '.' or '-' or '_'))
            throw new ConfigurationException($"ONLINESTORE_BUILD: некорректный номер сборки «{build}»");

        return new ServerSettings(listenAddress, port, mode, primary, replica, attempts, TimeSpan.FromMilliseconds(delay),
            instanceName, Value("POD_IP"), Value("NODE_NAME"), build);
    }

    public string StopReason => Mode switch
    {
        KubernetesMode => "Kubernetes завершает Pod",
        DockerMode => "docker stop",
        _ => "kill"
    };

    public IEnumerable<string> Describe()
    {
        yield return $"[CONFIG] Режим: {Mode}";
        yield return $"[CONFIG] Версия приложения: {AppInfo.Version}, сборка: {Build}";
        yield return $"[CONFIG] Экземпляр: {InstanceName}" +
                     (PodIp is null ? "" : $", IP Pod {PodIp}") +
                     (NodeName is null ? "" : $", узел {NodeName}");
        yield return $"[CONFIG] Адрес прослушивания: {ListenAddress}:{Port}";
        yield return $"[CONFIG] Primary: {Db.Mask(PrimaryConnectionString)}";
        yield return $"[CONFIG] Replica: {(ReplicaConnectionString is null ? "не настроена" : Db.Mask(ReplicaConnectionString))}";
        yield return $"[CONFIG] Ожидание БД при старте: {StartupAttempts} попыток, пауза {StartupDelay.TotalMilliseconds:F0} мс";
    }

    private static int ParseInt(string? raw, int defaultValue, int min, int max, string name)
    {
        if (raw is null)
            return defaultValue;
        if (!int.TryParse(raw, out var value) || value < min || value > max)
            throw new ConfigurationException($"{name}: некорректное значение «{raw}» (ожидается целое число {min}–{max})");
        return value;
    }

    private static void ValidateConnectionString(string connectionString, string name, string mode)
    {
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException exception)
        {
            throw new ConfigurationException($"{name}: некорректная строка подключения ({exception.Message})");
        }

        if (string.IsNullOrWhiteSpace(builder.Host))
            throw new ConfigurationException($"{name}: не указан Host");
        if (string.IsNullOrWhiteSpace(builder.Database))
            throw new ConfigurationException($"{name}: не указана Database");

        if (mode == DockerMode && IsLoopback(builder.Host))
            throw new ConfigurationException(
                $"{name}: Host={builder.Host} в режиме {DockerMode} указывает на сам контейнер сервера. " +
                "Укажите имя сервиса БД в сети Docker (например, primary)");

        if (mode == KubernetesMode && IsLoopback(builder.Host))
            throw new ConfigurationException(
                $"{name}: Host={builder.Host} в режиме {KubernetesMode} указывает на сам Pod сервера. " +
                "Укажите имя Service БД в кластере (например, riot-db-primary)");
    }

    private static bool IsLoopback(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
}
