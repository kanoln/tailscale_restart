using System.Net;
using System.Security.Cryptography;
using System.Text;

var demo = args is ["--demo"];
var monitor = args is ["--monitor"];
var foreground = args is ["--foreground"];
var foregroundTask = args is ["--foreground-desktop" or "--foreground-stop", _];
var root = AppContext.BaseDirectory;
var source = File.Exists("src/Reconnect.csproj") ? Path.GetFullPath("src") : Directory.GetCurrentDirectory();
var configPath = demo || monitor || foreground || foregroundTask || args is ["--check-foreground"]
    ? Path.GetFullPath(Path.Combine(source, "..", demo ? "config.example.json" : "config.json"))
    : Path.Combine(root, "config.json");
var config = Settings.Load(configPath);
if (args is ["--check" or "--check-foreground"]) return 0;
if (args is ["--desktop" or "--desktop-stop" or "--foreground-desktop" or "--foreground-stop", var id])
{
    try
    {
        var target = config.Targets.Single(t => t.Mode is "process" or "both" && t.Id == id);
        bool stopOnly = args[0].EndsWith("-stop", StringComparison.Ordinal);
        if (stopOnly && target.Mode != "both") return 1;
        await Restart.Desktop(target, stopOnly);
        return 0;
    }
    catch { return 1; }
}

if (demo)
{
    config = config with
    {
        Targets = [new("sunlogin", "向日葵", true, "service", "", ""),
                   new("todesk", "ToDesk", true, "service", "", "")]
    };
}
if (foreground && config.Targets.Any(t => t.Mode != "service") &&
    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RECONNECT_TASK_PREFIX")))
    throw new InvalidDataException("请使用 Start.cmd 准备桌面任务。");
var key = demo || monitor || foreground ? null : File.ReadAllText(Path.Combine(root, "access.key")).Trim();
if (key is { Length: < 32 }) throw new InvalidDataException("缺少本机访问密钥");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ContentRootPath = demo || monitor ? source : root,
    Args = []
});
builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, config.Port));
if (foreground) builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddWindowsService(options => options.ServiceName = "Reconnect");
var ops = new Operations(config, demo) { MonitorOnly = monitor, ShowConsole = foreground };
if (!demo)
{
    builder.Services.AddSingleton(config);
    builder.Services.AddSingleton(ops);
    builder.Services.AddSingleton(new Network(config.Tailscale));
    builder.Services.AddHostedService<Watchdog>();
}
var app = builder.Build();
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.CacheControl = "no-store";
    headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");
api.AddEndpointFilter(async (context, next) =>
{
    var request = context.HttpContext.Request;
    if (monitor || foreground)
    {
        var network = context.HttpContext.RequestServices.GetRequiredService<Network>();
        if (!await network.CanAccess(request, requireServe: foreground))
            return Results.Json(new { message = foreground
                ? "前台管理请用被控机同一 Tailscale 账号打开窗口中的 HTTPS 地址。"
                : "请从本机打开，或使用与被控机相同的 Tailscale 账号访问 Serve 地址。" }, statusCode: 403);
    }
    else if (key != null)
    {
        var auth = request.Headers.Authorization.ToString();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth), Encoding.UTF8.GetBytes("Bearer " + key))
            && !(config.AllowServeManagement && await request.HttpContext.RequestServices.GetRequiredService<Network>()
                .CanAccess(request, requireServe: true)))
            return Results.Unauthorized();
    }
    return await next(context);
});

var demoStarted = false;
string ReadState(Func<bool> check)
{
    try { return check() ? "running" : "stopped"; }
    catch { return "unknown"; }
}
using var hostProcess = System.Diagnostics.Process.GetCurrentProcess();
int? session = foreground || monitor ? hostProcess.SessionId : null;
object TargetState(Target target)
{
    var serviceState = target.Mode == "process" ? null : demo
        ? (target.Id == "sunlogin" || demoStarted ? "running" : "stopped")
        : ReadState(() => Restart.ServiceRunning(target));
    var desktopState = target.Mode == "service" ? null : ReadState(() => Restart.DesktopRunning(target, session));
    var state = serviceState ?? desktopState;
    if (target.Mode == "both" && serviceState != desktopState) state = "partial";
    return new { target.Id, target.Name, target.Mode, state, serviceState, desktopState };
}
var started = DateTimeOffset.Now;
api.MapGet("/status", (HttpRequest request) => new
{
    agent = "reconnect-v1", started, observedAt = DateTimeOffset.Now, system = Environment.OSVersion.VersionString,
    ops.InternetState, ops.LastCheck, ops.LastRecovery, ops.Recoveries,
    autoRecovery = !demo && !monitor && config.AutoRecovery,
    nextCheck = !demo && !monitor && config.AutoRecovery && config.Tailscale.ScheduledCheck.Enabled
        ? (DateTime?)config.Tailscale.ScheduledCheck.Next(DateTime.Now) : null,
    pairable = !demo && !monitor && Discovery.IsAgentUrl("https://" + request.Host.Value),
    keyless = key == null || !request.Headers.ContainsKey("Authorization"),
    demo, monitor, foreground, deviceName = ops.DeviceName, config.Devices, health = ops.Health,
    refreshSeconds = config.Tailscale.CheckIntervalSeconds,
    targets = config.Targets.Select(TargetState)
});

api.MapGet("/logs", (string? date, string? type) =>
{
    DateOnly? day = null;
    if (date != null)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var parsed))
            return Results.BadRequest(new { message = "日期格式无效" });
        day = parsed;
    }
    try { return Results.Ok(new { entries = ops.Events.Read(day, type), fetched = DateTimeOffset.Now }); }
    catch (ArgumentException)
    { return Results.BadRequest(new { message = "请检查日志类型或日期是否在保留期内" }); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    { return Results.Json(new { message = "日志暂时无法读取" }, statusCode: 503); }
});

api.MapGet("/discovery", async (int? port, HttpRequest request) =>
{
    if (demo || monitor) return Results.Ok(new { urls = Array.Empty<string>() });
    if (port is < 1 or > 65535) return Results.BadRequest();
    try
    {
        var network = request.HttpContext.RequestServices.GetRequiredService<Network>();
        return Results.Ok(await network.Candidates(port ?? 9445, request.HttpContext.RequestAborted));
    }
    catch (Exception ex) when (ex is not OperationCanceledException) { return Results.StatusCode(503); }
});

api.MapGet("/pair", (HttpRequest request) =>
{
    var url = "https://" + request.Host.Value;
    if (demo || monitor || !Discovery.IsAgentUrl(url)) return Results.BadRequest();
    var png = QRCoder.PngByteQRCodeHelper.GetQRCode(url, QRCoder.QRCodeGenerator.ECCLevel.Q, 8);
    return Results.Ok(new { image = Convert.ToBase64String(png), url });
});

api.MapPut("/device-name", async (RenameDevice value) =>
{
    var name = value.DeviceName?.Trim();
    if (string.IsNullOrEmpty(name) || name.Length > 64 || name.Any(char.IsControl))
        return Results.BadRequest(new { message = "请输入 1 到 64 个字符的单行名称" });
    if (!await ops.Gate.WaitAsync(0)) return Results.Conflict(new { message = "正在执行其他操作，请稍后重试" });
    try
    {
        if (!demo) Settings.SaveName(configPath, name);
        ops.DeviceName = name;
        ops.Log("已修改设备名称", "操作");
        ops.MarkManaged();
        return Results.Ok(new { deviceName = name });
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
    {
        ops.Log("保存名称失败 " + ex.GetType().Name);
        return Results.Json(new { message = "保存失败，请检查本机配置文件和写入权限" }, statusCode: 500);
    }
    finally { ops.Gate.Release(); }
});

api.MapPost("/targets/{targetId}/restart", async (string targetId, HttpRequest request) =>
{
    if (monitor) return Results.Json(new { message = "监控测试期间已关闭重启" }, statusCode: 403);
    var target = config.Targets.SingleOrDefault(t => t.Id == targetId);
    if (target == null) return Results.NotFound();
    if (request.Headers["X-Reconnect-Action"] != "confirm") return Results.BadRequest();
    if (!await ops.Gate.WaitAsync(0)) return Results.Conflict(new { message = "正在执行其他操作，请稍后重试" });
    try
    {
        ops.Log("开始操作 " + target.Id, "操作");
        if (demo)
        {
            await Task.Delay(700);
            if (target.Id == "todesk") demoStarted = true;
        }
        else
        {
            if (target.Mode == "both" && ReadState(() => Restart.DesktopRunning(target, session)) == "running")
            {
                try { await Task.Run(() => Restart.DesktopTask(target, foreground, stopOnly: true)); }
                catch (Exception ex) { ops.Log($"桌面端未能关闭，继续恢复服务 {target.Id} {ex.GetType().Name}"); }
            }
            if (target.Mode != "process")
                await Restart.Service(target.ServiceName, target.RestartDelaySeconds);
            if (target.Mode != "service")
            {
                try { await Task.Run(() => Restart.DesktopTask(target, foreground)); }
                catch (Exception ex) when (target.Mode == "both")
                {
                    ops.Log($"服务已启动，桌面端未确认 {target.Id} {ex.GetType().Name} {ex.HResult}");
                    return Results.Json(new { message = "服务已启动，桌面端未确认。请检查登录用户、程序路径和计划任务。" }, statusCode: 500);
                }
                if (target.Mode == "both" && !Restart.ServiceRunning(target)) throw new InvalidOperationException();
            }
        }
        ops.Log("已启动 " + target.Id);
        return Results.Ok(new { message = demo ? "模拟操作完成" : "已确认程序在运行" });
    }
    catch (Exception ex)
    {
        ops.Log($"操作失败 {target.Id} {ex.GetType().Name} {ex.HResult}");
        return Results.Json(new { message = target.Mode != "process"
            ? "未能确认服务启动，请检查服务名及本机日志" : "未能确认程序启动，请检查用户登录状态及计划任务" }, statusCode: 500);
    }
    finally
    {
        ops.MarkManaged();
        ops.Gate.Release();
    }
});
app.Lifetime.ApplicationStarted.Register(() =>
    ops.Log(foreground ? $"前台管理已启动 · Tailscale 自动恢复已{(config.AutoRecovery ? "开启" : "关闭")}。按 Ctrl+C 停止。" :
        monitor ? "监控测试已启动" : "被控服务已启动", "系统"));
app.Lifetime.ApplicationStopping.Register(() => ops.Log("被控端正在停止", "系统"));
await app.RunAsync();
return 0;

record RenameDevice(string? DeviceName);
