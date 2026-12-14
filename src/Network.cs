using System.Diagnostics;
using System.Net;
using System.ServiceProcess;
using System.Text.Json;

enum Link { Verified, Unknown, Unresponsive, ServiceStopped, LoginRequired, Disconnected, Starting, Invalid }

sealed class Network(NetworkSettings settings)
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    readonly TimeSpan timeout = TimeSpan.FromSeconds(settings.ProbeTimeoutSeconds);

    public async Task<bool> Internet(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        async Task<bool> Check(string url)
        {
            try
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                return response.IsSuccessStatusCode;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return false; }
        }
        var results = await Task.WhenAll(settings.InternetChecks.Select(Check));
        token.ThrowIfCancellationRequested();
        return results.Any(ok => ok);
    }

    async Task<string?> Run(CancellationToken token, params string[] args)
    {
        var start = new ProcessStartInfo(settings.ExecutablePath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout + TimeSpan.FromSeconds(1));
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            await errors;
            if (process.ExitCode == 0 || args[0] == "status") return await output;
            return null;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    // Only trust Serve's identity on the loopback listener and for this node's own HTTPS host.
    public async Task<bool> CanAccess(HttpRequest request, bool requireServe)
    {
        var host = request.Host;
        var headers = request.Headers;
        var local = host.Host.Equals("127.0.0.1") || host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        var origin = (local ? "http://" : "https://") + host.Value;
        if (headers.TryGetValue("Origin", out var from) && !origin.Equals(from.ToString(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (headers.TryGetValue("Sec-Fetch-Site", out var site) && site != "same-origin" && site != "none")
            return false;
        if (local)
            return !requireServe && host.Port == request.HttpContext.Connection.LocalPort &&
                !headers.Keys.Any(h => h.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
                    h.StartsWith("Tailscale-", StringComparison.OrdinalIgnoreCase) ||
                    h.Equals("Forwarded", StringComparison.OrdinalIgnoreCase));

        if (!headers.TryGetValue("Tailscale-User-Login", out var login) || login.Count != 1 ||
            string.IsNullOrWhiteSpace(login[0])) return false;

        try
        {
            if (requireServe && !ServeProxy.IsTailscale(request.HttpContext.Connection)) return false;
            var json = await Run(request.HttpContext.RequestAborted, "status", "--json");
            if (string.IsNullOrWhiteSpace(json)) return false;
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var self = root.GetProperty("Self");
            var dns = self.GetProperty("DNSName").GetString()?.TrimEnd('.');
            var userId = self.GetProperty("UserID").ToString();
            if (root.GetProperty("BackendState").GetString() != "Running" || userId is "" or "0" ||
                !host.Host.Equals(dns, StringComparison.OrdinalIgnoreCase) ||
                (self.TryGetProperty("Tags", out var tags) && tags.ValueKind == JsonValueKind.Array && tags.GetArrayLength() > 0))
                return false;
            var owner = root.GetProperty("User").GetProperty(userId).GetProperty("LoginName").GetString();
            return string.Equals(owner, login[0], StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }

    public async Task<object> Candidates(int port, CancellationToken token)
    {
        var json = await Run(token, "status", "--json");
        return Discovery.Candidates(json ?? "{}", port, includeSelf: false);
    }

    public async Task<Link> Probe(CancellationToken token)
    {
        using var service = new ServiceController("Tailscale");
        if (service.Status == ServiceControllerStatus.Stopped) return Link.ServiceStopped;
        if (service.Status != ServiceControllerStatus.Running) return Link.Starting;
        var json = await Run(token, "status", "--json");
        if (string.IsNullOrEmpty(json)) return Link.Unresponsive;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("BackendState", out var backend)) return Link.Invalid;
        switch (backend.GetString())
        {
            case "NeedsLogin": case "NeedsMachineAuth": return Link.LoginRequired;
            case "Stopped": return Link.Disconnected;
            case "Starting": return Link.Starting;
            case "Running": break;
            default: return Link.Invalid;
        }
        if (!root.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object)
            return Link.Unknown;

        // Offline flags can be stale after network changes. Try online peers first.
        var addresses = new List<(bool Online, string Address)>();
        foreach (var peer in peers.EnumerateObject())
        {
            if (!peer.Value.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) continue;
            var online = peer.Value.TryGetProperty("Online", out var flag) && flag.ValueKind == JsonValueKind.True;
            var address = ips.EnumerateArray().Select(ip => ip.GetString()).FirstOrDefault(ip => IPAddress.TryParse(ip, out _));
            if (address != null) addresses.Add((online, address));
        }
        using var round = CancellationTokenSource.CreateLinkedTokenSource(token);
        round.CancelAfter(timeout + TimeSpan.FromSeconds(2));
        var verified = false;
        try
        {
            await Parallel.ForEachAsync(addresses.OrderByDescending(a => a.Online),
                new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = round.Token },
                async (peer, ct) =>
                {
                    var result = await Run(ct, "ping", "--tsmp", "--c=1", "--until-direct=false",
                        $"--timeout={settings.ProbeTimeoutSeconds}s", peer.Address);
                    if (result?.Contains("pong from", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        verified = true;
                        round.Cancel();
                    }
                });
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        return verified ? Link.Verified : Link.Unknown;
    }

    public async Task Recover(Link state, CancellationToken token)
    {
        if (state == Link.Disconnected)
        {
            if (await Run(token, "up", "--timeout=5s") == null) throw new InvalidOperationException();
        }
        else await Restart.Service("Tailscale", 2, startOnly: state == Link.ServiceStopped);
    }
}
