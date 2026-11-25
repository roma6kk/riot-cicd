namespace OnlineStore.Server;

public static class DatabaseStartup
{
    public static async Task<IReadOnlyList<DbInstance>> WaitAsync(
        IReadOnlyList<DbInstance> instances, int attempts, TimeSpan delay, Action<string> log,
        CancellationToken cancellationToken = default)
    {
        var pending = instances.ToList();
        for (var attempt = 1; attempt <= attempts && pending.Count > 0; attempt++)
        {
            foreach (var instance in pending.ToList())
            {
                try
                {
                    Db.EnsureDatabase(instance.ConnectionString, log);
                    Db.EnsureSchema(instance.ConnectionString, log);
                    instance.Initialized = true;
                    pending.Remove(instance);
                    log($"[DB] {instance.Name} готов (попытка {attempt}/{attempts})");
                }
                catch (Exception exception)
                {
                    log($"[DB] {instance.Name} не готов (попытка {attempt}/{attempts}): {exception.Message}");
                }
            }

            if (pending.Count > 0 && attempt < attempts)
                await Task.Delay(delay, cancellationToken);
        }

        foreach (var instance in pending)
            log($"[DB] {instance.Name} недоступен после {attempts} попыток, сервер продолжит проверять его при запросах");

        return instances.Where(instance => instance.Initialized).ToList();
    }
}
