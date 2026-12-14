using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

const string host = "127.0.0.1:17891";
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.ConfigureKestrel(server =>
{
    server.Listen(IPAddress.Loopback, 17891);
    server.Limits.MaxRequestBodySize = 8192;
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
{
    Timeout = TimeSpan.FromMinutes(3), MaxResponseContentBufferSize = 1024 * 1024
};
app.Use(async (context, next) =>
{
    var req = context.Request;
    if (req.Host.Value != host || req.Headers.Keys.Any(k => k.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)
        || k.StartsWith("Tailscale-", StringComparison.OrdinalIgnoreCase)) ||
        (req.Method == "POST" && (req.Headers.Origin != "http://" + host || req.Headers["X-Reconnect-Local"] != "1")))
    {
        context.Response.StatusCode = 403;
        return;
    }
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    await next();
});
#if PORTABLE
foreach (var path in new[] { "/", "/index.html", "/controller.js", "/controller.css", "/shared/logs.js", "/shared/logs.css" })
{
    var file = path == "/" ? "index.html" : Path.GetFileName(path);
    var mime = Path.GetExtension(file) switch { ".js" => "text/javascript", ".css" => "text/css", _ => "text/html" };
    app.MapGet(path, () => Results.Stream(typeof(Call).Assembly.GetManifestResourceStream(file)!, mime + "; charset=utf-8"));
}
if (!args.Contains("--no-open")) args = [..args, "--open"];
#else
app.UseDefaultFiles();
app.UseStaticFiles();
#endif
app.MapPost("/call", async (Call call, CancellationToken token) =>
{
    if (call.Port is < 1 or > 65535) return Results.BadRequest();
    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
    deadline.CancelAfter(TimeSpan.FromSeconds(call.Op == "restart" ? 180 : Math.Clamp(call.Timeout, 2, 30)));
    try
    {
        if (call.Op == "local")
        {
            if (!NetworkInterface.GetAllNetworkInterfaces().Any(adapter =>
                adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                !adapter.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) &&
                adapter.GetIPProperties().UnicastAddresses.Count > 0))
                return Results.Ok(new { network = false, urls = Array.Empty<string>() });
            var image = (string?)Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\Tailscale", "ImagePath", null);
            if (image == null) return Results.Ok(new { connected = false, urls = Array.Empty<string>() });
            var path = Regex.Match(image, "^\\s*\"?(.+?\\.exe)\"?", RegexOptions.IgnoreCase).Groups[1].Value;
            var cli = Path.Combine(Path.GetDirectoryName(path)!, "tailscale.exe");
            if (!Path.IsPathFullyQualified(cli) || !File.Exists(cli)) return Results.StatusCode(503);
            using var proc = Process.Start(new ProcessStartInfo(cli, "status --json")
            {
                RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8,
                UseShellExecute = false, CreateNoWindow = true
            })!;
            using var cancel = deadline.Token.Register(() => { try { if (!proc.HasExited) proc.Kill(); } catch { } });
            var status = await proc.StandardOutput.ReadToEndAsync(deadline.Token);
            await proc.WaitForExitAsync(deadline.Token);
            return Results.Ok(Discovery.Candidates(status, call.Port, true));
        }

        if (!Discovery.IsAgentUrl(call.Url)) return Results.BadRequest();
        string? route = call.Op switch
        {
            "status" => "status",
            "discovery" => $"discovery?port={call.Port}",
            "logs" => "logs?" + string.Join("&", new[] { ("date", call.Date), ("type", call.Type) }
                .Where(x => !string.IsNullOrEmpty(x.Item2)).Select(x => x.Item1 + "=" + Uri.EscapeDataString(x.Item2!))),
            "rename" => "device-name",
            "restart" when call.Confirm && Regex.IsMatch(call.Id ?? "", @"\A[a-zA-Z0-9_-]{1,48}\z") =>
                $"targets/{call.Id}/restart",
            _ => null
        };
        if (route == null) return Results.BadRequest();
        var verb = call.Op switch { "restart" => HttpMethod.Post, "rename" => HttpMethod.Put, _ => HttpMethod.Get };
        using var req = new HttpRequestMessage(verb, call.Url!.TrimEnd('/') + "/api/" + route);
        if (call.Op == "restart") req.Headers.Add("X-Reconnect-Action", "confirm");
        if (call.Op == "rename") req.Content = JsonContent.Create(new { deviceName = call.Name });
        if (!string.IsNullOrEmpty(call.Key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", call.Key);
        using var res = await http.SendAsync(req, deadline.Token);
        var body = res.Content.Headers.ContentType?.MediaType == "application/json"
            ? await res.Content.ReadAsStringAsync(deadline.Token) : "{}";
        return Results.Ok(new { status = (int)res.StatusCode, body });
    }
    catch (Exception ex) when (ex is not OutOfMemoryException) { return Results.StatusCode(503); }
});
app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine("重连 · 控制端  http://" + host + "/   按 Ctrl+C 退出");
    if (args.Contains("--open")) Process.Start(new ProcessStartInfo("http://" + host + "/") { UseShellExecute = true });
});
app.Run();
record Call(string Op, string? Url, int Port, int Timeout, string? Date, string? Type,
    string? Id, string? Name, bool Confirm, string? Key);
