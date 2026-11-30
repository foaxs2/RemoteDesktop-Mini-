using System.Net;
using System.Net.Sockets;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.Tests;

public class AuthTests
{
    private const string ValidPassword = "A7K9Q2";

    [Fact]
    public void PasswordHelper_GeneratesSixCharactersFromAllowedAlphabet()
    {
        string password = PasswordHelper.GeneratePassword();
        string nextPassword = PasswordHelper.GeneratePassword();

        Assert.Equal(PasswordHelper.PasswordLength, password.Length);
        Assert.True(PasswordHelper.IsValidPassword(password));
        Assert.NotEqual(password, nextPassword);
        Assert.DoesNotContain('O', password);
        Assert.DoesNotContain('I', password);
        Assert.DoesNotContain('0', password);
        Assert.DoesNotContain('1', password);
    }

    [Theory]
    [InlineData("A7K9Q2", true)]
    [InlineData("123456", false)]
    [InlineData("A7K0Q2", false)]
    [InlineData("A7KIQ2", false)]
    [InlineData("A7K9Q", false)]
    [InlineData("A7K9Q22", false)]
    public void PasswordHelper_ValidatesPasswordFormat(string password, bool expected) =>
        Assert.Equal(expected, PasswordHelper.IsValidPassword(password));

    [Fact]
    public void PasswordHelper_VerifiesUsingFixedTimeComparisonSemantics()
    {
        Assert.True(PasswordHelper.VerifyPassword(ValidPassword, ValidPassword));
        Assert.False(PasswordHelper.VerifyPassword(ValidPassword, "A7K9Q3"));
        Assert.False(PasswordHelper.VerifyPassword(ValidPassword, "123456"));
        Assert.False(PasswordHelper.VerifyPassword(ValidPassword, "A7K0Q2"));
    }

    [Fact]
    public async Task ValidPassword_WaitsForPermissionBeforeReturningSessionToken()
    {
        var permissionRequested = new TaskCompletionSource<IPEndPoint>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var acceptedCommand = new TaskCompletionSource<ProtocolMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = CreateHost(
            (endpoint, cancellationToken) =>
            {
                permissionRequested.TrySetResult(endpoint);
                return approval.Task.WaitAsync(cancellationToken);
            });
        host.MessageHandler = (_, message, _) =>
        {
            acceptedCommand.TrySetResult(message);
            return Task.CompletedTask;
        };
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        var pendingSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        controller.StatusChanged += (_, args) =>
        {
            if (args.Status == ControllerConnectionStatus.WaitingForPermission)
            {
                pendingSeen.TrySetResult(true);
            }
        };

        await controller.ConnectAsync($"127.0.0.1:{host.LocalEndpoint.Port}");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.SendAsync(ProtocolMessage.Empty(MessageType.MouseMove)));

        Task<string> authentication = controller.AuthenticateAsync(ValidPassword);
        IPEndPoint requester = await permissionRequested.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await pendingSeen.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(IPAddress.Loopback, requester.Address);
        Assert.False(authentication.IsCompleted);
        Assert.Equal(ControllerConnectionStatus.WaitingForPermission, controller.Status);

        approval.TrySetResult(true);
        string token = await authentication.WaitAsync(TimeSpan.FromSeconds(2));
        byte[] tokenBytes = Convert.FromBase64String(token);

        Assert.Equal(PasswordHelper.SessionTokenLength, tokenBytes.Length);
        Assert.Equal(token, controller.SessionToken);
        Assert.Equal(ControllerConnectionStatus.Connected, controller.Status);

        await controller.SendAsync(ProtocolMessage.Empty(MessageType.MouseMove));
        ProtocolMessage command = await acceptedCommand.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(MessageType.MouseMove, command.Type);
    }

    [Fact]
    public async Task InvalidPasswordReturnsAuthFailAndNeverRequestsPermission()
    {
        int permissionCalls = 0;
        await using var host = CreateHost((_, _) =>
        {
            Interlocked.Increment(ref permissionCalls);
            return Task.FromResult(true);
        });
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        await controller.ConnectAsync($"127.0.0.1:{host.LocalEndpoint.Port}");

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.AuthenticateAsync("123456"));

        Assert.Equal("Sai mật khẩu", exception.Message);
        Assert.Equal(0, Volatile.Read(ref permissionCalls));
        Assert.Equal(ControllerConnectionStatus.Disconnected, controller.Status);
        Assert.Null(controller.SessionToken);
    }

    [Fact]
    public async Task HostRejectsBusinessCommandBeforeAuthentication()
    {
        int businessMessages = 0;
        await using var host = CreateHost((_, _) => Task.FromResult(true));
        host.MessageHandler = (_, _, _) =>
        {
            Interlocked.Increment(ref businessMessages);
            return Task.CompletedTask;
        };
        await host.StartAsync();

        using Stream stream = await new TcpTransportFactory().ConnectAsync(
            IPAddress.Loopback.ToString(),
            host.LocalEndpoint.Port,
            noDelay: true);
        using var messageIO = new MessageIO(stream, leaveOpen: false);
        await messageIO.WriteAsync(ProtocolMessage.Empty(MessageType.MouseMove));

        ProtocolMessage? response = await messageIO.ReadAsync(isAuthenticated: false)
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Null(response);
        Assert.Equal(0, Volatile.Read(ref businessMessages));
    }

    [Fact]
    public async Task HostReturnsRejectedWhenPermissionIsDenied()
    {
        await using var host = CreateHost((_, _) => Task.FromResult(false));
        await host.StartAsync();

        var factory = new TcpTransportFactory();
        using Stream stream = await factory.ConnectAsync(
            IPAddress.Loopback.ToString(),
            host.LocalEndpoint.Port,
            noDelay: true);
        using var messageIO = new MessageIO(stream, leaveOpen: false);
        await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.Auth, ValidPassword));

        ProtocolMessage? pending = await messageIO.ReadAsync(isAuthenticated: false)
            .WaitAsync(TimeSpan.FromSeconds(2));
        ProtocolMessage? rejected = await messageIO.ReadAsync(isAuthenticated: false)
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.NotNull(pending);
        Assert.Equal(MessageType.AuthPending, pending.Type);
        Assert.NotNull(rejected);
        Assert.Equal(MessageType.Rejected, rejected.Type);
    }

    [Fact]
    public void ControlSessionHandler_RejectsInvalidHostPasswordAtConstruction()
    {
        Assert.Throws<ArgumentException>(
            () => new ControlSessionHandler("123456", (_, _) => Task.FromResult(true)));
    }

    [Fact]
    public void ControlSessionHandler_GeneratesNewPasswordForEachHostSession()
    {
        var permission = new Func<IPEndPoint, CancellationToken, Task<bool>>(
            (_, _) => Task.FromResult(true));
        var firstSession = new ControlSessionHandler(permission);
        var secondSession = new ControlSessionHandler(permission);

        Assert.True(PasswordHelper.IsValidPassword(firstSession.SessionPassword));
        Assert.True(PasswordHelper.IsValidPassword(secondSession.SessionPassword));
        Assert.NotEqual(firstSession.SessionPassword, secondSession.SessionPassword);
    }

    private static HostServer CreateHost(
        Func<IPEndPoint, CancellationToken, Task<bool>> askPermission) =>
        new(
            new TcpTransportFactory(),
            new ControlSessionHandler(ValidPassword, askPermission),
            IPAddress.Loopback,
            port: 0);
}
