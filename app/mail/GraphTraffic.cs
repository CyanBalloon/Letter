using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Letter;

// Outlook's four concurrent requests are shared by every operation against
// one mailbox. A JSON batch can use four by itself. Reserve its capacity
// atomically so a pending batch never blocks a reader that still fits.
internal sealed class GraphTraffic
{
    readonly object gate = new();
    TaskCompletionSource? available;
    int active;
    long resumeAt;

    internal void Throttle(RetryConditionHeaderValue? retry, int attempt)
    {
        var wait = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow)
            ?? TimeSpan.FromSeconds(1 << Math.Min(attempt, 5));
        long until = Environment.TickCount64 + Math.Max(0, (long)Math.Ceiling(wait.TotalMilliseconds));
        lock (gate) resumeAt = Math.Max(resumeAt, until);
    }

    sealed class Reservation(GraphTraffic owner, int count) : IDisposable
    {
        public void Dispose()
        {
            lock (owner.gate)
            {
                owner.active -= count;
                owner.available?.TrySetResult();
                owner.available = null;
            }
        }
    }

    internal async ValueTask<IDisposable> Reserve(int count, CancellationToken ct)
    {
        if (count is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(count));
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Task? capacity = null;
            long delay;
            lock (gate)
            {
                delay = resumeAt - Environment.TickCount64;
                if (delay <= 0)
                {
                    if (active + count <= 4)
                    {
                        active += count;
                        return new Reservation(this, count);
                    }
                    capacity = (available ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                }
            }
            // Preserve a long service cooldown without tying up a UI operation
            // until its cancellation deadline. Never send early.
            if (delay > 30_000)
                throw new GraphError(429, "", $"Outlook limited requests. Try again in {(delay + 999) / 1000} seconds.");
            if (capacity != null) await capacity.WaitAsync(ct);
            else await Task.Delay((int)delay, ct);
        }
    }

    internal async Task<HttpResponseMessage> Send(HttpClient http, HttpRequestMessage request,
        CancellationToken ct, int attempt = 0, int concurrency = 1)
    {
        using var lease = await Reserve(concurrency, ct);
        var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            Throttle(response.Headers.RetryAfter, attempt);
        return response;
    }
}

internal sealed partial class GraphMailbox
{
    private sealed record Lookup(string Id, string Url,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, string>? Headers = null)
    {
        public string Method => "GET";
    }

    // Graph can return HTTP 200 with a mixture of successful and throttled
    // lookups. Keep the successes and resubmit only the rejected GETs.
    private async Task<List<JsonNode>> ReadBatch(Lookup[] requests)
    {
        var result = new List<JsonNode>();
        for (int attempt = 0; requests.Length > 0; attempt++)
        {
            var data = await JsonRequest(HttpMethod.Post, "$batch", new { requests }, requests.Length);
            var retry = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in Rows(data, "responses"))
            {
                string id = Str(row, "id");
                if (!requests.Any(request => request.Id == id)) continue;
                if (Number(row, "status") == 429)
                {
                    string? header = (row["headers"] as JsonObject)?.FirstOrDefault(
                        pair => pair.Key.Equals("Retry-After", StringComparison.OrdinalIgnoreCase)).Value?.ToString();
                    RetryConditionHeaderValue.TryParse(header, out var wait);
                    traffic.Throttle(wait, attempt);
                    if (attempt < 2) { retry.Add(id); continue; }
                }
                result.Add(row);
            }
            requests = requests.Where(r => retry.Contains(r.Id)).ToArray();
        }
        return result;
    }
}
