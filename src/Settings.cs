using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

record Device(string Name, string Url);
record Target(string Id, string Name, bool Enabled, string Mode, string ServiceName,
    string ExecutablePath, int RestartDelaySeconds = 5);
record Schedule(bool Enabled, int IntervalHours, int Minute, int RetryCount,
    int RetryIntervalSeconds, bool RestartIfUnverified)
{
    public DateTime Next(DateTime now)
    {
        var next = now.Date.AddMinutes(Minute);
        while (next <= now) next = next.AddHours(IntervalHours);
        return next;
    }
}
record NetworkSettings(string ExecutablePath, int CheckIntervalSeconds, int FailureThreshold,
    int ProbeTimeoutSeconds, int NetworkRecoveryDelaySeconds, int RestartCooldownSeconds,
    int ManagementIdleGraceSeconds, string[] InternetChecks, Schedule ScheduledCheck);
record LogSettings(int RetentionDays);
record Settings(string DeviceName, int Port, Device[] Devices, NetworkSettings Tailscale,
    Target[] Targets, LogSettings Logging)
{
    public static string MonitorKey()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Reconnect");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "monitor.key");
        if (!File.Exists(path))
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(stream);
            writer.Write(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        }
        return File.ReadAllText(path).Trim();
    }

    public static void SaveName(string path, string name)
    {
        // Patch the original document so disabled targets and additional fields survive.
        var json = JsonNode.Parse(File.ReadAllText(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
        json["deviceName"] = name;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, json.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
            }) + Environment.NewLine);
            File.Replace(temp, path, null);
        }
        finally { File.Delete(temp); }
    }

    public static Settings Load(string path)
    {
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("配置为空");
        settings.Validate();
        return settings with { Targets = settings.Targets.Where(t => t.Enabled).ToArray() };
    }

    void Validate()
    {
        var network = Tailscale;
        var check = network?.ScheduledCheck;
        if (string.IsNullOrWhiteSpace(DeviceName) || Port is < 1024 or > 65535 ||
            Logging?.RetentionDays is not (>= 1 and <= 3650) || Targets == null || Devices == null)
            throw new InvalidDataException("请检查设备名、端口、日志、设备列表和重启对象配置");
        if (network == null || check == null || check.IntervalHours is < 1 or > 24 ||
            24 % check.IntervalHours != 0 || check.Minute is < 0 or > 59 ||
            check.RetryCount is < 0 or > 10 || check.RetryIntervalSeconds is < 1 or > 120 ||
            network.ProbeTimeoutSeconds is < 1 or > 60 || network.CheckIntervalSeconds is < 5 or > 3600 ||
            network.FailureThreshold is < 1 or > 30 || network.NetworkRecoveryDelaySeconds is < 0 or > 3600 ||
            network.RestartCooldownSeconds is < 30 or > 86400 || network.ManagementIdleGraceSeconds is < 0 or > 3600 ||
            network.InternetChecks is not { Length: > 0 } || network.InternetChecks.Any(s =>
                !Uri.TryCreate(s, UriKind.Absolute, out var uri) || uri.Scheme != "https") ||
            !Path.IsPathFullyQualified(network.ExecutablePath) ||
            !Path.GetFileName(network.ExecutablePath).Equals("tailscale.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请检查 Tailscale 路径、网络探测地址及时间参数");
        foreach (var device in Devices)
            if (string.IsNullOrWhiteSpace(device.Name) || !Uri.TryCreate(device.Url, UriKind.Absolute, out var uri)
                || uri.Scheme != "https" || !uri.Host.EndsWith(".ts.net") || uri.UserInfo != ""
                || uri.PathAndQuery != "/" || uri.Fragment != "")
                throw new InvalidDataException("设备地址应为 Tailscale Serve 的 HTTPS 根地址");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in Targets)
        {
            if (!Regex.IsMatch(t.Id, @"\A[a-zA-Z0-9_-]{1,48}\z") || !ids.Add(t.Id) ||
                string.IsNullOrWhiteSpace(t.Name) || t.RestartDelaySeconds is < 0 or > 30)
                throw new InvalidDataException("请检查程序 ID、名称或重启延迟");
            if (!t.Enabled) continue;
            bool valid = t.Mode switch
            {
                "service" => !string.IsNullOrWhiteSpace(t.ServiceName) &&
                    !new[] { "Tailscale", "Reconnect" }.Contains(t.ServiceName, StringComparer.OrdinalIgnoreCase),
                "process" => Path.IsPathFullyQualified(t.ExecutablePath) &&
                    t.ExecutablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
            if (!valid) throw new InvalidDataException($"重启对象 {t.Id} 配置无效");
        }
    }
}
