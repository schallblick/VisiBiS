using System.Net;
using System.Net.Http.Headers;

namespace VisiBiS.Services;

/// <summary>
/// Polite, concurrency-limited HTTP client for fetching public community BiS resources.
/// </summary>
public sealed class BisHttpClient : IDisposable
{
    private readonly HttpClient httpClient;
    private readonly SemaphoreSlim concurrencyGate = new(3, 3);
    private bool disposed;

    public BisHttpClient(string version = "1.0.0")
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
        };

        httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15),
        };

        httpClient.DefaultRequestHeaders.UserAgent.Clear();
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"VisiBiS/{version} (FFXIV Dalamud Plugin; +https://github.com/schallblick/VisiBiS)");
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html", 0.9));
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));
    }

    public async Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        await concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            concurrencyGate.Release();
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        httpClient.Dispose();
        concurrencyGate.Dispose();
    }
}
