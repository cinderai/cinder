using Cinder.Core;
using System.Text.Json.Nodes;

namespace Cinder.Parity;

public sealed partial class Rig
{
    Task<JsonNode?> Reaction(JsonObject ev)
    {
        var got = Feedback.React(Memory, (long)ev["message_id"]!, (long)ev["channel_id"]!, (long)ev["user_id"]!, (string)ev["emoji"]!, (bool)ev["added"]!,
            ownerId: Config.OwnerId, selfId: SelfId, authorId: SelfId);
        return Task.FromResult<JsonNode?>(got is { } r ? JsonValue.Create(r) : null);
    }

    Cinder.Discord.Gate? gate;
    DetGuild? guild;

    Cinder.Discord.Gate Gate => gate ??= new Cinder.Discord.Gate(Memory, Config, Platform);

    DetGuild Guild => guild ??= new DetGuild(Config.AllowedGuildId, [new DetRole(1, "@everyone"), new DetRole(77, Cinder.Discord.Gate.RoleName)]);

    DetMember Member(JsonObject ev) => new(this, Guild, Py.Int(PyJson.ToPlain(ev["user_id"])), (string?)ev["name"] ?? "x", (bool?)ev["bot"] ?? false,
        (bool?)ev["has_role"] ?? false, (string?)ev["dm"] ?? "open");

    static JsonNode? Pair((bool Ok, string Text)? got) => got is { } g ? new JsonArray(g.Ok, g.Text) : null;

    async Task<JsonNode?> Verify(JsonObject ev, bool join) => join ? Pair(await Gate.OnJoin(Member(ev))) : Pair(await Gate.Verify(Member(ev)));

    Task<JsonNode?> Consent(JsonObject ev) => Task.FromResult<JsonNode?>(Gate.Choose(Py.Int(PyJson.ToPlain(ev["user_id"])), (bool)ev["yes"]!));
}
