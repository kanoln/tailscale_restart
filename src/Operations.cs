using System.Diagnostics;
using System.ServiceProcess;

sealed class Operations(Settings settings, bool demo)
{
    public readonly SemaphoreSlim Gate = new(1, 1);
    private readonly Lock logLock = new();
    private DateTime lastManagement = DateTime.MinValue;
    private int logDay;
    public volatile string Health = demo ? "演示模式" : "等待首次检查";
    public volatile string DeviceName = settings.DeviceName;
    public bool MonitorOnly { get; init; }
    public bool ShowConsole { get; init; }

    // Callers hold Gate across each operation, including the final restart decision.
    public void MarkManaged() => lastManagement = DateTime.UtcNow;
    public bool RecentlyManaged =>
        DateTime.UtcNow - lastManagement < TimeSpan.FromSeconds(settings.Tailscale.ManagementIdleGraceSeconds);

    public void Log(string message)
    {
        if (demo) return;
        lock (logLock)
        {
            try
            {
                var today = DateTime.Now;
                if (ShowConsole) Console.WriteLine($"{today:HH:mm:ss} {message}");
                var folder = Path.Combine(AppContext.BaseDirectory, "logs");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"{today:yyyy-MM-dd}.log"),
                    $"{today:HH:mm:ss} {message}{Environment.NewLine}");
                if (logDay == today.DayOfYear) return;
                foreach (var file in Directory.EnumerateFiles(folder, "????-??-??.log"))
                    if (File.GetLastWriteTime(file) < today.AddDays(-settings.Logging.RetentionDays))
                        File.Delete(file);
                logDay = today.DayOfYear;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("日志写入失败");
            }
        }
    }
}

static class Restart
{
    public static async Task Service(string name, int delay, bool startOnly = false)
    {
        using var service = new ServiceController(name);
        if (!service.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("需要准确的服务名称");
        var timeout = TimeSpan.FromSeconds(30);
        if (service.Status == ServiceControllerStatus.StartPending)
        {
            service.WaitForStatus(ServiceControllerStatus.Running, timeout);
            return;
        }
        if (service.Status != ServiceControllerStatus.Stopped)
        {
            if (service.Status != ServiceControllerStatus.StopPending)
            {
                if (startOnly) return;
                service.Stop(stopDependentServices: false);
            }
            service.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            await Task.Delay(TimeSpan.FromSeconds(delay));
        }
        service.Refresh();
        if (service.Status == ServiceControllerStatus.Stopped) service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, timeout);
    }

    // A service and its desktop client may run the exact same executable.
    static List<Process> Matching(string path, int? session)
    {
        var matches = new List<Process>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
        {
            try
            {
                if (process.SessionId != 0 && (session == null || process.SessionId == session) &&
                    path.Equals(process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(process);
                    continue;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
        return matches;
    }

    public static bool ServiceRunning(Target target)
    {
        using var controller = new ServiceController(target.ServiceName);
        return controller.Status == ServiceControllerStatus.Running;
    }

    public static bool DesktopRunning(Target target, int? session)
    {
        if (!File.Exists(target.ExecutablePath)) throw new FileNotFoundException();
        var processes = Matching(Path.GetFullPath(target.ExecutablePath), session);
        foreach (var process in processes) process.Dispose();
        return processes.Count > 0;
    }

    // Executed only in the selected user's interactive task, never as LocalSystem.
    public static async Task Desktop(Target target, bool stopOnly)
    {
        var path = Path.GetFullPath(target.ExecutablePath);
        if (!Environment.UserInteractive || !File.Exists(path)) throw new InvalidOperationException();
        using var self = Process.GetCurrentProcess();
        if (self.SessionId == 0) throw new InvalidOperationException();
        if (target.Mode == "both" && !stopOnly)
        {
            if (!ServiceRunning(target)) throw new InvalidOperationException();
            // The service may launch its own client on startup.
            await Task.Delay(2000);
        }
        else
        {
            CloseDesktop(path, self.SessionId);
            if (stopOnly) return;
            await Task.Delay(TimeSpan.FromSeconds(target.RestartDelaySeconds));
        }
        if (DesktopRunning(target, self.SessionId)) return;
        using var started = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(path)!
        });
        await Task.Delay(2000);
        if (!DesktopRunning(target, self.SessionId)) throw new InvalidOperationException();
    }

    static void CloseDesktop(string path, int session)
    {
        var matches = Matching(path, session);
        try
        {
            foreach (var process in matches)
            {
                if (process.HasExited) continue;
                if (process.CloseMainWindow())
                    process.WaitForExit(4000);
                if (!process.HasExited) process.Kill();
                if (!process.WaitForExit(8000)) throw new System.TimeoutException();
            }
        }
        finally { foreach (var process in matches) process.Dispose(); }
    }

    public static void DesktopTask(Target target, bool foreground, bool stopOnly = false)
    {
        var prefix = foreground ? Environment.GetEnvironmentVariable("RECONNECT_TASK_PREFIX") : "Reconnect-";
        if (string.IsNullOrEmpty(prefix)) throw new InvalidOperationException("请使用 Start.cmd");
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        scheduler.Connect();
        dynamic task = scheduler.GetFolder(@"\").GetTask(prefix + target.Id + (stopOnly ? ".stop" : ""));
        if (task.State != 3) throw new InvalidOperationException();
        var previous = (DateTime)task.LastRunTime;
        if (foreground)
        {
            using var self = Process.GetCurrentProcess();
            task.RunEx(null, 4, self.SessionId, null); // TASK_RUN_USE_SESSION_ID
        }
        else task.Run(null);
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(target.Mode == "both" ? 35 : 90))
        {
            Thread.Sleep(500);
            if (task.State == 3 && (DateTime)task.LastRunTime != previous)
            {
                if (task.LastTaskResult != 0) throw new InvalidOperationException();
                return;
            }
        }
        throw new System.TimeoutException();
    }
}
