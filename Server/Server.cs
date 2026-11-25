using System.Net;
using System.Net.Sockets;
using OnlineStore.Shared;

namespace OnlineStore.Server;

public sealed class ServerStartupException(string message, Exception inner) : Exception(message, inner);

public sealed class Server(int port = 5000, IRequestProcessor? requestProcessor = null, Action<string>? log = null, TimeSpan? timeResponseDelay = null, string? connectionString = null, IPAddress? address = null)
{
    private readonly Action<string> log = log ?? Console.WriteLine;
    private readonly IRequestProcessor requestProcessor = requestProcessor ?? new BusinessLogic(
        connectionString ?? Db.ConnectionString, timeResponseDelay: timeResponseDelay, log: log ?? Console.WriteLine);
    private readonly IPAddress address = address ?? IPAddress.Loopback;
    private int clientCounter;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var listener = new TcpListener(address, port);
        try
        {
            listener.Start();
        }
        catch (SocketException exception)
        {
            throw new ServerStartupException(exception.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Порт {port} на адресе {address} уже занят другим процессом"
                : $"Не удалось открыть порт {port} на адресе {address}: {exception.Message}", exception);
        }

        log($"Сервер запущен: {address}:{port}");

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cancellationToken);
                var clientId = Interlocked.Increment(ref clientCounter);
                _ = Task.Run(() => new RequestHandler(requestProcessor, clientId, log).HandleAsync(client));
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            listener.Stop();
            log("Сервер остановлен: прием подключений прекращен");
        }
    }
}
