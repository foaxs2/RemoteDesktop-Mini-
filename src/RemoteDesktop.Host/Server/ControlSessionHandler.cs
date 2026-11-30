using System.Net;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;

namespace RemoteDesktop.Host.Server;

public sealed class ControlSessionHandler
{
    private readonly string _password;
    private readonly Func<IPEndPoint, CancellationToken, Task<bool>> _askPermission;

    public ControlSessionHandler(
        Func<IPEndPoint, CancellationToken, Task<bool>> askPermission)
        : this(PasswordHelper.GeneratePassword(), askPermission)
    {
    }

    public ControlSessionHandler(
        string password,
        Func<IPEndPoint, CancellationToken, Task<bool>> askPermission)
    {
        if (!PasswordHelper.IsValidPassword(password))
        {
            throw new ArgumentException("Mật khẩu Host phải gồm 6 ký tự hợp lệ.", nameof(password));
        }

        _password = password;
        _askPermission = askPermission ?? throw new ArgumentNullException(nameof(askPermission));
        SessionPassword = password;
    }

    public string SessionPassword { get; }

    public async Task<string?> AuthenticateAsync(
        IPEndPoint controller,
        MessageIO messageIO,
        ProtocolMessage authMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(messageIO);
        ArgumentNullException.ThrowIfNull(authMessage);

        if (authMessage.Type != MessageType.Auth)
        {
            throw new ProtocolException(
                ProtocolErrorCode.InvalidPayloadFormat,
                "Lệnh đầu tiên phải là AUTH.");
        }

        if (!PasswordHelper.VerifyPassword(_password, authMessage.GetText()))
        {
            await messageIO.WriteAsync(
                ProtocolMessage.FromText(MessageType.AuthFail, "Sai mật khẩu"),
                cancellationToken).ConfigureAwait(false);
            return null;
        }

        await messageIO.WriteAsync(
            ProtocolMessage.Empty(MessageType.AuthPending),
            cancellationToken).ConfigureAwait(false);

        bool approved = await _askPermission(controller, cancellationToken).ConfigureAwait(false);
        if (!approved)
        {
            await messageIO.WriteAsync(
                ProtocolMessage.Empty(MessageType.Rejected),
                cancellationToken).ConfigureAwait(false);
            return null;
        }

        string sessionToken = PasswordHelper.GenerateSessionToken();
        await messageIO.WriteAsync(
            ProtocolMessage.FromText(MessageType.AuthOk, sessionToken),
            cancellationToken).ConfigureAwait(false);
        return sessionToken;
    }
}
