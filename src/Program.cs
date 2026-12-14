using System.Net;
using System.Security.Cryptography;
using System.Text;

var demo = args is ["--demo"];
var root = AppContext.BaseDirectory;
var demoSource = Directory.Exists("src/wwwroot") ? Path.GetFullPath("src") : Directory.GetCurrentDirectory();
var config = demo
    ? Settings.Load(Path.Combine(demoSource, "..", "config.example.json"))
    : Settings.Load(Path.Combine(root, "config.json"));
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
var key = demo ? "" : File.ReadAllText(Path.Combine(root, "access.key")).Trim();
if (!demo && key.Length < 32) throw new InvalidDataException("缺少本机访问密钥");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ContentRootPath = demo ? demoSource : root,
    Args = []
});
builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, config.Port));
builder.Services.AddWindowsService(options => options.ServiceName = "Reconnect");
var ops = new Operations(config, demo);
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
    if (!demo)
    {
        var auth = context.HttpContext.Request.Headers.Authorization.ToString();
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
    demo, config.DeviceName, config.Devices, health = ops.Health,
    targets = config.Targets.Select(t => new { t.Id, t.Name, t.Mode, state = TargetState(t) })
});

api.MapPost("/targets/{targetId}/restart", async (string targetId, HttpRequest request) =>
{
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
await app.RunAsync();
return 0;
