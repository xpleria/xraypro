using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xpleria.Xraypro.Guide.Tests.Examples;

namespace Xpleria.Xraypro.Guide.Tests;

/// <summary>The first web program of the web page runs as it stands there.</summary>
[Collection("Current folder")]
public sealed class WebExampleTests
{
    [Fact]
    public async Task TheFirstWebProgramAnswers()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var started = new HostWatch();

        // Port 0: the system picks a free one.
        Task program = WebWithoutData.RunAsync(["--urls", "http://127.0.0.1:0"]);
        Task first = await Task.WhenAny(program, started.Host).WaitAsync(TimeSpan.FromMinutes(1), ct);
        if (first == program)
        {
            await program;
            Assert.Fail("The program ended before it listened.");
        }

        IHost host = await started.Host;
        try
        {
            string address = host.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) };

            using HttpResponseMessage weather = await client.GetAsync("/weather/radar-1", ct);
            Assert.Equal(HttpStatusCode.OK, weather.StatusCode);
            Assert.Contains("\"spokes\"", await weather.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);

            using HttpResponseMessage unknown = await client.GetAsync("/weather/nobody", ct);
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            Assert.Equal(
                "{\"message\":\"platformId: the identity of an aircraft in the world is expected.\"}",
                await unknown.Content.ReadAsStringAsync(ct));
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
            await program;
        }
    }

    // The example keeps its server to itself; the host announces itself when it has started.
    private sealed class HostWatch : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly TaskCompletionSource<IHost> _host = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<IDisposable> _subscriptions = [];

        public HostWatch() => _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));

        public Task<IHost> Host => _host.Task;

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == "Microsoft.Extensions.Hosting")
            {
                _subscriptions.Add(value.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value is { Key: "HostBuilt", Value: IHost host })
            {
                // Listening begins later, so wait for the start.
                host.Services.GetRequiredService<IHostApplicationLifetime>()
                    .ApplicationStarted.Register(() => _host.TrySetResult(host));
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void Dispose() => _subscriptions.ForEach(subscription => subscription.Dispose());
    }
}
