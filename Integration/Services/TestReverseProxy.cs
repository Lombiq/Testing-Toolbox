using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Yarp.ReverseProxy.Forwarder;

namespace Lombiq.Tests.Integration.Services;

public class TestReverseProxy : IDisposable, IAsyncDisposable
{
    private const string Pattern = "/{**catch-all}";
    private bool _disposed;
    private bool _disposedAsync;
    private IHost? _webHost;
    private IProxyConnectionProvider? _proxyConnectionProvider;

    public string RootUrl { get; }

    public TestReverseProxy(string rootUrl) => RootUrl = rootUrl;

    public void AttachConnectionProvider(IProxyConnectionProvider clientConnectionProvider) =>
        _proxyConnectionProvider = clientConnectionProvider;

    public void DetachConnectionProvider() =>
        _proxyConnectionProvider = null;

    public Task StartAsync()
    {
        if (_webHost != null)
        {
            throw new InvalidOperationException("The instance has already started.");
        }

        var webHostBuilder = new HostBuilder().ConfigureWebHost(webHostBuilder => webHostBuilder
            .UseKestrel()
            .UseUrls(RootUrl)
            .ConfigureServices(services => services
                .AddHttpForwarder()
                .AddRouting())
            .Configure(builder =>
            {
                var httpForwarder = builder.ApplicationServices.GetRequiredService<IHttpForwarder>();

                builder.UseRouting()
                    .UseEndpoints(endpoints => endpoints
                        .Map(Pattern, async httpContext =>
                        {
                            using var client = new HttpMessageInvoker(
                                new TestProxyMessageHandler(_proxyConnectionProvider!.CreateClient()));
                            await httpForwarder.SendAsync(
                                httpContext,
                                _proxyConnectionProvider.BaseAddress.ToString(),
                                client);
                        }));
            }));

        _webHost = webHostBuilder.Build();

        // This object is managed directly via its public methods and it should be only explicitly shut down and
        // disposed by them.
#pragma warning disable MA0040 // Use an overload with a CancellationToken
        return _webHost.StartAsync();
#pragma warning restore MA0040 // Use an overload with a CancellationToken
    }

    public async Task StopAsync()
    {
        if (_webHost == null)
        {
            throw new InvalidOperationException("The instance has not been started.");
        }

        // This object is managed directly via its public methods, and it should be only explicitly shut down and
        // disposed by them.
#pragma warning disable MA0040 // Use an overload with a CancellationToken
        await _webHost.StopAsync();
#pragma warning restore MA0040 // Use an overload with a CancellationToken
        _webHost.Dispose();
        _webHost = null;
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            if (disposing && !_disposedAsync)
            {
                DisposeAsync()
                    .AsTask()
                    .ConfigureAwait(false)
                    .GetAwaiter()
                    .GetResult();
            }

            _disposed = true;
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed || _disposedAsync) return;

        if (_webHost != null) await StopAsync().ConfigureAwait(false);

        _disposedAsync = true;

        Dispose();
        GC.SuppressFinalize(this);
    }

    // This is required because HttpClient instance is not usable directly because of performance issues. Explained here:
    // https://github.com/microsoft/reverse-proxy/blob/92370b140092e852745e98fbc33987da57b723b2/src/ReverseProxy/Forwarder/HttpForwarder.cs#L97
    internal sealed class TestProxyMessageHandler : HttpMessageHandler
    {
        private readonly HttpClient _client;
        private bool _isDisposed;

        public TestProxyMessageHandler(HttpClient client) => _client = client;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => _client.SendAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (!_isDisposed)
            {
                _client.Dispose();
                _isDisposed = true;
            }

            base.Dispose(disposing);
        }
    }
}
