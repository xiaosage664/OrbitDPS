namespace Fleet;

public static class Endpoints
{
    public static readonly string Version = typeof(Endpoints).Assembly.GetName().Version!.ToString(3);
    // The original desktop client only accepts this product string on /healthz.
    public const string LegacyHealthVersion = "1.0.0";
    public const int WireVersion = 2;
    public const int MinimumWireVersion = 2;
    public static Uri Public(string domain)
    {
        domain = domain.Trim().ToLowerInvariant();
        if (domain.Length > 253 || !domain.Contains('.') || Uri.CheckHostName(domain) != UriHostNameType.Dns ||
            domain.Split('.').Any(s => s.Length is < 1 or > 63 || s[0] == '-' || s[^1] == '-' ||
                s.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw new FormatException("请填写服务器域名，不含协议、端口或路径。");
        return new Uri("https://" + domain + "/");
    }
    public static string FleetUrl(Uri endpoint) =>
        (endpoint.Scheme == "https" ? "wss://" : "ws://") + endpoint.Authority + "/fleet#";
}
