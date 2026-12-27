namespace Cinder.Discord;

public sealed partial class Gate
{
    public const string RoleName = "Cinder crew";
    public const string StartName = "start-here";
    public const int MentionsPerMessage = 90;
    public const int MessageBudget = 1900;
    public const int PingLifetime = 6;
    public const string PingText = "yo you still can't talk here, read the pinned post and hit Verify";

    public const string StartPost =
        "hey I'm Cinder. you can't chat here yet, takes like a minute to fix.\n\n" +
        "1. turn on DMs from server members: Server Settings > Privacy Settings > Direct Messages. " +
        "i gotta DM you one quick question.\n" +
        "2. hit the Verify button right under this.\n\n" +
        "that's it. I'll DM you and the second it goes through you can talk everywhere. " +
        "if the DM fails your DMs are still off, flip the switch and hit Verify again.";

    public static readonly string[] TextLock = ["send_messages", "send_messages_in_threads", "add_reactions"];
    public static readonly string[] VoiceLock = ["send_messages", "speak"];

    public const string ConsentText =
        "hey its Cinder. before you start chatting in the server, one quick thing.\n\n" +
        "I learn from how the server talks so i get funnier over time. it all lives on ned's own " +
        "server at home, nothing gets sold or shared with anyone, and its only for dumb funny stuff.\n\n" +
        "to learn i keep the messages I learn from, stored there until you tell me to stop. " +
        "so yeah, if you say yes your messages are saved. either way they're kept for search context " +
        "until you use /cinder forget.\n\n" +
        "saying yes would be real fun and helps me a ton. saying no is totally fine too, you still get " +
        "full access to chat, I just won't learn from you. switch any time with /cinder optin or /cinder optout.";

    public const string YesReply = "nice, thanks. I'll learn from you. change your mind any time with /cinder optout.";
    public const string NoReply = "no prob, you're all set and i won't learn from you. change it any time with /cinder optin.";

    public const string DmClosed =
        "couldn't DM you. turn on direct messages from server members " +
        "(Server settings > Privacy) and hit Verify again.";

    public static string PermState(Overwrite overwrite, string perm) => overwrite[perm] switch
    {
        true => "allow",
        false => "deny",
        null => "none",
    };

    public static bool? StateValue(string name) => name switch
    {
        "allow" => true,
        "deny" => false,
        "none" => null,
        _ => throw new KeyError(Py.Repr(name)),
    };

    public Gate(Memory memory, Config config, Platform platform)
    {
        Memory = memory;
        Config = config;
        Platform = platform;
        OwnerId = config.OwnerId;
    }

    public Memory Memory { get; }
    public Config Config { get; }
    public Platform Platform { get; }
    public long OwnerId { get; set; }

    void Print(string line) => Platform.Out.Print(line);

    public bool Enabled() => Memory.GetState("verify_channel") != null;

    public IRank? CrewRole(IServer guild) => guild.Roles.FirstOrDefault(r => r.Name == RoleName);

    public async Task<List<string>> ApplyOverwrite(IChan channel, ITarget target, IReadOnlyList<(string Perm, bool Value)> wanted)
    {
        var overwrite = channel.OverwritesFor(target);
        var changed = new List<string>();
        foreach (var (perm, value) in wanted)
        {
            if (overwrite[perm] == value) continue;
            Memory.NoteGateChange(channel.Id, target.Id, perm, PermState(overwrite, perm));
            overwrite[perm] = value;
            changed.Add(perm);
        }
        if (changed.Count > 0) await channel.SetPermissions(target, overwrite, "Cinder setup");
        return changed;
    }

    public IChan? StartChannel(IServer guild)
    {
        var channelId = Memory.GetState("verify_channel");
        return !string.IsNullOrEmpty(channelId) ? guild.GetChannel(Py.ParseInt(channelId)) : null;
    }

    public bool PingsOn() => Memory.GetState("pings") != "off";

    public void SetPings(bool on) => Memory.SetState("pings", on ? "on" : "off");

    public async Task<(IChan Channel, string Note)> EnsureStartChannel(IServer guild)
    {
        var channel = StartChannel(guild) ?? guild.TextChannels.FirstOrDefault(c => c.Name == StartName);
        string note;
        if (channel == null)
        {
            var overwrites = new List<(ITarget, Overwrite)>
            {
                (guild.DefaultRole, Overwrite.Of(("view_channel", true), ("read_message_history", true), ("send_messages", false), ("send_messages_in_threads", false),
                    ("create_public_threads", false), ("create_private_threads", false), ("add_reactions", false))),
                (guild.Me, Overwrite.Of(("view_channel", true), ("send_messages", true), ("manage_messages", true))),
            };
            var owner = guild.GetMember(OwnerId);
            if (owner != null) Upsert(overwrites, owner, Overwrite.Of(("view_channel", true), ("send_messages", true)));
            channel = await guild.CreateTextChannel(StartName, overwrites, 0, "Cinder setup");
            Memory.SetState("start_created", channel.Id);
            note = Py.F("created #%s at the top", StartName);
        }
        else
        {
            note = Py.F("#%s already there", StartName);
        }
        if (channel.Position != 0) await channel.Edit(0, "Cinder setup");
        return (channel, note);
    }

    static void Upsert(List<(ITarget Target, Overwrite Overwrite)> list, ITarget target, Overwrite overwrite)
    {
        var i = list.FindIndex(p => p.Target.Equals(target));
        if (i >= 0) list[i] = (list[i].Target, overwrite);
        else list.Add((target, overwrite));
    }

    public async Task<string> Setup(IServer guild)
    {
        var report = new List<string>();
        var (start, note) = await EnsureStartChannel(guild);
        report.Add(note);
        var role = CrewRole(guild);
        if (role == null)
        {
            role = await guild.CreateRole(RoleName, "Cinder setup");
            report.Add(Py.F("created role %s", RoleName));
        }
        var everyone = guild.DefaultRole;
        var locked = new List<string>();
        var skipped = new List<string>();
        var voice = guild.VoiceChannels;
        var channels = guild.TextChannels.Concat(voice).ToList();
        foreach (var channel in channels)
        {
            if (channel.Id == start.Id) continue;
            if (!channel.CanManageRoles(guild.Me))
            {
                skipped.Add(channel.Name);
                continue;
            }
            var perms = voice.Contains(channel) ? VoiceLock : TextLock;
            List<string> denied, allowed;
            try
            {
                denied = await ApplyOverwrite(channel, everyone, perms.Select(p => (p, false)).ToList());
                allowed = await ApplyOverwrite(channel, role, perms.Select(p => (p, true)).ToList());
            }
            catch (HttpError)
            {
                skipped.Add(channel.Name);
                continue;
            }
            if (denied.Count > 0 || allowed.Count > 0)
                locked.Add(Py.F("%s (everyone denied: %s, crew allowed: %s)", channel.Name, Or(string.Join(", ", denied), "-"), Or(string.Join(", ", allowed), "-")));
        }
        if (locked.Count > 0) report.Add(Py.F("changed %d channels:\n%s", locked.Count, string.Join("\n", locked)));
        else report.Add("channels already set up, nothing changed");
        if (skipped.Count > 0) report.Add(Py.F("skipped (no permission): %s", string.Join(", ", skipped)));
        report.AddRange(await GiveCrewToOwnerAndBot(guild, role));
        report.Add(await PostVerify(start));
        return string.Join("\n", report);
    }

    static string Or(string a, string b) => a.Length > 0 ? a : b;

    public async Task<List<string>> GiveCrewToOwnerAndBot(IServer guild, IRank role)
    {
        var lines = new List<string>();
        foreach (var member in new[] { guild.Me, guild.GetMember(OwnerId) })
        {
            if (member == null || member.Roles.Contains(role)) continue;
            try
            {
                await member.AddRoles(role, "Cinder setup");
            }
            catch (HttpError)
            {
                lines.Add(Py.F("could not give %s the crew role", member.DisplayName));
                continue;
            }
            Memory.SetState(Py.F("role_given_%d", member.Id), 1L);
            lines.Add(Py.F("gave %s the crew role", member.DisplayName));
        }
        return lines;
    }

    public async Task<string> PostVerify(IChan channel)
    {
        var current = Memory.GetState("verify_channel");
        if (current == Py.Str(channel.Id)) return Py.F("verify button already in %s", channel.Name);
        var message = await channel.Send(Identity.Now.Fill(StartPost), new Out(View: "VerifyView"));
        Memory.SetState("verify_channel", channel.Id);
        Memory.SetState("verify_message", message.Id);
        try
        {
            await message.Pin();
        }
        catch (HttpError)
        {
            return Py.F("posted verify button in %s but could not pin it", channel.Name);
        }
        return Py.F("posted and pinned verify button in %s", channel.Name);
    }

    public async Task<string> Undo(IServer guild)
    {
        var lines = new List<string>();
        var role = CrewRole(guild);
        var byChannel = new OrderedDictionary<long, List<Row>>();
        foreach (var row in Memory.GateChanges())
        {
            var id = row.Long("channel_id");
            if (!byChannel.TryGetValue(id, out var list)) byChannel[id] = list = new List<Row>();
            list.Add(row);
        }
        foreach (var (channelId, rows) in byChannel)
        {
            var channel = guild.GetChannel(channelId);
            if (channel == null)
            {
                lines.Add(Py.F("channel %d gone, forgot its records", channelId));
                continue;
            }
            if (!channel.CanManageRoles(guild.Me))
            {
                lines.Add(Py.F("skipped %s (no permission), records kept", channel.Name));
                continue;
            }
            var restored = await RestoreChannel(channel, guild, role, rows);
            if (restored == null)
            {
                lines.Add(Py.F("skipped %s (discord refused), records kept", channel.Name));
                continue;
            }
            Memory.Sql.Exec("DELETE FROM gate_changes WHERE channel_id=?", channelId);
            if (restored.Count > 0) lines.Add(Py.F("%s: restored %s", channel.Name, string.Join(", ", restored)));
        }
        foreach (var key in Memory.StateKeys("role_given_"))
        {
            var member = guild.GetMember(Py.ParseInt(Py.RSplit(key, "_", 1)[1]));
            if (member != null && role != null && member.Roles.Contains(role))
            {
                try
                {
                    await member.RemoveRoles(role, "Cinder setup undo");
                }
                catch (HttpError)
                {
                    continue;
                }
            }
            Memory.DropState(key);
        }
        lines.Add(await RemoveStart(guild));
        lines.Add(Py.F("verify gate off, the %s role is kept", RoleName));
        return string.Join("\n", lines);
    }

    public async Task<List<string>?> RestoreChannel(IChan channel, IServer guild, IRank? role, List<Row> rows)
    {
        var restored = new List<string>();
        var targets = new Dictionary<long, ITarget> { [guild.DefaultRole.Id] = guild.DefaultRole };
        if (role != null) targets[role.Id] = role;
        foreach (var targetId in rows.Select(r => r.Long("target_id")).Distinct().OrderBy(x => x))
        {
            if (!targets.TryGetValue(targetId, out var target)) continue;
            var overwrite = channel.OverwritesFor(target);
            var touched = new List<string>();
            foreach (var row in rows)
            {
                if (row.Long("target_id") != targetId) continue;
                var perm = row.Str("perm");
                var wantedNow = (TextLock.Contains(perm) || VoiceLock.Contains(perm)) && PermState(overwrite, perm) != row.Str("before");
                if (wantedNow)
                {
                    overwrite[perm] = StateValue(row.Str("before"));
                    touched.Add(perm);
                }
            }
            if (touched.Count > 0)
            {
                try
                {
                    await channel.SetPermissions(target, overwrite.IsEmpty() ? null : overwrite, "Cinder setup undo");
                }
                catch (HttpError)
                {
                    return null;
                }
                restored.AddRange(touched);
            }
        }
        return restored;
    }

    public async Task<string> RemoveStart(IServer guild)
    {
        var created = Memory.GetState("start_created");
        var channel = StartChannel(guild);
        var line = "no start channel to remove";
        if (channel != null && created == Py.Str(channel.Id))
        {
            try
            {
                await channel.Delete("Cinder setup undo");
                line = Py.F("removed #%s", channel.Name);
            }
            catch (HttpError)
            {
                line = Py.F("could not remove #%s, delete it by hand", channel.Name);
            }
        }
        else if (channel != null)
        {
            await DropVerifyMessage(guild);
            line = Py.F("removed the verify post, kept #%s since setup did not create it", channel.Name);
        }
        foreach (var key in new[] { "verify_channel", "verify_message", "start_created" }) Memory.DropState(key);
        return line;
    }

    public async Task DropVerifyMessage(IServer guild)
    {
        var channelId = Memory.GetState("verify_channel");
        var messageId = Memory.GetState("verify_message");
        var channel = !string.IsNullOrEmpty(channelId) ? guild.GetChannel(Py.ParseInt(channelId)) : null;
        if (channel == null || string.IsNullOrEmpty(messageId)) return;
        try
        {
            var message = await channel.FetchMessage(Py.ParseInt(messageId));
            await message.Delete();
        }
        catch (HttpError)
        {
        }
    }

    public List<IMember> Unverified(IServer guild, IRank role) =>
        guild.Members.Where(m => !m.Bot && m.Id != OwnerId && !m.Roles.Contains(role)).ToList();

    public IEnumerable<List<string>> MentionBatches(IEnumerable<IMember> members)
    {
        var batch = new List<string>();
        var size = 0;
        foreach (var member in members)
        {
            var mention = Py.F("<@%d>", member.Id);
            if (batch.Count > 0 && (batch.Count >= MentionsPerMessage || size + mention.Length + 1 > MessageBudget))
            {
                yield return batch;
                batch = new List<string>();
                size = 0;
            }
            batch.Add(mention);
            size += mention.Length + 1;
        }
        if (batch.Count > 0) yield return batch;
    }

    public bool PingDue(double hours)
    {
        var last = Memory.GetState("last_ping");
        return last == null || Platform.Clock.Time() - Py.ParseFloat(last) >= hours * 3600;
    }

    public void MarkPinged() => Memory.SetState("last_ping", Platform.Clock.Time());

    public async Task<int> PingUnverified(IServer guild)
    {
        if (!Enabled() || !PingsOn()) return 0;
        var channel = StartChannel(guild);
        var role = CrewRole(guild);
        if (channel == null || role == null)
        {
            Print("ping skipped: start channel or crew role missing");
            return 0;
        }
        var sent = 0;
        foreach (var batch in MentionBatches(Unverified(guild, role)))
        {
            try
            {
                await channel.Send(Py.F("%s %s", string.Join(" ", batch), PingText), new Out(DeleteAfter: PingLifetime, Allowed: new MentionRules(true, false, false)));
            }
            catch (HttpError err)
            {
                Print(Py.F("ping skipped: %r", err));
                return sent;
            }
            sent += batch.Count;
        }
        return sent;
    }

    public async Task<(bool Ok, string Text)> Verify(IMember member)
    {
        var guild = member.Guild!;
        var role = CrewRole(guild);
        if (role == null) return (false, "this server isn't set up yet, ask ned");
        if (Memory.HasAnswered(member.Id))
            return await Grant(member, role, "you're all set, your choice is saved. change it with /cinder optin or /cinder optout.");
        try
        {
            await member.Send(Identity.Now.Fill(ConsentText), "ConsentView");
        }
        catch (Forbidden)
        {
            return (false, DmClosed);
        }
        catch (HttpError)
        {
            return (false, "couldn't DM you right now, try again in a bit");
        }
        return await Grant(member, role, "check your DMs, I asked you something quick. you can chat now.");
    }

    public async Task<(bool Ok, string Text)> Grant(IMember member, IRank role, string text)
    {
        if (member.Roles.Contains(role)) return (true, text);
        try
        {
            await member.AddRoles(role, "Cinder verify");
        }
        catch (HttpError)
        {
            return (false, "couldn't give you the role, ask ned");
        }
        return (true, text);
    }

    public string Choose(long userId, bool yes)
    {
        Memory.SetOptin(userId, yes);
        return yes ? YesReply : NoReply;
    }

    public async Task<(bool Ok, string Text)?> OnJoin(IMember member)
    {
        if (member.Bot || !Enabled()) return null;
        return await Verify(member);
    }
}

public sealed class VerifyButton(Gate gate)
{
    public const string Id = "cinder:verify";
    public const string Label = "Verify";

    public Gate Gate { get; } = gate;

    public async Task Press(IInter inter)
    {
        if (inter.Guild == null || inter.Guild.Id != Gate.Config.AllowedGuildId)
        {
            await inter.SendMessage("not here", ephemeral: true);
            return;
        }
        await inter.Defer(ephemeral: true);
        var (_, text) = await Gate.Verify(inter.User!);
        await inter.Followup(text, ephemeral: true);
    }
}

public sealed class ConsentButtons(Gate gate)
{
    public const string YesId = "cinder:yes";
    public const string NoId = "cinder:no";
    public const string YesLabel = "Yes, train on me";
    public const string NoLabel = "No thanks";

    public Gate Gate { get; } = gate;

    public async Task Answer(IInter inter, bool yes)
    {
        var text = Gate.Choose(inter.UserId, yes);
        await inter.EditMessage(text);
    }

    public Task Yes(IInter inter) => Answer(inter, true);

    public Task No(IInter inter) => Answer(inter, false);
}
