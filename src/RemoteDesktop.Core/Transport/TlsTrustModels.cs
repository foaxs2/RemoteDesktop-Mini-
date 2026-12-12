namespace RemoteDesktop.Core.Transport;

/// <summary>Yêu cầu hỏi người dùng tin cậy vân tay của Host lần đầu (TOFU).</summary>
public sealed record TlsTrustPrompt(string Host, string Fingerprint);

/// <summary>Vân tay Host khác với bản ghi đã lưu — nghi ngờ MITM.</summary>
public sealed record TlsFingerprintMismatch(string Host, string StoredFingerprint, string ReceivedFingerprint);

public enum TlsTrustFailure
{
    /// <summary>Người dùng chọn Hủy (hoặc không có callback xác nhận).</summary>
    UserRejected,

    /// <summary>Vân tay khác bản ghi đã lưu.</summary>
    FingerprintMismatch,

    /// <summary>Bắt tay TLS thất bại vì lý do khác (Host không bật TLS, sai giao thức...).</summary>
    HandshakeFailed
}

/// <summary>
/// Kết nối bị ngắt ở bước bắt tay TLS, trước khi gửi bất kỳ gói ứng dụng nào (đặc biệt là <c>AUTH</c>).
/// Kế thừa <see cref="InvalidOperationException"/> để các lớp gọi hiện có hiển thị được <see cref="Exception.Message"/>.
/// </summary>
public sealed class TlsTrustException : InvalidOperationException
{
    public TlsTrustException(
        TlsTrustFailure failure,
        string message,
        string? storedFingerprint = null,
        string? receivedFingerprint = null,
        Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
        StoredFingerprint = storedFingerprint;
        ReceivedFingerprint = receivedFingerprint;
    }

    public TlsTrustFailure Failure { get; }

    public string? StoredFingerprint { get; }

    public string? ReceivedFingerprint { get; }
}
