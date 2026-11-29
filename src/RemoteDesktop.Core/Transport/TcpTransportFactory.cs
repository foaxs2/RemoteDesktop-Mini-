using System.Net.Sockets;

namespace RemoteDesktop.Core.Transport;

public sealed class TcpTransportFactory : ITransportFactory
{
    public async Task<Stream> ConnectAsync(
        string host,
        int port,
        bool noDelay = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        var client = new TcpClient(AddressFamily.InterNetwork)
        {
            NoDelay = noDelay
        };

        bool streamCreated = false;
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            Stream stream = client.GetStream();
            streamCreated = true;
            return stream;
        }
        finally
        {
            if (!streamCreated)
            {
                client.Dispose();
            }
        }
    }

    public Task<Stream> CreateClientStreamAsync(
        TcpClient client,
        string targetHost,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetHost);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<Stream>(client.GetStream());
    }

    public Task<Stream> CreateServerStreamAsync(
        TcpClient client,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<Stream>(client.GetStream());
    }
}
