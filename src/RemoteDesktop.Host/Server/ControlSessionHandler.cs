using System.Globalization;
using System.Net;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;

namespace RemoteDesktop.Host.Server;

public sealed class ControlSessionHandler
{
    private readonly string _password;
    private readonly Func<IPEndPoint, CancellationToken, Task<bool>> _askPermission;
    private readonly AuthRateLimiter _rateLimiter;

    public ControlSessionHandler(
        Func<IPEndPoint, CancellationToken, Task<bool>> askPermission)
        : this(PasswordHelper.GeneratePassword(), askPermission, rateLimiter: null)
    {
    }

    public ControlSessionHandler(
        string password,
        Func<IPEndPoint, CancellationToken, Task<bool>> askPermission)
        : this(password, askPermission, rateLimiter: null)
    {
    }

    public ControlSessionHandler(
        string password,
        Func<IPEndPoint, CancellationToken, Task<bool>> askPermission,
        AuthRateLimiter? rateLimiter)
    {
        if (!PasswordHelper.IsValidPassword(password))
        {
            throw new ArgumentException("Mật khẩu Host phải gồm 6 ký tự hợp lệ.", nameof(password));
        }

        _password = password;
        _askPermission = askPermission ?? throw new ArgumentNullException(nameof(askPermission));
        _rateLimiter = rateLimiter ?? new AuthRateLimiter();
        SessionPassword = password;
    }

    public string SessionPassword { get; }

    public AuthRateLimiter RateLimiter => _rateLimiter;

    public Task<string?> AuthenticateAsync(
        IPEndPoint controller,
        MessageIO messageIO,
        ProtocolMessage authMessage,
        CancellationToken cancellationToken = default) =>
        AuthenticateAsync(controller, messageIO, authMessage, tryAcquireSlot: null, cancellationToken);

    internal async Task<string?> AuthenticateAsync(
        IPEndPoint controller,
        MessageIO messageIO,
        ProtocolMessage authMessage,
        Func<bool>? tryAcquireSlot,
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

        if (_rateLimiter.IsLockedOut(controller.Address, out int lockedRemainingSeconds))
        {
            await SendAuthLockedAsync(messageIO, lockedRemainingSeconds, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        if (!PasswordHelper.VerifyPassword(_password, authMessage.GetText()))
        {
            int newLockSeconds = _rateLimiter.RegisterFailure(controller.Address);
            if (newLockSeconds > 0)
            {
                await SendAuthLockedAsync(messageIO, newLockSeconds, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(MessageType.AuthFail, "Sai mật khẩu"),
                    cancellationToken).ConfigureAwait(false);
            }

            return null;
        }

        _rateLimiter.Reset(controller.Address);

        if (tryAcquireSlot is not null && !tryAcquireSlot())
        {
            await messageIO.WriteAsync(
                ProtocolMessage.Empty(MessageType.Busy),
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

    private static Task SendAuthLockedAsync(
        MessageIO messageIO,
        int remainingSeconds,
        CancellationToken cancellationToken) =>
        messageIO.WriteAsync(
            ProtocolMessage.FromText(
                MessageType.AuthLocked,
                remainingSeconds.ToString(CultureInfo.InvariantCulture)),
            cancellationToken);
}
