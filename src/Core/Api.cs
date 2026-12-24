using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Globalization;

namespace Terrakube;

public sealed record Snapshot(List<Run> Runs, Dictionary<string, string> Problems);
public sealed record Catalog(List<Project> Projects, bool Partial);
public sealed class Api : IDisposable
{
    readonly HttpClient client;
    readonly string endpoint;
    readonly string? token;
    public Api(string address, string? bearer = null, HttpMessageHandler? handler = null)
    {
        endpoint = Endpoint(address);
        token = bearer;
        client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 8 * 1024 * 1024
        };
    }
    public void Dispose() => client.Dispose();
    public static string Endpoint(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host.Length == 0 ||
            value.Any(char.IsWhiteSpace) || value.IndexOfAny(['%', '@', '?', '#', '\\']) >= 0 ||
            value.Split('/').Any(part => part is "." or ".."))
            throw new Problem("Enter an HTTPS base URL without credentials, query or fragment.");
        return uri.AbsoluteUri.TrimEnd('/');
    }
    public static string Web(string address, string web) => Endpoint(web.Length > 0 ? web : address.EndsWith("/api", StringComparison.Ordinal) ? address[..^4] : address);

    internal async Task<JsonNode> Send(string url, HttpContent? content, CancellationToken ct, bool authenticated = false)
    {
        using var req = new HttpRequestMessage(content is null ? HttpMethod.Get : HttpMethod.Post, url) { Content = content };
        req.Headers.Accept.ParseAdd("application/json");
        if (authenticated) req.Headers.Authorization = new("Bearer", token ?? throw new Problem("Sign in first."));
        using var response = await client.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
        {
            int status = (int)response.StatusCode;
            throw new Problem(status switch
            {
                401 => "Session rejected (401). Sign in again.",
                403 => "Access denied (403). Check project permissions.",
                _ => $"Terrakube returned HTTP {status}. Check the API base."
            }, status);
        }
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return bytes.Length == 0 ? new JsonObject() : JsonNode.Parse(bytes) ?? new JsonObject();
    }
    async Task<JsonNode> Query(string query, Dictionary<string, string> variables, CancellationToken ct)
    {
        var result = await Send(endpoint + "/graphql/api/v1", JsonContent.Create(new { query, variables }), ct, true);
        if (result["errors"] is JsonArray { Count: > 0 }) throw new Problem("Query rejected. Reload projects and check server compatibility.", 422);
        return result["data"] ?? throw new Problem("Missing GraphQL data.");
    }

    // Elide allows paging project and workspace, but not organization or nested jobs.
    async Task<List<JsonNode>> Pages(string org, string? project, bool drift, CancellationToken ct)
    {
        var vars = new Dictionary<string, string> { { "orgId", Json.Id(org) } };
        string field = "project", fields = "id name", declaration = "$orgId:String!", filter = "";
        if (project != null)
        {
            field = "workspace";
            declaration += ",$filter:String!,$window:String!";
            filter = ", filter:$filter";
            vars["filter"] = project == "unassigned" ? "project=isnull=true" : "project.id==\"" + Json.Id(project) + "\"";
            vars["window"] = "createdDate=ge=" + DateTimeOffset.UtcNow.AddDays(-90).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            fields += """
                 lastJobStatus lastJobDate policyComplianceStatus
                 project {edges{node{id}}}
                 job(sort:"-createdDate",filter:$window){edges{node{id status createdDate planAdd planChange planDestroy}}}
                """;
            if (drift) fields += " driftStatus driftConsecutiveFailures driftJobId driftAdd driftChange driftDestroy driftAutoPaused driftDetectionEnabled";
        }
        List<JsonNode> rows = [];
        while (true)
        {
            var args = "first:\"40\",after:\"" + rows.Count + "\",sort:\"name\"" + filter;
            var part = field + "(" + args + "){pageInfo{totalRecords} edges{node{" + fields + "}}}";
            var data = await Query("query (" + declaration + "){organization(ids:[$orgId]){edges{node{" + part + "}}}}", vars, ct);
            var node = data["organization"]!.Nodes().FirstOrDefault() ?? throw new Problem("Organization unavailable. Check access.", 403);
            var page = node[field]!;
            int previous = rows.Count;
            rows.AddRange(page.Nodes());
            if (rows.Count >= page["pageInfo"]!.Int("totalRecords")) return rows;
            if (rows.Count == previous || rows.Count > 10000) throw new Problem("Invalid pagination response.");
        }
    }

    public async Task<Catalog> Projects(CancellationToken ct)
    {
        var data = await Query("""
        {organization{edges{node{id name unassigned:workspace(first:"1",filter:"project=isnull=true"){pageInfo{totalRecords}}}}}}
        """, [], ct);
        List<Project> projects = [];
        bool partial = false;
        foreach (var org in data["organization"]!.Nodes())
        {
            if (org["unassigned"]?["pageInfo"]?.Int("totalRecords") > 0) projects.Add(new(org.Id(), org.Name(), "unassigned", "Unassigned workspaces"));
            try
            {
                foreach (var p in await Pages(org.Id(), null, false, ct)) projects.Add(new(org.Id(), org.Name(), p.Id(), p.Name()));
            }
            catch (Problem p) when (p.Code == 403) { partial = true; }
        }
        return new(projects.OrderBy(x => x.Org).ThenBy(x => x.Name).ToList(), partial);
    }

    public async Task<Snapshot> Read(IEnumerable<Project> selection, CancellationToken ct)
    {
        var snapshot = new Snapshot([], []);
        foreach (var p in selection.DistinctBy(x => x.Key))
        {
            try
            {
                List<JsonNode> pages;
                try { pages = await Pages(p.OrgId, p.Id, true, ct); }
                catch (Problem e) when (e.Code == 422) { pages = await Pages(p.OrgId, p.Id, false, ct); }
                var rows = pages.Select(w => Parse(p, w)).ToArray();
                snapshot.Runs.AddRange(rows);
            }
            catch (Problem e) when (e.Code is 403 or 422)
            {
                snapshot.Problems[p.Key] = e.Code == 403 ? "Access denied (403)" : "Unavailable";
            }
        }
        snapshot.Runs.Sort((a, b) => Nullable.Compare(b.Created, a.Created));
        return snapshot;
    }

    static Run Parse(Project p, JsonNode w)
    {
        var owner = w["project"]?.Nodes().FirstOrDefault()?.Id() ?? "unassigned";
        if (owner != p.Id) throw new Problem("Workspace outside selected project.");
        var job = w["job"]!.Nodes().FirstOrDefault();
        var status = (job?["status"] ?? w["lastJobStatus"])?.ToString();
        string display = status?.ToLowerInvariant() switch
        {
            null or "" or "neverexecuted" => "Never executed",
            "waitingapproval" => "Awaiting approval",
            "pending" or "approved" or "queue" or "queued" => "Queued",
            "nochanges" => "No changes",
            "cancelled" or "canceled" => "Cancelled",
            _ => char.ToUpperInvariant(status[0]) + status[1..]
        };
        string compliance = w["policyComplianceStatus"]?.ToString() switch
        {
            "NON_COMPLIANT" => "Non-compliant",
            "COMPLIANT" => "Compliant",
            null => "Unknown",
            var value => value
        };
        return new(p, w.Id(), w.Name(), job?.Id(), display, job?.Date("createdDate") ?? w.Date("lastJobDate"),
            job.Counts("plan"), compliance, w["driftStatus"]?.ToString() ?? (w["driftDetectionEnabled"]?.ToString() == "true" ? "never_checked" : null),
            w["driftAutoPaused"]?.GetValue<bool>() == true, w.Int("driftConsecutiveFailures"), w.Counts("drift"), w["driftJobId"]?.ToString());
    }
    public async Task<Details> Context(string job, CancellationToken ct) => Details.Parse(await Send(endpoint + "/context/v1/" + Json.Id(job), null, ct, true));
}
