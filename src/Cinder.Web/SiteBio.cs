using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed class SiteBio(SqlDb db, string botToken, IOutput output, HttpMessageHandler? handler = null)
{
    string? State(string key) => db.Row("SELECT value FROM gate_state WHERE key=?", key)?.Str("value");

    void Put(string key, string value) => db.Exec("INSERT INTO gate_state(key, value) VALUES (?,?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, value);

    public static string Compose(string? bio, string? pronouns, string? current, bool on)
    {
        string full;
        if (!string.IsNullOrWhiteSpace(bio))
        {
            full = bio.Trim();
            if (!string.IsNullOrEmpty(pronouns)) full += "\npronouns: " + pronouns;
        }
        else full = BioLink.Strip(current ?? "") is { Length: > 0 } kept ? kept : BioLink.Fallback;
        full = BioLink.Strip(full);
        if (on) full = BioLink.Add(full, BioLink.Line);
        if (Py.Len(full) > Profiles.BioMax) throw new ValueError(Py.F("bio would be %d characters, the limit is %d", Py.Len(full), Profiles.BioMax));
        return full;
    }

    HttpRequestMessage Ask(HttpMethod method, JsonObject? body = null)
    {
        var msg = new HttpRequestMessage(method, DiscordAuth.Api + "/applications/@me");
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bot", botToken);
        if (body != null) msg.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return msg;
    }

    public async Task<int> Run(bool on, bool dry, string? keep = null)
    {
        if (botToken.Length == 0)
        {
            output.Print("set-bio-link: DISCORD_TOKEN is not set");
            return 2;
        }
        using var http = new HttpClient(handler ?? new HttpClientHandler(), handler == null) { Timeout = TimeSpan.FromSeconds(15) };
        using var got = await http.SendAsync(Ask(HttpMethod.Get));
        if (!got.IsSuccessStatusCode)
        {
            output.Print(Py.F("set-bio-link: discord said %d reading the app", (int)got.StatusCode));
            return 1;
        }
        var app = JsonNode.Parse(await got.Content.ReadAsStringAsync()) as JsonObject;
        var current = app?["description"]?.GetValue<string>() ?? "";
        var next = Compose(State("bio"), State("pronouns"), current, on);
        output.Print("old description:\n" + current);
        output.Print("new description:\n" + next);
        if (dry)
        {
            output.Print("dry run, nothing changed");
            return 0;
        }
        if (keep != null) await File.WriteAllTextAsync(keep, current);
        if (next != current)
        {
            using var put = await http.SendAsync(Ask(HttpMethod.Patch, new JsonObject { ["description"] = next }));
            if (!put.IsSuccessStatusCode)
            {
                output.Print(Py.F("set-bio-link: discord refused the change (%d): %s", (int)put.StatusCode, Py.Head(await put.Content.ReadAsStringAsync(), 300)));
                return 1;
            }
        }
        if (on) Put(BioLink.Key, BioLink.Line);
        else db.Exec("DELETE FROM gate_state WHERE key=?", BioLink.Key);
        output.Print(on ? "done, the link is in her bio" : "done, the link is gone from her bio");
        return 0;
    }
}
