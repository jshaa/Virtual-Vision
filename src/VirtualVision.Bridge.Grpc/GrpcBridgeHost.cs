using System.Net;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;

namespace VirtualVision.Bridge.Grpc;

/// <summary>Serves the public gRPC API for one simulation session.</summary>
public sealed class GrpcBridgeHost : IAsyncDisposable
{
    private const int MaxMessageBytes = 256 * 1024 * 1024;

    private readonly WebApplication _app;

    private GrpcBridgeHost(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    /// <summary>The port in use.</summary>
    public int Port { get; }

    /// <summary>The address clients connect to.</summary>
    public string Address => $"http://127.0.0.1:{Port}";

    /// <summary>Starts serving on loopback. The session's engine must be running for calls to complete.</summary>
    /// <param name="session">The session to expose.</param>
    /// <param name="port">The port. Zero picks a free one.</param>
    /// <param name="cancellationToken">Cancels startup.</param>
    /// <returns>The running host.</returns>
    public static async Task<GrpcBridgeHost> StartAsync(SimulationSession session, int port, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();

        // Loopback only: this API has no authentication, so it must not be reachable from the plant network.
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port, listen => listen.Protocols = HttpProtocols.Http2));
        builder.Services.AddGrpc(options =>
        {
            options.MaxReceiveMessageSize = MaxMessageBytes;
            options.MaxSendMessageSize = MaxMessageBytes;
            options.Interceptors.Add<ErrorInterceptor>();
        });
        builder.Services.AddSingleton(new BridgeContext(session));

        var app = builder.Build();
        app.MapGrpcService<SimulationService>();
        app.MapGrpcService<PlcService>();
        app.MapGrpcService<CameraService>();
        app.MapGrpcService<MotionService>();
        app.MapGrpcService<IoService>();
        app.MapGrpcService<MessagesService>();
        app.MapGrpcService<ReportService>();
        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        return new GrpcBridgeHost(app, new Uri(addresses.First()).Port);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await _app.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Long-lived streams were cut off, which is what stopping means here.
        }

        await _app.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Shared state of the gRPC services.</summary>
/// <param name="Session">The exposed session.</param>
internal sealed record BridgeContext(SimulationSession Session)
{
    public ExternalCycleTracker Cycles { get; } = new(Session.Engine);
}

/// <summary>Maps domain exceptions to gRPC status codes, so clients in any language get a meaningful error.</summary>
internal sealed class ErrorInterceptor : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            return await continuation(request, context).ConfigureAwait(false);
        }
        catch (Exception ex) when (Translate(ex) is { } rpc)
        {
            throw rpc;
        }
    }

    public override async Task ServerStreamingServerHandler<TRequest, TResponse>(TRequest request, IServerStreamWriter<TResponse> responseStream, ServerCallContext context, ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            await continuation(request, responseStream, context).ConfigureAwait(false);
        }
        catch (Exception ex) when (Translate(ex) is { } rpc)
        {
            throw rpc;
        }
    }

    private static RpcException? Translate(Exception ex) => ex switch
    {
        RpcException or OperationCanceledException => null,
        KeyNotFoundException => new RpcException(new Status(StatusCode.NotFound, ex.Message)),
        ArgumentException or FormatException => new RpcException(new Status(StatusCode.InvalidArgument, ex.Message)),
        InvalidOperationException => new RpcException(new Status(StatusCode.FailedPrecondition, ex.Message)),
        _ => new RpcException(new Status(StatusCode.Internal, ex.Message)),
    };
}
