namespace Cinder.Core;

public sealed class Dress(Memory memory, ILive? live, IAccount? account, IFileSystem files, string maintenance, Action<string> log)
{
    public const string Name = "Cinder [Training]";
    public const string Status = "training, cant do anything rn";
    public const string Refusal = "i'm training right now, can't change my status until it's done";
    const string On = "train_dress";
    const string Nick = "train_nick";
    const string Maint = "train_maint";

    public bool Active => IsOn(memory);

    public static bool IsOn(Memory memory) => memory.GetState(On) == "1";

    public async Task Put()
    {
        if (Active) return;
        string? current = null;
        try
        {
            if (live != null) current = await live.MyNick();
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            log("training: couldn't read her nickname: " + Errs.Repr(err));
        }
        memory.SetState(Nick, current == Name ? "" : current ?? "");
        memory.SetState(On, "1");
        if (!files.Exists(maintenance))
        {
            try
            {
                files.WriteText(maintenance, "training\n");
                memory.SetState(Maint, "1");
            }
            catch (Exception err) when (err is IOException or UnauthorizedAccessException)
            {
                log("training: couldn't write the maintenance flag: " + Errs.Repr(err));
            }
        }
        if (live != null) await Rename(Name, "training");
        if (account != null) await Show("custom", Status);
    }

    public async Task Restore()
    {
        if (!Active) return;
        var left = false;
        if (live != null) left = await Rename(Py.Truthy(memory.GetState(Nick)) ? memory.GetState(Nick) : null, "restoring");
        if (memory.GetState(Maint) == "1")
        {
            try
            {
                if (files.Exists(maintenance)) files.Delete(maintenance);
                memory.DropState(Maint);
            }
            catch (Exception err) when (err is IOException or UnauthorizedAccessException)
            {
                log("training: couldn't remove the maintenance flag: " + Errs.Repr(err));
                left = true;
            }
        }
        if (account != null)
        {
            var kind = memory.GetState("status_kind");
            var text = memory.GetState("status_text");
            var saved = !string.IsNullOrEmpty(kind) && !string.IsNullOrEmpty(text);
            await Show(saved ? kind! : "none", saved ? text! : "");
        }
        if (left) return;
        memory.DropState(On);
        memory.DropState(Nick);
    }

    async Task<bool> Rename(string? nick, string what)
    {
        try
        {
            if (!await live!.SetMyNick(nick)) log(Py.F("training: couldn't change her nickname (%s), she needs the Change Nickname permission", what));
            return false;
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            log(Py.F("training: changing her nickname (%s) failed: %s", what, Errs.Repr(err)));
            return true;
        }
    }

    async Task Show(string kind, string text)
    {
        try
        {
            await account!.Presence(kind, text);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            log("training: changing her status failed: " + Errs.Repr(err));
        }
    }
}
