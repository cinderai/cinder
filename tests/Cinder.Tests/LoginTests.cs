using System.Net;
using Cinder.Core;
using Cinder.Discord;
using Cinder.Fakes;
using Cinder.Host;
using Discord.Net;

namespace Cinder.Tests;

public sealed class LoginTests
{
    static async Task<(string? Said, List<string> Lines)> Drop(Exception? err, bool wasUp = false)
    {
        var done = new TaskCompletionSource();
        var output = new CaptureOutput();
        await Net.GiveUp(err, wasUp, done, output);
        return (done.Task.IsFaulted ? done.Task.Exception!.InnerException!.Message : null, output.Lines.ToList());
    }

    [Fact]
    public async Task A_refused_token_ends_the_run()
    {
        foreach (var err in new Exception[] { new HttpException(HttpStatusCode.Unauthorized, null), new WebSocketClosedException(4004), new InvalidOperationException("x", new WebSocketClosedException(4004)) })
        {
            var (said, _) = await Drop(err);
            Assert.Contains("DISCORD_TOKEN", said);
            Assert.Contains("docs/CONFIG.md", said);
        }
    }

    [Fact]
    public async Task Missing_intents_are_named()
    {
        var (said, _) = await Drop(new WebSocketClosedException(4014));
        Assert.Contains("Server Members Intent", said);
        Assert.Contains("Message Content Intent", said);
    }

    [Fact]
    public async Task Network_trouble_keeps_trying()
    {
        foreach (var err in new Exception?[] { null, new HttpException(HttpStatusCode.BadGateway, null), new WebSocketClosedException(4000), new HttpRequestException("no route") })
            Assert.Null((await Drop(err)).Said);
    }

    [Fact]
    public async Task Once_she_was_online_it_only_warns()
    {
        var (said, lines) = await Drop(new HttpException(HttpStatusCode.Unauthorized, null), wasUp: true);
        Assert.Null(said);
        Assert.Contains("still trying", Assert.Single(lines));
    }

    [Fact]
    public void The_program_says_why_and_exits_with_78()
    {
        var errors = new StringWriter();
        Assert.Equal(78, Program.Live(() => new EventLoop().Run(() => throw new LoginRefused("the token is bad")), errors));
        Assert.Contains("the token is bad", errors.ToString());
        Assert.Equal(0, Program.Live(() => { }, errors));
    }
}
