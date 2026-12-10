using System.Text;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public static class SteamGuard
{
    static readonly Regex LoginTitle = new(@"^(sign\s*in to your account|sign\s*in\s*-\s*microsoft|microsoft account|log\s*in to roblox|sign\s*in to steam|steam\s*guard|steam\s*[-:]\s*(sign|log)\s*in|steam\s*login|log\s*in to steam|enter (your )?(steam guard )?code|steam\s*sign\s*in)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public const string Refusal = "a steam login window is open, so I'm not looking at or typing on the screen until that's done";

    public static double Until { get; set; }

    public static Func<double>? Clock { get; set; }

    public static Func<bool>? Control { get; set; }

    public static bool ControlOn => Control?.Invoke() == true;

    public static bool IsOpen => ControlOn || (Until > 0 && Clock != null && Clock() < Until);

    public static Func<Task<bool>>? Up { get; set; }

    public static bool IsLoginTitle(string title) => LoginTitle.IsMatch(Py.Strip(title));

    public static bool IsLoginOpen(double now) => now < Until;

    public static async Task<string?> Blocked()
    {
        if (ControlOn) return RemoteControl.Refusal;
        if (Up == null) return null;
        try
        {
            return await Up() ? Refusal : null;
        }
        catch (DesktopError)
        {
            return null;
        }
    }
}

public sealed partial class Steam
{
    static readonly Regex UserName = new(@"^[A-Za-z0-9_.@-]{2,64}$", RegexOptions.Compiled);
    static readonly Regex GuardCode = new(@"^[A-Za-z0-9]{5}$", RegexOptions.Compiled);
    public const double LoginWindowSeconds = 600;
    public static readonly HashSet<string> OwnerKeys = ["Return", "Tab", "Escape", "BackSpace", "space"];

    public void ArmGuard() =>
        SteamGuard.Up = async () => SteamGuard.IsLoginOpen(Now()) || (await WindowTitles()).Any(SteamGuard.IsLoginTitle);

    async Task Send(string text)
    {
        var (code, _, _) = await Desktop.Runner.RunWithInput(["xdotool", "type", "--delay", "40", "--clearmodifiers", "--file", "-"], Encoding.UTF8.GetBytes(text), 30);
        if (code != 0) throw new DesktopError("couldn't type into the window");
    }

    public async Task<string> Login(string user, string password, string guard)
    {
        if (!UserName.IsMatch(user ?? "")) throw new ValueError("the username looks wrong");
        if (string.IsNullOrEmpty(password) || password.Length > 256 || password.Any(char.IsControl)) throw new ValueError("the password looks wrong");
        guard = Py.Strip(guard ?? "");
        if (guard.Length > 0 && !GuardCode.IsMatch(guard)) throw new ValueError("a steam guard code is 5 letters or numbers");
        SteamGuard.Until = Now() + LoginWindowSeconds;
        var status = await Status();
        if (status.LoggedIn)
        {
            SteamGuard.Until = 0;
            return "steam is already logged in";
        }
        if (!status.Up) await StartClient(true);
        Row? win = null;
        for (var i = 0; i < 30 && win == null; i++)
        {
            await sleep(3);
            try
            {
                win = (await Desktop.WindowList()).FirstOrDefault(w => SteamGuard.IsLoginTitle(w.Str("title")));
            }
            catch (DesktopError)
            {
            }
        }
        if (win == null) throw new ValueError("no steam login window showed up, look at the screen");
        await Desktop.Wm("-i", "-a", win.Str("id"));
        await sleep(1);
        await Desktop.Xdo(["key", "ctrl+a"]);
        await Send(user);
        await Desktop.Xdo(["key", "Tab"]);
        await Send(password);
        await Desktop.Xdo(["key", "Return"]);
        if (guard.Length > 0)
        {
            await sleep(6);
            await Send(guard);
            await Desktop.Xdo(["key", "Return"]);
        }
        for (var i = 0; i < 15; i++)
        {
            await sleep(4);
            var now = await Status();
            if (now.LoggedIn)
            {
                SteamGuard.Until = 0;
                return Py.F("logged in%s", now.Account.Length > 0 ? " as " + now.Account : "");
            }
        }
        return "typed it in but steam isn't logged in yet: it probably wants a steam guard code or phone approval. approve it on the phone or send the code, then check the screen";
    }

    public async Task<string> OwnerType(string text, bool enter)
    {
        if (string.IsNullOrEmpty(text) && !enter) throw new ValueError("nothing to type");
        if (text.Length > 200 || text.Any(char.IsControl)) throw new ValueError("too long or has odd characters");
        SteamGuard.Until = Math.Max(SteamGuard.Until, Now() + LoginWindowSeconds);
        if (text.Length > 0) await Send(text);
        if (enter) await Desktop.Xdo(["key", "Return"]);
        return "sent it to her screen";
    }

    public async Task<string> OwnerKey(string key)
    {
        if (!OwnerKeys.Contains(key)) throw new ValueError("only Return, Tab, Escape, BackSpace and space");
        SteamGuard.Until = Math.Max(SteamGuard.Until, Now() + LoginWindowSeconds);
        await Desktop.Xdo(["key", key]);
        return "sent " + key;
    }

    public Task<byte[]> OwnerShot() => Desktop.Shot();

    public void EndLogin() => SteamGuard.Until = 0;
}
