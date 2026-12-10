using Cinder.Core;
using Cinder.Discord;
using static Cinder.Tests.ToolKit;

namespace Cinder.Tests;

public class GateTests : IDisposable
{
    readonly Memory memory = new(":memory:");

    public void Dispose() => memory.Dispose();

    static FakeChan StartOf(FakeGuild guild) => guild.Text.First(c => c.Name == "start-here");

    (Gate, FakeGuild) Build()
    {
        var guild = new FakeGuild([new FakeChan(10, "general"), new FakeChan(11, "rules"), new FakeChan(12, "locked", canManage: false)], [new FakeChan(20, "vc")]);
        var gate = new Gate(memory, new Config { OwnerId = 5, AllowedGuildId = 1 }, Platform());
        return (gate, guild);
    }

    [Fact]
    public void Setup_locks()
    {
        var (gate, guild) = Build();
        var report = Run(gate.Setup(guild));
        var role = gate.CrewRole(guild)!;
        var general = guild.Text[0];
        Assert.False(general.Overwrites[1]["send_messages"]);
        Assert.True(general.Overwrites[role.Id]["send_messages"]);
        Assert.False(guild.Voice[0].Overwrites[1]["speak"]);
        Assert.Empty(guild.Text[2].Overwrites);
        Assert.Contains("skipped", report);
        Assert.Contains("locked", report);
        Assert.Contains(role, guild.Me.Roles);
        Assert.Contains(role, guild.Owner!.Roles);
    }

    [Fact]
    public void Setup_twice()
    {
        var (gate, guild) = Build();
        Run(gate.Setup(guild));
        var rows = Py.JsonDumps(memory.GateChanges());
        var start = StartOf(guild);
        var sent = start.Sent.Count;
        var report = Run(gate.Setup(guild));
        Assert.Contains("nothing changed", report);
        Assert.Equal(rows, Py.JsonDumps(memory.GateChanges()));
        Assert.Equal(sent, start.Sent.Count);
        Assert.Equal(1, guild.Text.Count(c => c.Name == "start-here"));
        Assert.Equal(1, guild.Roles.Count(r => r.Name == Gate.RoleName));
    }

    [Fact]
    public void Undo()
    {
        var (gate, guild) = Build();
        var general = guild.Text[0];
        general.Overwrites[1] = Overwrite.Of(("add_reactions", true), ("view_channel", true));
        Run(gate.Setup(guild));
        Assert.False(general.Overwrites[1]["add_reactions"]);
        Run(gate.Undo(guild));
        Assert.True(general.Overwrites[1]["add_reactions"]);
        Assert.True(general.Overwrites[1]["view_channel"]);
        Assert.Null(general.Overwrites[1]["send_messages"]);
        Assert.Empty(guild.Text[1].Overwrites);
        Assert.Empty(guild.Voice[0].Overwrites);
        Assert.Empty(memory.GateChanges());
        Assert.False(gate.Enabled());
        Assert.DoesNotContain(gate.CrewRole(guild), guild.Me.Roles);
    }

    [Fact]
    public void Dm_ok()
    {
        var (gate, guild) = Build();
        Run(gate.Setup(guild));
        var member = guild.Join(new FakeMember(7));
        var (ok, _) = Run(gate.Verify(member));
        Assert.True(ok);
        Assert.Contains(gate.CrewRole(guild), member.Roles);
        Assert.Equal(Gate.ConsentText, member.Dms[0].Text);
        Assert.DoesNotContain("never logged", Gate.ConsentText);
    }

    [Fact]
    public void Dm_forbidden()
    {
        var (gate, guild) = Build();
        Run(gate.Setup(guild));
        var member = guild.Join(new FakeMember(7, dmError: DiscordKit.Forbidden()));
        var (ok, text) = Run(gate.Verify(member));
        Assert.True(!ok && text == Gate.DmClosed);
        Assert.Empty(member.Roles);
    }

    [Fact]
    public void Join()
    {
        var (gate, guild) = Build();
        Assert.Null(Run(gate.OnJoin(guild.Join(new FakeMember(8)))));
        Run(gate.Setup(guild));
        var good = guild.Join(new FakeMember(7));
        var bad = guild.Join(new FakeMember(9, dmError: DiscordKit.Forbidden()));
        Run(gate.OnJoin(good));
        Run(gate.OnJoin(bad));
        Assert.Contains(gate.CrewRole(guild), good.Roles);
        Assert.Empty(bad.Roles);
        Run(gate.OnJoin(guild.Join(new FakeMember(10, bot: true))));
    }

    [Fact]
    public void Choose()
    {
        var (gate, _) = Build();
        Assert.False(memory.HasAnswered(7));
        gate.Choose(7, true);
        gate.Choose(8, false);
        Assert.True(memory.IsOptedIn(7) && !memory.IsOptedIn(8));
        Assert.True(memory.HasAnswered(7) && memory.HasAnswered(8));
    }

    [Fact]
    public void No_not_asked_again()
    {
        var (gate, guild) = Build();
        Run(gate.Setup(guild));
        var member = guild.Join(new FakeMember(8));
        Run(gate.Verify(member));
        gate.Choose(8, false);
        var again = guild.Join(new FakeMember(8, dmError: DiscordKit.Forbidden()));
        again.Guild = guild;
        again.RoleList = [];
        var (ok, _) = Run(gate.Verify(again));
        Assert.True(ok && again.Dms.Count == 0);
        Assert.Contains(gate.CrewRole(guild), again.Roles);
    }

    [Fact]
    public void Optout_logs()
    {
        memory.LogMessage(10, 7, "mia", "hello there");
        memory.LogMessage(10, 8, "joe", "hi");
        memory.LogMessage(10, 99, "Cinder", "yo", isBot: true);
        memory.SetOptin(7, true);
        Assert.Equal(1, memory.ForgetUser(7));
        Assert.Equal(2, memory.Count("messages"));
        Assert.False(memory.IsOptedIn(7));
        Assert.Empty(memory.Search("hello"));
    }

    [Fact]
    public void Start_channel()
    {
        var (gate, guild) = Build();
        Run(gate.Setup(guild));
        var start = StartOf(guild);
        Assert.Equal(0, start.Position);
        Assert.False(start.Overwrites[1]["send_messages"]);
        Assert.True(start.Overwrites[1]["view_channel"]);
        Assert.True(start.Overwrites[99]["send_messages"]);
        Assert.True(start.Overwrites[5]["send_messages"]);
        Assert.True(start.Sent.Count == 1 && start.Pinned.SequenceEqual([1]));
        Assert.True(start.Sent[0]!.Contains("Privacy Settings") && start.Sent[0]!.Contains("Verify"));
        Assert.DoesNotContain(gate.CrewRole(guild)!.Id, start.Overwrites.Keys);
    }

    [Fact]
    public void Undo_start_channel()
    {
        var (gate, guild) = Build();
        Run(gate.Setup(guild));
        var start = StartOf(guild);
        Run(gate.Undo(guild));
        Assert.True(start.Deleted);
        Assert.Null(memory.GetState("start_created"));
        Assert.False(gate.Enabled());
    }

    [Fact]
    public void Undo_keeps_old_start()
    {
        var (gate, guild) = Build();
        var mine = new FakeChan(77, "start-here") { Position = 0 };
        guild.Text.Add(mine);
        Run(gate.Setup(guild));
        Assert.NotEmpty(mine.Sent);
        Run(gate.Undo(guild));
        Assert.False(mine.Deleted);
    }

    (Gate, FakeGuild, List<FakeMember>) Ready(int count)
    {
        var (gate, guild) = Build();
        Run(gate.Setup(guild));
        var members = Enumerable.Range(0, count).Select(i => guild.Join(new FakeMember(1000 + i))).ToList();
        return (gate, guild, members);
    }

    [Fact]
    public void Ping_unverified()
    {
        var (gate, guild, members) = Ready(3);
        members[0].RoleList.Add(gate.CrewRole(guild)!);
        guild.Join(new FakeMember(2000, bot: true));
        var start = StartOf(guild);
        var before = start.Sent.Count;
        Assert.Equal(2, Run(gate.PingUnverified(guild)));
        var text = start.Sent[before]!;
        Assert.True(text.Contains("<@1001>") && text.Contains("<@1002>"));
        Assert.True(!text.Contains("<@1000>") && !text.Contains("<@5>") && !text.Contains("<@99>") && !text.Contains("<@2000>"));
    }

    [Fact]
    public void Ping_deleted()
    {
        var (gate, guild, _) = Ready(1);
        var start = StartOf(guild);
        Run(gate.PingUnverified(guild));
        Assert.True(start.Lifetimes[^1] is { } life && 0 < life && life <= 10);
    }

    [Fact]
    public void Ping_split()
    {
        var (gate, guild, _) = Ready(200);
        var start = StartOf(guild);
        var before = start.Sent.Count;
        Assert.Equal(200, Run(gate.PingUnverified(guild)));
        var parts = start.Sent.Skip(before).ToList();
        Assert.Equal(3, parts.Count);
        Assert.All(parts, p => Assert.True(Count(p!, "<@") <= 90 && Py.Len(p!) <= 2000));
    }

    static int Count(string s, string sub) => (s.Length - s.Replace(sub, "").Length) / sub.Length;

    [Fact]
    public void Pings_off()
    {
        var (gate, guild, _) = Ready(3);
        var start = StartOf(guild);
        var before = start.Sent.Count;
        Assert.True(gate.PingsOn());
        gate.SetPings(false);
        Assert.Equal(0, Run(gate.PingUnverified(guild)));
        Assert.Equal(before, start.Sent.Count);
        gate.SetPings(true);
        Assert.Equal(3, Run(gate.PingUnverified(guild)));
    }

    [Fact]
    public void Ping_failures()
    {
        var (gate, guild, _) = Ready(2);
        var start = StartOf(guild);
        start.FailSend = DiscordKit.Forbidden();
        Assert.Equal(0, Run(gate.PingUnverified(guild)));
        guild.Text.Remove(start);
        Assert.Equal(0, Run(gate.PingUnverified(guild)));
    }
}
