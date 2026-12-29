using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Letter;

internal static partial class Checks
{
    // Each step is consumed exactly once. Missing or extra reads, a second
    // report, or a move from any other folder all fail the test.
    sealed class ReportGraph(params (string Request, object Reply)[] steps) : HttpMessageHandler
    {
        int next;
        internal bool Finished => next == steps.Length;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Verify(request.Headers.GetValues("Prefer").Any(v => v.Contains("ImmutableId")));
            var step = steps[next++];
            string path = request.RequestUri!.PathAndQuery;
            Verify($"{request.Method} {path}" == step.Request);
            if (path.EndsWith("/move"))
            {
                var data = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                Verify(data.GetProperty("destinationId").GetString() == "junk");
            }
            return step.Reply switch
            {
                Exception e => throw e,
                HttpStatusCode status => new(status) { Content = new StringContent("") },
                string text => new(HttpStatusCode.OK) { Content = new StringContent(text) },
                _ => new(HttpStatusCode.OK) { Content = JsonContent.Create(step.Reply) }
            };
        }
    }

    static async Task CheckReportFolders()
    {
        const string read = "GET /v1.0/me/messages/m?$select=id,parentFolderId,isDraft";
        const string post = "POST /v1.0/me/messages/m/reportMessage";
        const string move = "POST /v1.0/me/mailFolders/inbox/messages/m/move";
        const string check = "GET /v1.0/me/messages/m?$select=id,parentFolderId";
        var inbox = new { id = "m", parentFolderId = "inbox", isDraft = false };
        var junk = inbox with { parentFolderId = "junk" };

        static async Task Run(string expected, params (string, object)[] steps)
        {
            var graph = new ReportGraph(steps);
            using var http = new HttpClient(graph);
            IMailbox box = new GraphMailbox(http, "test", CancellationToken.None);
            try
            {
                var result = await box.Report("m", "inbox", "junk", "junk");
                Verify(expected == "ok" && result == new Moved("m", "junk"));
            }
            catch (LetterException ex)
            {
                Verify(ex.Code == expected && !ex.Message.Contains("Refresh to check"));
            }
            Verify(graph.Finished);
        }

        await Run("ok", (read, inbox), (post, junk));
        await Run("ok", (read, inbox), (post, inbox), (read, inbox), (read, junk));
        await Run("ok", (read, inbox), (post, new { id = "m" }), (read, HttpStatusCode.NotFound), (read, junk));
        await Run("ok", (read, inbox), (post, new { parentFolderId = "junk" }), (read, junk));
        await Run("ok", (read, inbox), (post, HttpStatusCode.NoContent), (read, junk));
        await Run("ok", (read, inbox), (post, "{"), (read, junk));
        await Run("ok", (read, inbox), (post, new { id = 42 }), (read, HttpStatusCode.ServiceUnavailable), (read, junk));
        await Run("ok", (read, inbox), (post, inbox), (read, inbox), (read, inbox), (read, inbox), (read, inbox),
            (move, junk));
        // Accepted but never moved. A concurrent move can win the race with our
        // source-scoped attempt. The normal move check must not replay it.
        await Run("ok", (read, inbox), (post, inbox), (read, inbox), (read, inbox), (read, inbox), (read, inbox),
            (move, HttpStatusCode.NotFound), (check, junk));
        await Run("report", (read, inbox), (post, inbox), (read, inbox with { parentFolderId = "archive" }));
        await Run("report", (read, inbox), (post, inbox), (read, inbox with { isDraft = true }));
        await Run("report", (read, inbox), (post, inbox), (read, junk with { id = "other" }));
        await Run("report", (read, inbox), (post, inbox), (read, HttpStatusCode.Forbidden));
        await Run("report", (read, inbox), (post, inbox), (read, inbox), (read, inbox), (read, inbox), (read, inbox),
            (move, HttpStatusCode.Forbidden));
        await Run("report", (read, inbox), (post, ""), (read, HttpStatusCode.NotFound), (read, HttpStatusCode.NotFound),
            (read, HttpStatusCode.NotFound), (read, HttpStatusCode.NotFound));
        await Run("report", (read, inbox), (post, new HttpRequestException()));
        await Run("report", (read, inbox), (post, HttpStatusCode.ServiceUnavailable));
        await Run("conflict", (read, HttpStatusCode.NotFound));
        await Run("conflict", (read, new { id = "m", parentFolderId = "inbox" }));
    }
}
