using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using Terrakube;

static void Check(bool ok) { if (!ok) throw new Exception("Check failed"); }
const string origin = "https://tk.example.test";
const string url = origin + "/api";
foreach (var bad in new[] { "http://localhost", "https://user@example.test", url + "?x", url + "/../test", url + "#fragment" })
{
    try { Api.Endpoint(bad); throw new Exception("Invalid URL accepted"); } catch (Problem) { }
}
Check(Api.Web(url, "") == origin);
const string localApi = "https://terrakube-api.localhost";
var dns = Problem.Explain(new HttpRequestException(HttpRequestError.NameResolutionError), localApi);
Check(dns.Contains("terrakube-api.localhost") && dns.Contains("127.0.0.1"));
Check(!Problem.Explain(new HttpRequestException(HttpRequestError.NameResolutionError), url).Contains("127.0.0.1"));
Check(Problem.Explain(new HttpRequestException(HttpRequestError.SecureConnectionError), url).Contains("certificate"));
Check(Problem.Explain(new HttpRequestException(HttpRequestError.ConnectionError), url).Contains("port"));
Check(Problem.Explain(new Problem("Invalid URL"), localApi) == "Invalid URL");
Check(Login.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk") == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
var ct = timeout.Token;
string? challenge = null;
var login = new Mock(async req =>
{
    Check(req.Headers.Authorization == null);
    if (req.Method == HttpMethod.Get)
    {
        Check(req.RequestUri!.AbsoluteUri == origin + "/.well-known/terraform.json");
        return new Dictionary<string, object> { { "login.v1", new { client = "terraform-cli", ports = new[] { 10000, 10010 }, grant_types = new[] { "authz_code" }, authz = url + "/oauth/authorize", token = url + "/oauth/token" } } };
    }
    var form = HttpUtility.ParseQueryString(await req.Content!.ReadAsStringAsync());
    Check(req.RequestUri!.AbsoluteUri == url + "/oauth/token" && form["code"] == "ok" && Login.Challenge(form["code_verifier"]!) == challenge);
    return new { token_type = "Bearer", access_token = "sample", expires_in = 120 };
});
using var local = new HttpClient(new HttpClientHandler { UseProxy = false });
Task? callback = null;
var session = await Login.Start(url, href =>
{
    var args = HttpUtility.ParseQueryString(new Uri(href).Query);
    challenge = args["code_challenge"];
    var target = args["redirect_uri"];
    Check(target!.StartsWith("http://127.0.0.1:100"));
    callback = local.GetStringAsync(target + "?code=ok&state=" + args["state"], ct);
}, ct, login);
await callback!;
Check(session.Token == "sample" && session.Expires > DateTimeOffset.UtcNow);
Console.WriteLine("Endpoints, discovery, PKCE, loopback and exchange passed");

static object Page(params object[] items) => new { edges = items.Select(node => new { node }), pageInfo = new { totalRecords = items.Length } };
var handler = new Mock(async req =>
{
    Check(req.Headers.Authorization?.ToString() == "Bearer sample");
    if (req.Method == HttpMethod.Get)
    {
        Check(req.RequestUri!.AbsolutePath == "/api/context/v1/7");
        return new { policyEvaluation = new { status = "PASSED" }, infracostSteps = new { step = new { currency = "EUR", totalMonthlyCost = "12", diffTotalMonthlyCost = -3 } } };
    }
    var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync())!;
    var query = body["query"]!.ToString();
    Check(query.Count(c => c == '{') == query.Count(c => c == '}'));
    var vars = body["variables"]!;
    if (vars["orgId"] == null) return new { data = new { organization = Page(new { id = "org", name = "Cloud", unassigned = Page(new { }) }) } };
    if (vars["filter"] == null) return new { data = new { organization = Page(new { project = Page(new { id = "p", name = "Production" }) }) } };
    if (vars["filter"]!.ToString() == "project=isnull=true") return new { errors = new[] { "unavailable" } };
    Check(vars["filter"]!.ToString() == "project.id==\"p\"" && query.Contains("driftStatus"));
    return new
    {
        data = new
        {
            organization = Page(new
            {
                workspace = Page(new
                {
                    id = "w",
                    name = "Store",
                    project = Page(new { id = "p" }),
                    driftStatus = "drifted",
                    driftAdd = 1,
                    driftChange = 2,
                    driftDestroy = 0,
                    job = Page(new { id = 7, status = "completed", planAdd = 0, planChange = 0, planDestroy = 0 })
                })
            })
        }
    };
});
using var api = new Api(url, "sample", handler);
var catalog = await api.Projects(ct);
Check(catalog.Projects.Count == 2);
var snapshot = await api.Read(catalog.Projects, ct);
var run = snapshot.Runs.Single();
Check(snapshot.Problems.Count == 1 && run.Attention && !run.Failed && run.DriftChanges == new Changes(1, 2, 0) && run.Plan?.Create == 0);
Check(run.Link(origin) == origin + "/organizations/org/workspaces/w/runs/7");
var details = await api.Context("7", ct);
Check(details.Policy == "PASSED" && details.Cost!.Contains("EUR"));
Check(Details.Parse(new JsonObject()).Cost == null);
Console.WriteLine("Catalog, partial access, drift, run links and optional estimates passed");

class Mock(Func<HttpRequestMessage, Task<object>> reply) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(await reply(request)), Encoding.UTF8, "application/json") };
}
