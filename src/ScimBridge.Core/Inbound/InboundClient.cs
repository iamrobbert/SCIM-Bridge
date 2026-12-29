using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ScimBridge.Core.Model;

namespace ScimBridge.Core.Inbound;

/// <summary>Posts batches of users to Entra, one at a time, and retries what is worth retrying.</summary>
internal sealed class InboundClient(
    IHttpClientFactory httpClients,
    IInboundTokenSource tokens,
    IOptions<InboundOptions> options,
    TimeProvider clock,
    ILogger<InboundClient> logger)
{
    public const string HttpClientName = "ScimBridge.Inbound";

    internal const int MaxAttempts = 5;

    /// <summary>Entra allows 40 calls in 5 seconds, one per 125 ms.</summary>
    internal static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(150);

    /// <summary>What Microsoft advises (5 to 10 minutes) when the job's queue in Entra is full.</summary>
    internal static readonly TimeSpan QueueFullDelay = TimeSpan.FromMinutes(5);

    /// <summary>A longer Retry-After means a used-up daily quota; the next run is the better retry.</summary>
    internal static readonly TimeSpan MaxRetryAfter = TimeSpan.FromMinutes(10);

    /// <returns>True if Entra accepted the batch, false if it rejected this batch's content.</returns>
    /// <exception cref="InboundStoppedException">Sending more batches makes no sense in this run.</exception>
    public async Task<bool> SendAsync(IReadOnlyCollection<ScimUser> users, CancellationToken ct)
    {
        var body = BulkRequest.Create(users).ToJsonString(ScimJson.Options);
        for (var attempt = 1; ; attempt++)
        {
            await Task.Delay(Pace, clock, ct);
            string problem;
            TimeSpan? wait = null;
            try
            {
                using var response = await PostAsync(body, ct);
                var requestId = response.Headers.TryGetValues("request-id", out var ids) ? ids.FirstOrDefault() : null;
                if (response.IsSuccessStatusCode)
                {
                    logger.LogInformation("Entra accepted a batch of {Users} users (request id {RequestId})", users.Count, requestId);
                    return true;
                }

                var status = (int)response.StatusCode;
                var detail = Shorten(await response.Content.ReadAsStringAsync(ct));
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnprocessableEntity)
                {
                    logger.LogError("Entra rejected a batch of {Users} users with {Status} (request id {RequestId}): {Detail}",
                        users.Count, status, requestId, detail);
                    return false;
                }

                problem = $"Entra answered {status} (request id {requestId}): {detail}";
                if (status != 429 && status < 500) throw new InboundStoppedException(problem);

                wait = RetryAfter(response.Headers.RetryAfter);
                if (wait > MaxRetryAfter)
                    throw new InboundStoppedException($"{problem}. It asks to wait {wait}, so the daily quota is probably used up.");
                if (wait is null && response.StatusCode == HttpStatusCode.InternalServerError
                    && detail.Contains("bucket", StringComparison.OrdinalIgnoreCase))
                {
                    wait = QueueFullDelay;
                }
            }
            catch (HttpRequestException ex)
            {
                problem = $"Entra could not be reached: {ex.Message}";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                problem = "Entra did not answer in time";
            }

            if (attempt == MaxAttempts) throw new InboundStoppedException($"{problem}. Gave up after {MaxAttempts} attempts.");
            wait ??= TimeSpan.FromSeconds(5 * Math.Pow(2, attempt - 1));
            logger.LogWarning("{Problem}. Trying again in {Wait}", problem, wait);
            await Task.Delay(wait.Value, clock, ct);
        }
    }

    private async Task<HttpResponseMessage> PostAsync(string body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, options.Value.EndpointUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetTokenAsync(ct));
        request.Content = new StringContent(body, Encoding.UTF8, ScimSchemas.ContentType);
        using var http = httpClients.CreateClient(HttpClientName);
        return await http.SendAsync(request, ct);
    }

    private TimeSpan? RetryAfter(RetryConditionHeaderValue? header)
    {
        var wait = header?.Delta ?? (header?.Date is { } date ? date - clock.GetUtcNow() : null);
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    private static string Shorten(string s) => s.Length <= 500 ? s : s[..500] + "...";
}

/// <summary>Ends a run: every following batch would fail the same way.</summary>
internal sealed class InboundStoppedException(string message) : Exception(message);
