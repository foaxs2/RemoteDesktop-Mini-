using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Host.Server;

public sealed class HostServer : IAsyncDisposable
{
    public const int DefaultPort = 5000;

    private readonly TcpListener _listener;
    private readonly ITransportFactory _transportFactory;
    private readonly ControlSessionHandler _sessionHandler;
    private readonly ConcurrentDictionary<long, Task> _connections = new();
    private CancellationTokenSource? _shutdown;
    private Task? _acceptLoop;
    private long _nextConnectionId;
    private bool _started;

    public HostServer(
        ITransportFactory transportFactory,
        ControlSessionHandler sessionHandler,
        IPAddress? address = null,
        int port = DefaultPort)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        _sessionHandler = sessionHandler ?? throw new ArgumentNullException(nameof(sessionHandler));
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        address ??= IPAddress.Any;
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Host chỉ hỗ trợ địa chỉ IPv4.", nameof(address));
        }

        _listener = new TcpListener(address, port);
    }

    public event Action<string>? LogMessage;

    public event Action<Exception>? ConnectionError;

    /// <summary>
    /// US09: phiên vừa nhận <c>AUTH_OK</c>. Tham số: địa chỉ Controller và token phiên (Base64) —
    /// dùng để mở kênh phụ (<c>VideoStreamServer.SetSessionToken</c>, kênh file 5002...).
    /// </summary>
    public event Action<IPEndPoint, string>? SessionAuthenticated;

    /// <summary>US09: phiên đã xác thực vừa kết thúc (Controller ngắt, lỗi mạng hoặc Host dừng).</summary>
    public event Action<IPEndPoint>? SessionEnded;

    public Func<IPEndPoint, ProtocolMessage, CancellationToken, Task>? MessageHandler { get; set; }

    public Func<IPEndPoint, ProtocolMessage, CancellationToken, Task<ProtocolMessage?>>? MessageResponseHandler { get; set; }

    /// <summary>
    /// US12: tạo gói <c>SCREEN_INFO|rộng|cao</c> gửi ngay sau <c>AUTH_OK</c> (PROTOCOL.md §6.1).
    /// Để <c>null</c> thì không gửi (giữ hành vi cũ).
    /// </summary>
    public Func<ProtocolMessage>? ScreenInfoProvider { get; set; }

    public IPEndPoint LocalEndpoint =>
        _listener.LocalEndpoint as IPEndPoint
        ?? throw new InvalidOperationException("Host chưa mở cổng lắng nghe.");

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("HostServer đã được khởi động.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        _listener.Start();
        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _started = true;
        _acceptLoop = AcceptConnectionsAsync(_shutdown.Token);
        return Task.CompletedTask;
    }

    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                client.NoDelay = true;

                long connectionId = Interlocked.Increment(ref _nextConnectionId);
                Task connectionTask = HandleConnectionAsync(client, cancellationToken);
                _connections[connectionId] = connectionTask;
                _ = ObserveConnectionAsync(connectionId, connectionTask);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (SocketException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            IPEndPoint remoteEndpoint = (IPEndPoint)client.Client.RemoteEndPoint!;
            bool authenticated = false;

            try
            {
                using Stream stream = await _transportFactory
                    .CreateServerStreamAsync(client, cancellationToken)
                    .ConfigureAwait(false);
                using var messageIO = new MessageIO(stream, leaveOpen: true);

                ProtocolMessage? firstMessage = await messageIO
                    .ReadAsync(isAuthenticated: false, cancellationToken)
                    .ConfigureAwait(false);
                if (firstMessage is null)
                {
                    return;
                }

                string? sessionToken = await _sessionHandler
                    .AuthenticateAsync(remoteEndpoint, messageIO, firstMessage, cancellationToken)
                    .ConfigureAwait(false);
                if (sessionToken is null)
                {
                    return;
                }

                if (ScreenInfoProvider is { } screenInfo)
                {
                    await messageIO.WriteAsync(screenInfo(), cancellationToken).ConfigureAwait(false);
                }

                LogMessage?.Invoke($"Controller {remoteEndpoint.Address} đã kết nối");
                authenticated = true;
                SessionAuthenticated?.Invoke(remoteEndpoint, sessionToken);

                while (!cancellationToken.IsCancellationRequested)
                {
                    ProtocolMessage? message = await messageIO
                        .ReadAsync(isAuthenticated: true, cancellationToken)
                        .ConfigureAwait(false);

                    if (message is null || message.Type == MessageType.Disconnect)
                    {
                        return;
                    }

                    if (message.Type == MessageType.Ping)
                    {
                        await messageIO
                            .WriteAsync(new ProtocolMessage(MessageType.Pong, message.Payload), cancellationToken)
                            .ConfigureAwait(false);
                    }
                    else if (MessageResponseHandler is not null)
                    {
                        ProtocolMessage? response = await MessageResponseHandler(
                            remoteEndpoint,
                            message,
                            cancellationToken).ConfigureAwait(false);
                        if (response is not null)
                        {
                            await messageIO.WriteAsync(response, cancellationToken).ConfigureAwait(false);
                        }
                        else if (MessageHandler is not null)
                        {
                            await MessageHandler(remoteEndpoint, message, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    else if (MessageHandler is not null)
                    {
                        await MessageHandler(remoteEndpoint, message, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (IOException ex)
            {
                ConnectionError?.Invoke(ex);
            }
            catch (SocketException ex)
            {
                ConnectionError?.Invoke(ex);
            }
            catch (ProtocolException ex)
            {
                ConnectionError?.Invoke(ex);
            }
            finally
            {
                if (authenticated)
                {
                    SessionEnded?.Invoke(remoteEndpoint);
                }
            }
        }
    }

    private async Task ObserveConnectionAsync(long connectionId, Task connectionTask)
    {
        try
        {
            await connectionTask.ConfigureAwait(false);
        }
        finally
        {
            _connections.TryRemove(connectionId, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_started)
        {
            return;
        }

        _shutdown!.Cancel();
        _listener.Stop();

        if (_acceptLoop is not null)
        {
            await _acceptLoop.ConfigureAwait(false);
        }

        Task[] connections = _connections.Values.ToArray();
        if (connections.Length > 0)
        {
            await Task.WhenAll(connections).ConfigureAwait(false);
        }

        _shutdown.Dispose();
        _started = false;
    }
}
