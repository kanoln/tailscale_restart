using System.Diagnostics;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

record InstallState(int Port = 9445, bool Serve = true, int? Owned = null, string? User = null);
record Route(string? Url, bool Busy, bool Exclusive);
record SystemService(string Name, string Path)
{
    public override string ToString() => $"{Name}     {Path}";
}

static class Deployment
{
    public static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    public static readonly string Config = Path.Combine(Root, "config.json");
    static readonly string StatePath = Path.Combine(Root, "setup.json");
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };

    public static Settings Defaults()
    {
        using var stream = typeof(Deployment).Assembly.GetManifestResourceStream("defaults")!;
        return JsonSerializer.Deserialize<Settings>(stream, Json)! with {
            DeviceName = Environment.MachineName, AllowServeManagement = true, Targets = []
        };
    }

    public static Settings Read()
    {
        if (!File.Exists(Config)) return Defaults();
        var obj = JsonNode.Parse(File.ReadAllText(Config))!.AsObject();
        obj["logging"] ??= JsonSerializer.SerializeToNode(Defaults().Logging, Json);
        var settings = obj.Deserialize<Settings>(Json)!;
        settings.Validate();
        return settings;
    }

    public static InstallState State() => File.Exists(StatePath)
        ? JsonSerializer.Deserialize<InstallState>(File.ReadAllText(StatePath), Json)! : new();

    public static SystemService[] Services()
    {
        var result = new List<SystemService>();
        foreach (var service in ServiceController.GetServices())
        using (service)
        {
            var name = service.ServiceName;
            if (name.Equals("Reconnect", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var image = (string?)Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + name, "ImagePath", null);
                var path = Regex.Match(image ?? "", "^\\s*\"?(.+?\\.exe)(?:\"|\\s|$)", RegexOptions.IgnoreCase).Groups[1].Value;
                if (Path.IsPathFullyQualified(path) && File.Exists(path)) result.Add(new(name, path));
            }
            catch (UnauthorizedAccessException) { }
        }
        return result.OrderBy(s => s.Name).ToArray();
    }

    public static string? Cli(SystemService[] services)
    {
        var svc = services.FirstOrDefault(s => s.Name.Equals("Tailscale", StringComparison.OrdinalIgnoreCase));
        if (svc == null) return null;
        var cli = Path.Combine(Path.GetDirectoryName(svc.Path)!, "tailscale.exe");
        return File.Exists(cli) ? cli : null;
    }

    public static IEnumerable<Target> Detect(SystemService[] services, Target[] existing)
    {
        foreach (var (id, label, pattern, apps) in new[] {
            ("sunlogin", "向日葵", @"^(AweSun|Sunlogin)(Client)?_?Service$", new[] {"AweSun.exe","SunloginClient.exe"}),
            ("todesk", "ToDesk", @"^ToDesk_?Service$", new[] {"ToDesk.exe"}) })
        {
            var candidates = services.Where(s => Regex.IsMatch(s.Name, pattern, RegexOptions.IgnoreCase)).ToArray();
            if (candidates.Length == 0 || existing.Any(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                candidates.Any(s => s.Name.Equals(t.ServiceName, StringComparison.OrdinalIgnoreCase)))) continue;
            var service = candidates.Length == 1 ? candidates[0] : null;
            string? file = null;
            if (service != null)
            {
                var folder = Path.GetDirectoryName(service.Path)!;
                file = apps.Select(a => Path.Combine(folder, a))
                    .FirstOrDefault(File.Exists);
            }
            yield return new(id, label, service != null, file != null ? "both" : "service", service?.Name ?? "", file ?? "");
        }
    }

    static async Task<string> Run(string file, int seconds, params string[] args)
    {
        var start = new ProcessStartInfo(file) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Root
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var errors = p.StandardError.ReadToEndAsync();
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try { await p.WaitForExitAsync(timer.Token); }
        catch (OperationCanceledException)
        {
            if (!p.HasExited) p.Kill(true);
            throw new System.TimeoutException("操作超时，请检查服务和网络状态。");
        }
        var error = (await errors).Trim();
        var text = (await output).Trim();
        if (p.ExitCode != 0)
            throw new IOException(error.Length > 0 ? error : text.Length > 0 ? text : $"操作失败 ({p.ExitCode})");
        return text;
    }

    public static Task<string> Service(string operation) =>
        Run(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), 150,
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(Root, "Service.ps1"), operation);

    public static async Task<string> Probe(string cli)
    {
        var status = JsonNode.Parse(await Run(cli, 6, "status", "--json"))!;
        var state = status["BackendState"]?.ToString() switch {
            "Running" => "已运行", "NeedsLogin" => "请先登录", "Stopped" => "未连接",
            "NeedsMachineAuth" => "等待设备批准", _ => "未确认连接"
        };
        bool? unattended = null;
        try { unattended = JsonNode.Parse(await Run(cli, 5, "debug", "prefs"))?["ForceDaemon"]?.GetValue<bool>(); }
        catch { /* Optional field, absent in some clients. */ }
        return $"Tailscale  ·  {state}     无人值守  ·  " +
            (unattended == null ? "请在托盘菜单核实" : unattended.Value ? "已开启" : "未开启");
    }

    public static Route Inspect(string json, int port, int local)
    {
        var status = JsonNode.Parse(json)?.AsObject() ?? new JsonObject();
        string key = port.ToString();
        var tcp = status["TCP"]?[key];
        var entries = status["Web"]?.AsObject().Where(kv => kv.Key.EndsWith(":" + key)).ToArray() ?? [];
        if (tcp == null && entries.Length == 0) return new(null, false, false);
        if (tcp?["HTTPS"]?.GetValue<bool>() == true && entries.Length == 1)
        {
            var (host, site) = entries[0];
            var handlers = site?["Handlers"]?.AsObject();
            var url = "https://" + host + "/";
            if (Discovery.IsAgentUrl(url) && handlers?["/"]?["Proxy"]?.ToString() == $"http://127.0.0.1:{local}"
                && status["AllowFunnel"]?[host]?.GetValue<bool>() != true)
                return new(url, true, handlers.Count == 1 && tcp.AsObject().Count == 1);
        }
        return new(null, true, false);
    }

    public static async Task<Route> Check(string cli, int port, int local) =>
        Inspect(await Run(cli, 7, "serve", "status", "--json"), port, local);

    static async Task Release(string cli, int port, int local)
    {
        var route = await Check(cli, port, local);
        if (route.Exclusive)
            await Run(cli, 15, "serve", $"--https={port}", "off");
        else if (route.Url != null)
            throw new InvalidOperationException($"端口 {port} 已有其他规则，保留原入口，请手动核对。");
    }

    static void Store(InstallState state)
    {
        File.WriteAllText(StatePath + ".tmp", JsonSerializer.Serialize(state, Json));
        File.Move(StatePath + ".tmp", StatePath, true);
    }

    public static async Task Remove()
    {
        var owned = State().Owned;
        if (owned != null)
        {
            var cli = Cli(Services());
            try
            {
                if (cli == null) throw new IOException("找不到 Tailscale。");
                await Release(cli, owned.Value, Read().Port);
            }
            catch (Exception ex)
            {
                if (MessageBox.Show($"无法自动清理端口 {owned}，请稍后手动核对 Serve。仍然继续卸载？\n{ex.Message}",
                    "重连", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) throw;
            }
            Store(State() with { Owned = null });
        }
        await Service("Remove");
    }

    public static async Task<string?> Apply(Settings settings, InstallState plan, bool automatic, bool unattended, Action installed)
    {
        settings.Validate();
        var cli = settings.Tailscale.ExecutablePath;
        var port = plan.Port;
        if (plan.Serve)
        {
            Route? prior = null;
            try { prior = await Check(cli, port, settings.Port); }
            catch { /* The user may complete network setup later. */ }
            if (prior is { Busy:true, Url:null })
                throw new InvalidOperationException($"端口 {port} 已被占用。请更换管理端口，现有规则未修改。");
        }
        var pending = Config + ".pending";
        try
        {
            var document = JsonSerializer.SerializeToNode(settings, Json)!.AsObject();
            document["desktopUser"] = plan.User;
            File.WriteAllText(pending, document.ToJsonString(Json));
            await Service(automatic ? "Automatic" : "Manual");
        }
        finally { File.Delete(pending); }
        installed();
        Store(plan);
        if (unattended) await Run(cli, 15, "set", "--unattended=true");
        if (!plan.Serve)
        {
            if (plan.Owned is int previous) await Release(cli, previous, settings.Port);
            Store(plan with { Owned = null });
            return null;
        }
        var current = await Check(cli, port, settings.Port);
        bool created = !current.Busy;
        if (created)
        {
            var proxy = $"http://127.0.0.1:{settings.Port}";
            try { await Run(cli, 25, "serve", "--bg", $"--https={port}", proxy); }
            catch (Exception ex)
            {
                throw new IOException($"{ex.Message}\n首次启用 HTTPS 可在 PowerShell 执行以下命令并按提示授权。\ntailscale serve --bg --https={port} {proxy}");
            }
            current = await Check(cli, port, settings.Port);
        }
        if (current.Url == null) throw new IOException("未能确认管理入口，请检查端口占用和 Tailscale Serve。");
        // Keep a working old URL until its replacement has been confirmed.
        Store(plan with { Owned = created || plan.Owned == port ? port : null });
        if (plan.Owned is int old && old != port) await Release(cli, old, settings.Port);
        return current.Url;
    }
}
