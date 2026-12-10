namespace Cinder.Core;

public sealed class SmokeCapture(ISurface? inner, long channel = SmokeTest.SandboxChannel) : ISurface
{
    readonly object gate = new();
    long next = 1;

    public List<string> Sent { get; } = [];

    public void Clear()
    {
        lock (gate) Sent.Clear();
    }

    public List<string> Taken()
    {
        lock (gate) return [.. Sent];
    }

    bool Mine(long channelId) => channelId == channel || inner == null;

    long Take(string text)
    {
        lock (gate)
        {
            Sent.Add(text);
            return next++;
        }
    }

    public Task<long> Send(long channelId, string text, long? replyTo = null) => Mine(channelId) ? Task.FromResult(Take(text)) : inner!.Send(channelId, text, replyTo);

    public Task<long> Say(long channelId, string text) => Mine(channelId) ? Task.FromResult(Take(text)) : inner!.Say(channelId, text);

    public Task<long?> SendStatus(long channelId, string text) => Mine(channelId) ? Task.FromResult<long?>(Take(text)) : inner!.SendStatus(channelId, text);

    public Task EditStatus(long channelId, long messageId, string text) => Mine(channelId) ? Task.CompletedTask : inner!.EditStatus(channelId, messageId, text);

    public Task<long> SendImage(long channelId, byte[] data, string filename, long? replace = null) => Mine(channelId) ? Task.FromResult(Take("[image " + filename + "]")) : inner!.SendImage(channelId, data, filename, replace);

    public Task<bool> RestrictedChannel(long channelId) => Mine(channelId) ? Task.FromResult(false) : inner!.RestrictedChannel(channelId);

    public Task<string> Standing(long userId) => inner?.Standing(userId) ?? Task.FromResult("owner");

    public Task React(long channelId, long messageId, string emoji) => Mine(channelId) ? Task.CompletedTask : inner!.React(channelId, messageId, emoji);

    public Task StartTyping(long channelId) => Mine(channelId) ? Task.CompletedTask : inner!.StartTyping(channelId);

    public Task StopTyping(long channelId) => Mine(channelId) ? Task.CompletedTask : inner!.StopTyping(channelId);

    public Task<long?> VoiceChannelOf(long userId) => inner?.VoiceChannelOf(userId) ?? Task.FromResult<long?>(null);

    public Task SetAvatar(byte[] data) => inner?.SetAvatar(data) ?? Task.CompletedTask;

    public Task<long> OpenDm(long userId) => inner?.OpenDm(userId) ?? Task.FromResult(0L);
}
