using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Terrakube;

public sealed record Project(string OrgId, string Org, string Id, string Name)
{
    public string Key => OrgId + ":" + Id;
}
public sealed record Changes(int Create, int Update, int Destroy)
{
    public override string ToString() => $"+{Create} create    ~{Update} update    −{Destroy} destroy";
}

public sealed record Run(Project Project, string WorkspaceId, string Workspace, string? Id, string Status,
    DateTimeOffset? Created, Changes? Plan = null, string Compliance = "Unknown", string? Drift = null,
    bool Paused = false, int? Failures = null, Changes? DriftChanges = null, string? DriftJob = null)
{
    public bool Active => Status is "Running" or "Queued";
    public bool Waiting => Status == "Awaiting approval";
    public bool Failed => Status == "Failed";
    public bool DriftAlert => Paused || Drift == "drifted";
    public bool PolicyAlert => Compliance == "Non-compliant";
    public bool Attention => Failed || Waiting || DriftAlert || PolicyAlert;
    public string Alert => Paused ? "Paused" : DriftAlert ? "Drifted" : PolicyAlert ? "Policy" : Status;
    public int Priority => Failed ? 0 : Waiting ? 1 : Attention ? 2 : Active ? 3 : 4;
    public string Age => Created is not { } time ? "" : (DateTimeOffset.UtcNow - time) switch
    {
        { TotalDays: >= 1 } d => $"{(int)d.TotalDays}d ago",
        { TotalHours: >= 1 } d => $"{(int)d.TotalHours}h ago",
        { TotalMinutes: >= 1 } d => $"{(int)d.TotalMinutes}m ago",
        _ => "Just now"
    };
    public string Link(string web) => Id is null ? throw new InvalidOperationException() :
        $"{Api.Endpoint(web)}/organizations/{Json.Id(Project.OrgId)}/workspaces/{Json.Id(WorkspaceId)}/runs/{Json.Id(Id)}";
}

public sealed record Details(string Policy, string? Cost = null, int? Unpriced = null)
{
    public static Details Parse(JsonNode data)
    {
        static JsonNode? Latest(JsonNode? value)
        {
            if (value is JsonObject obj && (obj.ContainsKey("status") || obj.ContainsKey("totalMonthlyCost") || obj.ContainsKey("diffTotalMonthlyCost"))) return obj;
            return value?.Children().OfType<JsonObject>().OrderByDescending(x => x.Date("timeGenerated")).FirstOrDefault();
        }
        var policy = data["policyEvaluation"]?["status"]?.ToString() ?? "No result";
        var cost = Latest(data["infracostSteps"]) ?? Latest(data["infracost"]) ??
            data.AsObject().Where(x => x.Key.StartsWith("infracost/", StringComparison.Ordinal)).Select(x => x.Value)
                .OfType<JsonObject>().OrderByDescending(x => x.Date("timeGenerated")).FirstOrDefault();
        if (cost is null) return new(policy);
        if (cost["status"]?.ToString() == "ERROR") return new(policy, "Estimation failed");
        decimal? Number(string key) => decimal.TryParse(cost[key]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
        var before = Number("pastTotalMonthlyCost");
        var after = Number("totalMonthlyCost");
        var delta = Number("diffTotalMonthlyCost");
        if (before is null && after is null && delta is null) return new(policy);
        string Money(decimal? n) => n?.ToString("N2", CultureInfo.CurrentCulture) ?? "—";
        var estimate = $"{cost["currency"] ?? "USD"}  {Money(before)} → {Money(after)} / mo";
        if (delta != null) estimate += $"   ({(delta > 0 ? "+" : "")}{Money(delta)})";
        return new(policy, estimate, cost["summary"]?.Int("totalNoPriceResources"));
    }
}

internal static class Json
{
    public static string Id(string? value) => value != null && Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{1,96}\z") ? value : throw new Problem("Invalid server identifier.");
    public static string Id(this JsonNode node) => Id(node["id"]?.ToString());
    public static string Name(this JsonNode node) => new((node["name"]?.ToString() ?? "Unnamed").Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).Take(150).ToArray());
    public static int? Int(this JsonNode node, string key) => int.TryParse(node[key]?.ToString(), out var n) && n >= 0 ? n : null;
    public static DateTimeOffset? Date(this JsonNode node, string key) => DateTimeOffset.TryParse(node[key]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    public static IEnumerable<JsonNode?> Children(this JsonNode node) => node switch
    {
        JsonObject obj => obj.Select(e => e.Value),
        JsonArray arr => arr,
        _ => []
    };
    public static IEnumerable<JsonNode> Nodes(this JsonNode node) => node["edges"]!.AsArray().Select(x => x!["node"]!);
    public static Changes? Counts(this JsonNode? node, string prefix) => node?.Int(prefix + "Add") is int a && node.Int(prefix + "Change") is int c && node.Int(prefix + "Destroy") is int d ? new(a, c, d) : null;
}

public class Problem(string message, int code = 0) : Exception(message)
{
    public int Code { get; } = code;
    public static string Explain(Exception e, string? endpoint = null)
    {
        if (e is HttpRequestException http && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            var host = uri.Host;
            return http.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => $"Windows couldn’t find {host}. " +
                    (host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
                        ? "Check that the local name resolves to 127.0.0.1 in Windows."
                        : "Check the hostname, DNS and VPN connection."),
                HttpRequestError.SecureConnectionError => $"HTTPS failed for {host}. Check the certificate name, expiry and trust in Windows.",
                _ => $"Cannot reach {uri.Authority}. Check the server, port and network connection."
            };
        }
        return e switch
        {
            Problem p => p.Message,
            OperationCanceledException => "Request cancelled or timed out.",
            HttpRequestException => "Cannot reach Terrakube. Check your HTTPS address, network and certificate trust.",
            _ => "Unexpected response or local error. Check settings and retry."
        };
    }
}
