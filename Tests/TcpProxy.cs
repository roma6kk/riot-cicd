using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace OnlineStore.Tests;

internal sealed class TcpProxy : IAsyncDisposable
{
    private readonly string targetHost;
    private readonly int targetPort;
    private readonly ConcurrentBag<TcpClient> connections = [];
    private TcpListener? listener;
    private CancellationTokenSource? cancellation;
    private Task? acceptLoop;

    public TcpProxy(string targetHost, int targetPort)
    {
        this.targetHost = targetHost;
        this.targetPort = targetPort;
        Port = TestServer.GetFreePort();
    }

    public int Port { get; }

    public void Start()
    {
        cancellation = new CancellationTokenSource();
        listener = new TcpListener(IPAddress.Loopback, Port);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start();
        acceptLoop = AcceptAsync(listener, cancellation.Token);
    }

    public async Task StopAsync()
    {
        if (cancellation is null)
            return;

        cancellation.Cancel();
        listener?.Stop();
        foreach (var connection in connections)
        {
            try
            {
                connection.Client?.LingerState = new LingerOption(true, 0);
            }
            catch (Exception exception) when (exception is ObjectDisposedException or SocketException)
            {
            }
            connection.Dispose();
        }
        connections.Clear();

        try
        {
            if (acceptLoop is not null)
                await acceptLoop;
        }
        catch (OperationCanceledException)
        {
        }
        cancellation.Dispose();
        cancellation = null;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task AcceptAsync(TcpListener tcpListener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient incoming;
            try
            {
                incoming = await tcpListener.AcceptTcpClientAsync(token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            var outgoing = new TcpClient();
            try
            {
                await outgoing.ConnectAsync(targetHost, targetPort, token);
            }
            catch
            {
                incoming.Dispose();
                outgoing.Dispose();
                continue;
            }

            connections.Add(incoming);
            connections.Add(outgoing);
            _ = PumpAsync(incoming, outgoing, token);
            _ = PumpAsync(outgoing, incoming, token);
        }
    }

    private static async Task PumpAsync(TcpClient from, TcpClient to, CancellationToken token)
    {
        try
        {
            await from.GetStream().CopyToAsync(to.GetStream(), token);
        }
        catch
        {
        }
        finally
        {
            from.Dispose();
            to.Dispose();
        }
    }
}
