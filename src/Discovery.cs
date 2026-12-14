using System.Text.Json;
using System.Text.RegularExpressions;

static class Discovery
{
    public static bool IsAgentUrl(string? value) =>
        value != null && Regex.IsMatch(value, @"\Ahttps://[a-z0-9-]+\.[a-z0-9-]+\.ts\.net(?::[1-9][0-9]{0,4})?/?\z")
        && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Port <= 65535;

    // Only devices belonging to the same account, never shared or tagged nodes.
    public static object Candidates(string json, int port, bool includeSelf)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var urls = new HashSet<string>();
        if (root.GetProperty("BackendState").GetString() != "Running")
            return new { connected = false, urls };
        var self = root.GetProperty("Self");
        var owner = self.GetProperty("UserID").ToString();
        bool Eligible(JsonElement node) => owner is not ("" or "0") &&
            node.TryGetProperty("UserID", out var id) && id.ToString() == owner &&
            !(node.TryGetProperty("Tags", out var tags) && tags.ValueKind == JsonValueKind.Array && tags.GetArrayLength() > 0);
        void Add(JsonElement node)
        {
            if (!Eligible(node) || !node.TryGetProperty("DNSName", out var dns)) return;
            var name = dns.GetString()?.TrimEnd('.').ToLowerInvariant();
            var url = $"https://{name}:{port}";
            if (IsAgentUrl(url)) urls.Add(url);
        }
        if (Eligible(self))
        {
            if (includeSelf) Add(self);
            if (root.TryGetProperty("Peer", out var peers) && peers.ValueKind == JsonValueKind.Object)
                foreach (var p in peers.EnumerateObject())
                    if (p.Value.TryGetProperty("Online", out var online) && online.ValueKind == JsonValueKind.True)
                        Add(p.Value);
        }
        return new { connected = true, urls };
    }
}
