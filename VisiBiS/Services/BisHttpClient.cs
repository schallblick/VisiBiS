using System.Net;
using System.Net.Http.Headers;

namespace VisiBiS.Services;

/// <summary>
/// Polite, concurrency-limited HTTP client for fetching public community BiS resources.
/// </summary>
public sealed class BisHttpClient : IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient httpClient;
    private readonly TimeSpan timeout;
    private readonly SemaphoreSlim concurrencyGate = new(3, 3);
    private bool disposed;

    public BisHttpClient(string version = "1.0.0", TimeSpan? timeout = null)
    {
        this.timeout = timeout ?? DefaultTimeout;

        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
        };

        httpClient = new HttpClient(handler)
        {
            // HttpClient.Timeout would not cover the body, and it reports a timeout as a cancellation.
            // GetStringAsync enforces the limit instead.
            Timeout = Timeout.InfiniteTimeSpan,
        };

        httpClient.DefaultRequestHeaders.UserAgent.Clear();
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"VisiBiS/{version} (FFXIV Dalamud Plugin; +https://github.com/schallblick/VisiBiS)");
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html", 0.9));
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));
    }

    /// <exception cref="TimeoutException">The server took too long to respond or to send the content.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        await concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            // The body gets its own time limit so a slow but working download isn't cut off early.
            timeoutCts.CancelAfter(timeout);
            return await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"{new Uri(url).Host} did not respond within {timeout.TotalSeconds:0.#} seconds. Please try again.", ex);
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
