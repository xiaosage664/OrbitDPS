namespace Fleet;

public static class Endpoints
{
    public const string Version = "0.9.7";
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
