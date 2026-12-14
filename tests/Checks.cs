using System.Text.Json;

static void Check(bool value, string name)
{
    if (!value) throw new Exception(name);
    Console.WriteLine($"PASS {name}");
}

var dir = Directory.CreateTempSubdirectory("reconnect-tests-");
try
{
    var today = DateOnly.FromDateTime(DateTime.Now);
    string PathFor(int ago) => Path.Combine(dir.FullName, $"{today.AddDays(-ago):yyyy-MM-dd}.log");
    File.WriteAllText(PathFor(3), "12:00:00 [网络] 旧记录");
    File.WriteAllText(PathFor(2), "12:00:00 [网络] 断开");
    File.WriteAllText(PathFor(1), "12:00:00 组网通信正常\n无效记录");
    var logs = new EventLogStore(dir.FullName, 3, false);
    logs.Write("test\n12:00:00 [网络] fake", "操作");
    Check(!File.Exists(PathFor(3)) && File.Exists(PathFor(2)), "retention");
    var entries = logs.Read(null, null);
    Check(entries.Length == 3 && entries[0].Type == "操作" && entries[1].Type == "组网",
        "order, legacy format and newline handling");
    Check(logs.Read(today.AddDays(-2), "网络").Single().Message == "断开", "date and type");
    Check(logs.Read(today, "网络").Length == 0, "empty result");
    foreach (var invalid in new Action[] {
        () => logs.Read(today.AddDays(1), null), () => logs.Read(today.AddDays(-3), null),
        () => logs.Read(null, "other") })
    {
        try { invalid(); throw new Exception("invalid filter accepted"); } catch (ArgumentException) {}
    }
    for (int i = 0; i < 250; i++) logs.Write(i.ToString(), "系统");
    Check(logs.Read(null, null).Length == 200 && logs.Read(null, null)[0].Message == "249", "bounded response");
}
finally { dir.Delete(true); }

const string status = """
{"BackendState":"Running","Self":{"UserID":1,"DNSName":"local.example.ts.net."},"Peer":{
    "a":{"UserID":1,"DNSName":"peer.example.ts.net.","Online":true},
    "b":{"UserID":1,"DNSName":"offline.example.ts.net.","Online":false},
    "c":{"UserID":2,"DNSName":"other.example.ts.net.","Online":true},
    "d":{"UserID":1,"DNSName":"tagged.example.ts.net.","Online":true,"Tags":["tag:test"]}}}
""";
var result = JsonSerializer.SerializeToElement(Discovery.Candidates(status, 9445, false));
Check(result.GetProperty("urls").GetArrayLength() == 1 &&
    result.GetProperty("urls")[0].GetString() == "https://peer.example.ts.net:9445", "same account only");
Check(!Discovery.IsAgentUrl("http://localhost:17890") &&
      !Discovery.IsAgentUrl("https://host.example.ts.net/other") &&
      !Discovery.IsAgentUrl("https://user@host.example.ts.net"), "Serve origin restrictions");

#if CHECK_INSTALLER
var defaults = Deployment.Defaults();
defaults.Validate();
Check(defaults.AllowServeManagement && defaults.AutoRecovery && defaults.Targets.Length == 0, "first install without apps");
var oldConfig = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(defaults, Deployment.Json))!.AsObject();
oldConfig.Remove("autoRecovery");
Check(oldConfig.Deserialize<Settings>(Deployment.Json)!.AutoRecovery, "upgrade without autoRecovery field");
const string serve = """
{"TCP":{"9445":{"HTTPS":true}},"Web":{"pc.example.ts.net:9445":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:17890"}}}}}
""";
var expected = Deployment.Inspect(serve, 9445, 17890);
Check(expected.Exclusive && expected.Url == "https://pc.example.ts.net:9445/", "reuse exact Serve root");
Check(!Deployment.Inspect("null",9445,17890).Busy && !Deployment.Inspect(serve,9446,17890).Busy, "unused Serve port");
Check(Deployment.Inspect(serve,9445,17891) is { Busy:true, Url:null, Exclusive:false }, "preserve occupied Serve port");
var shared = serve.Replace("\"Handlers\":{", "\"Handlers\":{\"/other\":{},");
Check(Deployment.Inspect(shared,9445,17890) is { Exclusive:false, Url:not null }, "preserve additional handlers");
var funnel = serve.Replace("\"TCP\":", "\"AllowFunnel\":{\"pc.example.ts.net:9445\":true},\"TCP\":");
Check(Deployment.Inspect(funnel,9445,17890).Url == null, "reject Funnel");
var installation = Directory.CreateTempSubdirectory("reconnect-detection-");
try
{
    var path = Path.Combine(installation.FullName,"AweSun.exe");
    File.WriteAllBytes(path, []);
    var current = new SystemService("AweSunService",path);
    var legacy = new SystemService("SunloginService",path);
    var detected = Deployment.Detect([current],[]).Single();
    Check(detected.Enabled && detected.Mode == "both" && detected.ExecutablePath == path, "match desktop and service");
    Check(!Deployment.Detect([current,legacy],[]).Single().Enabled, "ambiguous service requires manual selection");
    Check(!Deployment.Detect([current],[detected with { Id = "custom" }]).Any(), "keep existing custom ID");
}
finally { installation.Delete(true); }
#endif
