using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

// Exercise the bounded quota table without creating network connections.
var quotas = new RemoteLimits();
bool CreateAllowed(string source)
{
    var ctx = new DefaultHttpContext();
    ctx.Request.Path = "/rooms";
    return quotas.Admit(IPAddress.Parse(source),ctx);
}
for (int i=0; i<4096; i++)
    if (!CreateAllowed($"2001:db8:{i:x}::1")) throw new Exception("source table capacity");
if (!CreateAllowed("192.0.2.1") || !CreateAllowed("192.0.2.2") || CreateAllowed("192.0.2.3") ||
    !CreateAllowed("2001:db8:1::2") || quotas.OverflowRequests != 3) throw new Exception("shared overflow quota");
Console.WriteLine("PASS fixed size source table, bounded overflow, existing quotas retained");
using var rsa = RSA.Create(2048);
using var other = RSA.Create(2048);
var key = new RsaSecurityKey(rsa) { KeyId = "demo-key" };
var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = key.KeyId });
jwk.Use = "sig";
var mock = new Provider(JsonSerializer.Serialize(new { keys = new[] { jwk } }));
using var http = new HttpClient(mock);
string aud = new('a',64);
const string host = "monitor.example.com", email = "admin@example.com", team = "orbit-demo.cloudflareaccess.com";
var access = new AdminAccess(host, team, aud, email, http);
var registry = new RoomRegistry(8,600,null);
var panel = new AdminPanel(access, false, false, registry, () => registry.Overview());
string Issue(string who = email, string type = "app", string? audience = null, string issuer = team,
             int minutes = 5, SecurityKey? signing = null)
{
    var now = DateTime.UtcNow;
    return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor {
        Issuer = "https://" + issuer, Audience = audience ?? aud, Subject = new System.Security.Claims.ClaimsIdentity(
            [new("email", who), new("type",type)]), NotBefore = now.AddMinutes(-10), IssuedAt = now.AddMinutes(-10),
        Expires = now.AddMinutes(minutes),
        SigningCredentials = new SigningCredentials(signing ?? key, SecurityAlgorithms.RsaSha256)
    });
}
async Task Test(string label, string? token, int expected, string hostname = host, string source = "104.16.1.1",
    string path = "/admin/data", string? confirm = null, string? origin = null)
{
    var ctx = new DefaultHttpContext();
    ctx.Connection.RemoteIpAddress = IPAddress.Loopback;
    var req = ctx.Request;
    req.Host = new HostString(hostname);
    req.Path = path;
    req.Method = confirm == null ? "GET" : "POST";
    req.Headers["X-Forwarded-Proto"] = "https";
    req.Headers["X-Orbit-Source"] = source;
    req.Headers["CF-Connecting-IP"] = "192.0.2.1";
    req.Headers["Cf-Access-Authenticated-User-Email"] = email;
    req.Headers["X-Orbit-Admin"] = "1";
    if (token != null) req.Headers["Cf-Access-Jwt-Assertion"] = token;
    if (confirm != null) req.Headers["X-Orbit-Confirm"] = confirm;
    if (origin != null) req.Headers.Origin = origin;
    if (!panel.Handles(req)) throw new Exception(label);
    await panel.Handle(ctx);
    if (ctx.Response.StatusCode != expected) throw new Exception($"{label}: {ctx.Response.StatusCode}, expected {expected}");
    Console.WriteLine("PASS " + label);
}
var good = Issue();
await Test("dedicated domain page", good, 200, path:"/");
await Test("verified JWT",good,200);
await Test("room domain denied",good,404,hostname:"rooms.example.com");
await Test("direct path denied",good,404,source:"192.0.2.1");
await Test("email header alone denied",null,403);
await Test("expired",Issue(minutes:-2),403);
await Test("wrong email",Issue("guest@example.com"),403);
await Test("wrong application",Issue(audience:"other"),403);
await Test("wrong issuer",Issue(issuer:"other.cloudflareaccess.com"),403);
await Test("wrong type",Issue(type:"org"),403);
await Test("wrong signing key",Issue(signing:new RsaSecurityKey(other) { KeyId = key.KeyId }),403);
await Test("malformed", "bad.token",403);
await Test("no room API on admin host",good,404,path:"/rooms");
if (mock.Calls != 1) throw new Exception("JWKS cache");
registry.Create(null); registry.Create(null);
string id = JsonSerializer.SerializeToElement(registry.Overview())[0].GetProperty("id").GetString()!;
string path = "/admin/rooms/" + id + "/close", confirm = id + ":1:Ready";
await Test("foreign origin",good,403,path:path,confirm:confirm,origin:"https://other.example.com");
await Test("no identity on write",null,403,path:path,confirm:confirm,origin:"https://"+host);
await Test("confirmed admin close",good,204,path:path,confirm:confirm,origin:"https://"+host);
if(registry.Overview().Length!=1) throw new Exception("room isolation");
await Test("repeat close",good,404,path:path,confirm:confirm,origin:"https://"+host);
sealed class Provider(string json) : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
    {
        Calls++;
        if(req.RequestUri?.AbsoluteUri!="https://orbit-demo.cloudflareaccess.com/cdn-cgi/access/certs") throw new Exception("issuer");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){ Content=new StringContent(json) });
    }
}
