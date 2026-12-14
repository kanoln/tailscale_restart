using System.Globalization;
using System.Text;

record AgentEvent(string Date, string Time, string Type, string Message);

sealed class EventLogStore(string directory, int retention, bool demo)
{
    static readonly string[] Types = ["网络", "组网", "应用", "系统", "操作"];
    readonly Lock gate = new();
    DateOnly lastCleanup;
    static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void Write(string message, string type)
    {
        if (demo) return;
        lock (gate)
        {
            var now = DateTime.Now;
            var date = DateOnly.FromDateTime(now);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, Day(date) + ".log");
            if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return;
            message = message.Replace('\r', ' ').Replace('\n', ' ');
            File.AppendAllText(path, $"{now:HH':'mm':'ss} [{type}] {message}{Environment.NewLine}");
            if (lastCleanup == date) return;
            foreach (var file in Directory.EnumerateFiles(directory, "????-??-??.log"))
                if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
                    day <= date.AddDays(-retention)) File.Delete(file);
            lastCleanup = date;
        }
    }

    // Only date-based files under the agent's log directory. Bound disk reads as well as the response.
    public AgentEvent[] Read(DateOnly? date, string? type)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (date > today || date <= today.AddDays(-retention) || type != null && !Types.Contains(type))
            throw new ArgumentException();
        if (demo)
        {
            AgentEvent[] sample = [new(Day(today), "10:02:00", "组网", "组网通信正常（模拟）"),
                new(Day(today), "10:00:00", "系统", "启动演示（模拟）")];
            return sample.Where(e => (date == null || date == today) && (type == null || e.Type == type)).ToArray();
        }
        if (!Directory.Exists(directory)) return [];
        var results = new List<AgentEvent>();
        int remaining = 1024 * 1024;
        var days = date.HasValue ? 1 : Math.Min(30, retention);
        for (int i = 0; i < days && remaining > 0; i++)
        {
            var day = Day(date ?? today.AddDays(-i));
            var path = Path.Combine(directory, day + ".log");
            if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
            byte[] bytes;
            bool partial;
            lock (gate)
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                bytes = new byte[Math.Min(file.Length, Math.Min(remaining, 256 * 1024))];
                partial = file.Length > bytes.Length;
                file.Seek(-bytes.Length, SeekOrigin.End);
                file.ReadExactly(bytes);
            }
            remaining -= bytes.Length;
            var lines = Encoding.UTF8.GetString(bytes).Split('\n');
            for (int n = lines.Length - 1; n >= (partial ? 1 : 0); n--)
            {
                var line = lines[n].TrimEnd('\r');
                if (line.Length is < 10 or > 512 || line[8] != ' ' ||
                    !TimeOnly.TryParseExact(line[..8], "HH:mm:ss", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out _)) continue;
                var message = line[9..];
                var kind = Types.FirstOrDefault(t => message.StartsWith($"[{t}] ", StringComparison.Ordinal));
                if (kind != null) message = message[(kind.Length + 3)..];
                else if (message.StartsWith("开始操作 ")) kind = "操作";
                else if (message.StartsWith("已启动 ") || message.StartsWith("操作失败 ")) kind = "应用";
                else if (message.StartsWith("前台管理已启动")) { kind = "系统"; message = "前台管理已启动"; }
                else if (message.Contains("外网")) kind = "网络";
                else if (message.Contains("组网") || message.Contains("Tailscale")) kind = "组网";
                else continue;
                if (type != null && kind != type) continue;
                results.Add(new(day, line[..8], kind, message));
                if (results.Count == 200) return results.ToArray();
            }
        }
        return results.ToArray();
    }
}
