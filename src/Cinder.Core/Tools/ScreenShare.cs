using System.Text.Json.Nodes;

namespace Cinder.Core;

public interface IShareStage
{
    bool Enabled { get; }

    bool OwnerOn { get; }

    bool HerOn { get; }

    bool InVoice { get; }

    int Viewers { get; }

    string SetLive(bool on);

    void SetScreen(bool on);

    void SetEnabled(bool on);

    string StreamMode => "off";

    bool StreamBlocked(string windowLine) => false;
}

public enum ShareMove
{
    Missing,
    ActivityOff,
    OwnerOff,
    NeedsVoice,
    Live,
}

public static class ScreenShare
{
    const string end = @"(?:\s+(?:pls|plz|please|now|rn|again|real\s+quick|for\s+(?:us|me)|with\s+(?:us|me)|on\s+(?:discord|here|vc))\b|,?\s+cinder\b|\s*[.!?]*\s*$)";
    const string yours = @"(?:your|ur)\s+(?:(?:computer|pc)\s+)?(?:screen|desktop|pc|computer)\b";

    public static readonly PyRegex Ask = Py.Re(CinderCore.Lead + @"(?:(?:share|stream|show(?:\s+(?:me|us))?)\s+" + yours
        + @"|show\s+(?:me|us)\s+what(?:'?s|\s+is|\s+(?:you'?re|ur|you\s+are)\s+doing)\s+on\s+" + yours
        + @"|screen\s*-?\s*(?:share|chair|chare|shear|sher)\w*(?:\s+" + yours + ")?" + end
        + @"|go\s+live" + end
        + @"|stream" + end + ")", PyReFlags.I);

    public static readonly PyRegex Offer = Py.Re(@"\b(?:screen\s*-?\s*(?:shar|chair|chare|shear|sher)\w*|(?:share|stream|show)\s+(?:me\s+|us\s+)?(?:your|ur)\s+\w+|go(?:ing)?\s+live|(?:you|u)\s+stream\w*|stream\s+(?:for|to)\s+(?:us|me)|(?:you|u)\s+doing\s+on\s+(?:your|ur)\s+(?:computer|pc|desktop|screen)|activity)\b", PyReFlags.I);

    public const string Where = "open the Cinder Activity from the voice channel's activity button (the rocket icon) and pick the Screen tab";
    public const string OwnerScreenHint = "/cinder activity screen on, or the Screen button on the dashboard's Activity card";
    public const string OwnerActivityHint = "/cinder activity on, or the Activity button on the dashboard's Activity card";

    public static readonly JsonObject Spec = new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = "stage_screen",
            ["description"] = "Show your desktop live in the Cinder Activity, so people in voice can watch it from the voice channel's activity button (Screen tab). on false hides it again. Use it when someone wants you to share your screen, stream or go live. Private windows get blanked for you.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["on"] = new JsonObject { ["type"] = "boolean", ["default"] = true } },
                ["required"] = new JsonArray(),
            },
        },
    };

    public static IShareStage? Stage { get; set; }

    public static ShareMove Decide(IShareStage? stage, bool askerInVoice)
    {
        if (stage == null) return ShareMove.Missing;
        if (!stage.Enabled) return ShareMove.ActivityOff;
        if (!stage.OwnerOn) return ShareMove.OwnerOff;
        if (!stage.InVoice && stage.Viewers == 0 && !askerInVoice) return ShareMove.NeedsVoice;
        return ShareMove.Live;
    }

    public static string Toggle(IShareStage? stage, bool on)
    {
        if (stage == null) return "the activity isn't running right now";
        if (!on) return stage.SetLive(false);
        if (!stage.Enabled) return "ned has the Cinder Activity turned off right now, only ned can turn it back on";
        if (!stage.OwnerOn) return "ned has the activity screen switch off right now, only ned can turn that on";
        stage.SetLive(true);
        return "your desktop is live in the Cinder Activity now, people " + Where;
    }

    public static string Note(ShareMove move, string who, bool owner)
    {
        const string never = " Never say you can't stream or that bots can't go live.";
        return move switch
        {
            ShareMove.Live => Py.F("You just turned your screen on in the Cinder Activity for real and it's live now. Tell %s to %s to watch it. Keep it short.%s", who, Where, never),
            ShareMove.NeedsVoice => Py.F("Your screen can be watched in the Cinder Activity, which runs inside a voice channel, but nobody is in voice right now so it isn't on yet. Tell %s to hop in a voice channel and %s, and offer to join them there.%s", who, Where, never),
            ShareMove.OwnerOff => Py.F("Your screen in the Cinder Activity is switched off by ned right now, and only ned can turn that master switch on. Tell %s that in a few words.%s", who, never)
                + (owner ? Py.F(" This is ned asking, so tell him he can turn it on with %s, then ask you again.", OwnerScreenHint) : ""),
            ShareMove.ActivityOff => Py.F("ned has the whole Cinder Activity turned off right now, and only ned can turn it on. Tell %s that in a few words.%s", who, never)
                + (owner ? Py.F(" This is ned asking, so tell him he can turn it on with %s and the screen with %s, then ask you again.", OwnerActivityHint, OwnerScreenHint) : ""),
            _ => "",
        };
    }

    public static async Task<string?> Request(IShareStage? stage, string who, bool owner, Func<Task<bool>> askerInVoice)
    {
        if (stage == null) return null;
        var move = Decide(stage, stage.Enabled && stage.OwnerOn && !stage.InVoice && stage.Viewers == 0 && await askerInVoice());
        if (move == ShareMove.Live) stage.SetLive(true);
        return Note(move, who, owner);
    }

    public static string Command(IShareStage? stage, bool owner, string mode)
    {
        if (!owner) return "owner only sorry";
        if (stage == null) return "the activity isn't running right now";
        if (mode == "status")
            return Py.F("activity %s, ned's screen switch %s, her screen %s, %d watching", stage.Enabled ? "on" : "off", stage.OwnerOn ? "on" : "off", stage.HerOn ? "live" : "hidden", stage.Viewers);
        switch (mode)
        {
            case "on" or "off":
                stage.SetEnabled(mode == "on");
                return Py.F("activity %s", mode);
            case "screen on" or "screen off":
                stage.SetScreen(mode == "screen on");
                return Py.F("activity screen switch %s%s", mode[7..], mode == "screen on" && !stage.Enabled ? " (the activity itself is still off, /cinder activity on)" : "");
            default:
                return "say on, off, screen on, screen off or status";
        }
    }
}
