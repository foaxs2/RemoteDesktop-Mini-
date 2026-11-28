using System.Net.Sockets;

namespace RemoteDesktop.Core.Transport;

/// <summary>
/// Lớp trừu tượng kênh truyền tải (Sprint 1: TCP thuần; Sprint 2: nâng cấp TLS qua SslStream).
/// </summary>
public interface ITransportFactory
{
    /// <summary>
    /// Mở kết nối từ Controller tới Host và trả về Stream sẵn sàng đọc/ghi.
    /// </summary>
    Task<Stream> ConnectAsync(
        string host,
        int port,
        bool noDelay = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bọc TcpClient đã kết nối phía Controller thành Stream truyền tải (TCP hoặc SslStream).
    /// </summary>
    Task<Stream> CreateClientStreamAsync(
        TcpClient client,
        string targetHost,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bọc TcpClient vừa chấp nhận phía Host thành Stream truyền tải (TCP hoặc SslStream).
    /// </summary>
    Task<Stream> CreateServerStreamAsync(
        TcpClient client,
        CancellationToken cancellationToken = default);
}
