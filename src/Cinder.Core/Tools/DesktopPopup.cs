namespace Cinder.Core;

public partial class Desktop
{
    public const string CoveredAsk = "Is a popup, dialog, ad, news card or overlay covering the game or screen so you cannot use it? Reply with ONLY JSON like {\"popup\":true} or {\"popup\":false}.";

    public static bool? ParseCovered(string reply)
    {
        var low = reply.ToLowerInvariant();
        if (System.Text.RegularExpressions.Regex.IsMatch(low, "\"popup\"\\s*:\\s*true")) return true;
        if (System.Text.RegularExpressions.Regex.IsMatch(low, "\"popup\"\\s*:\\s*false")) return false;
        if (System.Text.RegularExpressions.Regex.IsMatch(low, @"\byes\b")) return true;
        if (System.Text.RegularExpressions.Regex.IsMatch(low, @"\bno\b")) return false;
        return null;
    }

    public PopupDeps PopupDeps() => new()
    {
        Capture = Capture,
        Click = (x, y) => Press(x, y),
        Escape = () => Xdo(["key", "Escape"]),
        Size = ScreenSize,
        Sleep = sleep,
        Covered = Locate == null ? null : async png =>
        {
            var (sw, sh) = await ScreenSize();
            var (jpeg, _, _) = Prepare(png, sw, sh);
            try
            {
                return ParseCovered(await Locate(jpeg, CoveredAsk));
            }
            catch (Exception err) when (err is PyError or HttpRequestException or TaskCanceledException)
            {
                return null;
            }
        },
        Locate = Locate == null ? null : FindSpot,
    };

    public async Task<PopupResult> ClosePopup()
    {
        if (SteamGuard.ControlOn) return new PopupResult(false, RemoteControl.Refusal, 0);
        return await Popups.Close(PopupDeps(), () => SteamGuard.ControlOn);
    }

    public async Task<PopupResult> ClosePopupIfCard()
    {
        if (SteamGuard.ControlOn) return new PopupResult(false, RemoteControl.Refusal, 0);
        var (png, _) = await Capture();
        if (Popups.FindCard(png) == null) return new PopupResult(false, "no card", 0);
        return await Popups.Close(PopupDeps(), () => SteamGuard.ControlOn);
    }

    public async Task<string?> ClosePopupTool(RunContext ctx)
    {
        var refused = Gate(ctx, "desktop_close_popup", "");
        if (!string.IsNullOrEmpty(refused)) return refused;
        if (await SteamGuard.Blocked() is { } login) return login;
        var r = await ClosePopup();
        return Py.F("%s (%d tries)", r.Say, r.Attempts);
    }
}
