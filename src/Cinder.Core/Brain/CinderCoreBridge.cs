using System.Text.Json.Nodes;
using Cinder.Core.Bridge;

namespace Cinder.Core;

public sealed partial class CinderCore
{
    public const string GameNote = "This turn came from an app or game connected to you, not from a person. Nobody asked you anything. If you talk, keep it to one short line about what's happening, like you're playing with friends watching. Staying quiet is fine.";
    public const string QuietGameNote = "This turn came from an app or game connected to you. Nobody can hear or read you right now, so don't write any text: only use the game's tools, or do nothing.";

    public BridgeBus? Bridge { get; set; }

    public (long Channel, long Guild, bool Voice) Venue()
    {
        if ((Agent.Tools as Tools)?.Voice is { Connected: true, ChannelId: { } call } && call != 0) return (call, Config.AllowedGuildId, true);
        var chosen = Bridge?.Channel ?? 0;
        return chosen != 0 && Config.Channels.Mode(chosen) is not (ChannelMode.Off or ChannelMode.Silent) ? (chosen, Config.AllowedGuildId, false) : (0, 0, false);
    }

    public async Task<RunResult> GameTurn(BridgeTurn turn)
    {
        var (channel, guild, voice) = Venue();
        var quiet = turn.Quiet || channel == 0;
        using (await LockFor(channel).Hold())
        {
            var ctx = new RunContext
            {
                ChannelId = channel,
                GuildId = guild,
                ViaVoice = voice,
                Extra = turn.Tools,
                BaseOnly = quiet ? [] : ["send_message", "set_expression"],
                Quiet = quiet,
            };
            var recent = channel != 0 ? Memory.Recent(channel, Config.ContextMessages) : new List<Row>();
            var turns = new List<JsonObject>();
            foreach (var row in Cut(recent, -12))
            {
                if (Py.Truthy(row.Get("is_bot"))) turns.Add(Turn("assistant", row.Str("text")));
                else turns.Add(Turn("user", Py.F("%s: %s", row.Get("author_name"), Py.Head(row.Str("text"), Aware.LineCap))));
            }
            turns.Add(Turn("user", turn.Prompt));
            var notes = BuildNotes(new Incoming(0, channel, guild, 0, "", "", ViaVoice: voice), recent);
            if (turn.Note.Length > 0) notes = Join(notes, turn.Note);
            notes = Join(notes, quiet ? QuietGameNote : voice ? Join(GameNote, VoiceNote) : GameNote);
            RunResult result;
            Avatar.Thinking();
            try
            {
                result = await Agent.Run(ctx, turns, notes);
            }
            finally
            {
                Avatar.Settle();
            }
            if (result.Sent.Count > 0 && channel != 0)
            {
                Decider.MarkSpoke(channel);
                if (voice) VoiceDecider.MarkSpoke(channel);
            }
            platform.Out.Print(Py.F("game turn %s: sent=%d tools=%d failed=%r", turn.Game, result.Sent.Count, result.ToolCalls, result.Failed));
            return result;
        }
    }

    public async Task<string> GameSay(BridgeClient client, string line)
    {
        var (channel, guild, voice) = Venue();
        if (channel == 0) return "not said, she isn't in a call and no bridge channel is set";
        using (await LockFor(channel).Hold())
        {
            var ctx = new RunContext { ChannelId = channel, GuildId = guild, ViaVoice = voice };
            return await Agent.Tools.Dispatch("send_message", new JsonObject { ["text"] = line }, ctx);
        }
    }
}
