using System.Data;
using Npgsql;

namespace OnlineStore.Server;

public sealed class DbLock : IDisposable
{
    public const long StockKey = 9_100_001;
    public const long ReplicationKey = 9_100_002;

    private readonly NpgsqlConnection connection;
    private readonly long key;

    private DbLock(NpgsqlConnection connection, long key)
    {
        this.connection = connection;
        this.key = key;
    }

    public static DbLock Acquire(NpgsqlConnection connection, long key)
    {
        using var command = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", connection);
        command.Parameters.AddWithValue("key", key);
        command.ExecuteNonQuery();
        return new DbLock(connection, key);
    }

    public static async Task<DbLock> AcquireAsync(NpgsqlConnection connection, long key)
    {
        await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", connection);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync();
        return new DbLock(connection, key);
    }

    public void Dispose()
    {
        if (connection.State != ConnectionState.Open)
            return;
        try
        {
            using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
            command.Parameters.AddWithValue("key", key);
            command.ExecuteNonQuery();
        }
        catch (NpgsqlException)
        {
        }
    }
}
