sealed class Watchdog(Settings config, Operations operations, Network network) : BackgroundService
{
    readonly NetworkSettings settings = config.Tailscale;
    readonly Schedule schedule = config.Tailscale.ScheduledCheck;
    DateTime nextCheck = DateTime.MaxValue;
    DateTime? stableSince;
    DateTime nextAllowed = DateTime.MinValue;
    bool offline;
    bool pending;
    int failures;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (schedule.Enabled && config.AutoRecovery) nextCheck = schedule.Next(DateTime.Now.AddSeconds(-1));
        while (!token.IsCancellationRequested)
        {
            try { await Tick(token); operations.LastCheck = DateTimeOffset.Now.ToString("O"); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                SetStatus("检查失败 · " + ex.GetType().Name);
            }
            var delay = TimeSpan.FromSeconds(settings.CheckIntervalSeconds);
            if (nextCheck - DateTime.Now < delay) delay = nextCheck - DateTime.Now;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
        }
    }

    void SetStatus(string message)
    {
        if (operations.Health == message) return;
        operations.Health = message;
        operations.Log(message, message.Contains("外网") ? "网络" : "组网");
    }

    async Task Tick(CancellationToken token)
    {
        if (DateTime.Now >= nextCheck)
        {
            pending = true;
            nextCheck = schedule.Next(DateTime.Now);
        }
        var probeStarted = DateTime.UtcNow;
        var link = await network.Probe(token);
        if (link == Link.Verified)
        {
            operations.InternetState = "本轮未探测";
            if (offline) operations.Log("组网通信已恢复", "网络");
            offline = pending = false;
            stableSince = null;
            failures = 0;
            SetStatus("组网通信正常");
            return;
        }
        if (!await network.Internet(token))
        {
            operations.InternetState = "探测失败";
            offline = true;
            pending = false;
            stableSince = null;
            failures = 0;
            SetStatus("等待外网恢复");
            return;
        }
        operations.InternetState = "可用";
        if (offline && stableSince == null) operations.Log("外网探测恢复", "网络");
        if (operations.MonitorOnly || !config.AutoRecovery)
        {
            offline = false;
            pending = false;
            SetStatus(link switch
            {
                Link.Unknown => "外网可用，暂未探通其他设备",
                Link.ServiceStopped => "服务已停止",
                Link.Unresponsive => "客户端无响应",
                Link.LoginRequired => "需要登录或设备授权",
                Link.Disconnected => "客户端已断开",
                Link.Starting => "客户端正在启动",
                _ => "无法识别客户端状态"
            });
            return;
        }
        if (offline)
        {
            stableSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - stableSince < TimeSpan.FromSeconds(settings.NetworkRecoveryDelaySeconds))
            {
                SetStatus("等待外网稳定");
                return;
            }
            offline = false;
            pending = true;
            stableSince = null;
        }
        if (link is Link.LoginRequired or Link.Invalid)
        {
            pending = false;
            failures = 0;
            SetStatus(link == Link.LoginRequired ? "需要登录或设备授权" : "无法识别客户端状态");
            return;
        }
        failures = link == Link.Unknown ? 0 : failures + 1;
        if (!pending && failures < settings.FailureThreshold)
        {
            SetStatus(link == Link.Unknown ? "尚未验证组网通信" : "等待复测");
            return;
        }
        if (!schedule.RestartIfUnverified && link == Link.Unknown)
        {
            pending = false;
            SetStatus("尚未验证组网通信");
            return;
        }
        if (DateTime.UtcNow < nextAllowed)
        {
            pending = false;
            SetStatus("恢复冷却中");
            return;
        }
        if (operations.RecentlyManaged || operations.Gate.CurrentCount == 0)
        {
            SetStatus("管理操作保护中");
            return;
        }

        for (int i = 0; i < schedule.RetryCount; i++)
        {
            SetStatus($"正在复测组网 · {i + 1}/{schedule.RetryCount}");
            var delay = probeStarted.AddSeconds(schedule.RetryIntervalSeconds) - DateTime.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
            probeStarted = DateTime.UtcNow;
            link = await network.Probe(token);
            if (link is Link.Verified or Link.LoginRequired or Link.Invalid)
            {
                pending = false;
                failures = 0;
                SetStatus(link switch
                {
                    Link.Verified => "组网通信正常",
                    Link.LoginRequired => "需要登录或设备授权",
                    _ => "无法识别客户端状态"
                });
                return;
            }
            if (link == Link.Unknown && (!pending || !schedule.RestartIfUnverified))
            {
                failures = 0;
                pending = false;
                SetStatus("尚未验证组网通信");
                return;
            }
        }
        if (!await network.Internet(token))
        {
            operations.InternetState = "探测失败";
            offline = true;
            pending = false;
            failures = 0;
            SetStatus("等待外网恢复");
            return;
        }
        if (!await operations.Gate.WaitAsync(0, token)) return;
        try
        {
            if (operations.RecentlyManaged) return;
            pending = false;
            failures = 0;
            nextAllowed = DateTime.UtcNow.AddSeconds(settings.RestartCooldownSeconds);
            SetStatus("正在恢复 Tailscale · " + link);
            await network.Recover(link, token);
            operations.LastRecovery = DateTimeOffset.Now.ToString("O");
            Interlocked.Increment(ref operations.Recoveries);
            SetStatus("已执行恢复，等待复测");
        }
        finally { operations.Gate.Release(); }
    }
}
