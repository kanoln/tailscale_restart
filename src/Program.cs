using System.Net;
using System.Security.Cryptography;
using System.Text;

var demo = args is ["--demo"];
var monitor = args is ["--monitor"];
var foreground = args is ["--foreground"];
var root = AppContext.BaseDirectory;
var source = File.Exists("src/Reconnect.csproj") ? Path.GetFullPath("src") : Directory.GetCurrentDirectory();
var configPath = demo || monitor || foreground
    ? Path.GetFullPath(Path.Combine(source, "..", demo ? "config.example.json" : "config.json"))
    : Path.Combine(root, "config.json");
var config = Settings.Load(configPath);
if (args is ["--check"]) return 0;
if (args is ["--desktop", var id])
{
    try
    {
        await Restart.Desktop(config.Targets.Single(t => t.Mode == "process" && t.Id == id));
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
if (foreground && config.Targets.Any(t => t.Mode != "service"))
    throw new InvalidDataException("前台管理仅支持 Windows 服务。请禁用桌面目标或使用 Install.ps1 部署计划任务。");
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
    headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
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
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth), Encoding.UTF8.GetBytes("Bearer " + key)))
            return Results.Unauthorized();
    }
    return await next(context);
});

var demoStarted = false;
string TargetState(Target target)
{
    if (demo) return target.Id == "sunlogin" || demoStarted ? "running" : "stopped";
    try { return Restart.IsRunning(target) ? "running" : "stopped"; }
    catch { return "unknown"; }
}
api.MapGet("/status", () => new
{
    demo, monitor, foreground, deviceName = ops.DeviceName, config.Devices, health = ops.Health,
    refreshSeconds = config.Tailscale.CheckIntervalSeconds,
    targets = config.Targets.Select(t => new { t.Id, t.Name, t.Mode, state = TargetState(t) })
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
        ops.Log("开始操作 " + target.Id);
        if (demo)
        {
            await Task.Delay(700);
            if (target.Id == "todesk") demoStarted = true;
        }
        else if (target.Mode == "service") await Restart.Service(target.ServiceName, target.RestartDelaySeconds);
        else await Task.Run(() => Restart.DesktopTask(target));
        ops.Log("已启动 " + target.Id);
        return Results.Ok(new { message = demo ? "模拟操作完成" : "已确认程序在运行" });
    }
    catch (Exception ex)
    {
        ops.Log($"操作失败 {target.Id} {ex.GetType().Name} {ex.HResult}");
        return Results.Json(new { message = target.Mode == "service"
            ? "未能确认服务启动，请检查服务名及本机日志" : "未能确认程序启动，请检查用户登录状态及计划任务" }, statusCode: 500);
    }
    finally
    {
        ops.MarkManaged();
        ops.Gate.Release();
    }
});
if (foreground)
{
    app.Lifetime.ApplicationStarted.Register(() =>
        ops.Log($"前台管理已启动 · {ops.DeviceName} · Tailscale 自动恢复已开启。按 Ctrl+C 停止。"));
}
await app.RunAsync();
return 0;

record RenameDevice(string? DeviceName);
