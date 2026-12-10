using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed class GameNotes(string dir)
{
    public const int MaxNotes = 40;
    public const int MaxLen = 240;
    static readonly Regex Junk = new(@"[^a-z0-9]+", RegexOptions.Compiled);
    static readonly Regex Space = new(@"\s+", RegexOptions.Compiled);

    public string Dir { get; } = dir;

    public static string Slug(string game)
    {
        var s = Junk.Replace(game.ToLowerInvariant(), "_").Trim('_');
        if (s.Length == 0) throw new ValueError("which game are the notes for?");
        return s.Length > 40 ? s[..40].TrimEnd('_') : s;
    }

    string PathOf(string game) => Path.Join(Dir, Slug(game) + ".txt");

    public List<string> Saved(string game)
    {
        var path = PathOf(game);
        return File.Exists(path) ? File.ReadAllLines(path).Where(l => l.Length > 0).ToList() : [];
    }

    public string Add(string game, string text)
    {
        var note = Space.Replace(text, " ").Trim();
        if (note.Length == 0) throw new ValueError("write what you learned");
        if (note.Length > MaxLen) note = note[..MaxLen];
        if (Desktop.Secrets.Search(note) != null) throw new ValueError("that looks like a secret, not saving it");
        var notes = Saved(game);
        if (notes.Any(n => string.Equals(n, note, StringComparison.OrdinalIgnoreCase))) return "I already have that note";
        notes.Add(note);
        if (notes.Count > MaxNotes) notes = notes.Skip(notes.Count - MaxNotes).ToList();
        Directory.CreateDirectory(Dir);
        File.WriteAllLines(PathOf(game), notes);
        return Py.F("saved a note about %s (%d now)", game, notes.Count);
    }

    public string Read(string game, string kind = "")
    {
        var lines = new List<string>();
        var seeds = GameSeeds.For(Slug(game), kind);
        if (seeds.Count > 0) lines.Add("starter tips:\n- " + string.Join("\n- ", seeds));
        var saved = Saved(game);
        if (saved.Count > 0) lines.Add("what I learned myself:\n- " + string.Join("\n- ", saved));
        return string.Join("\n", lines);
    }
}

public static class GameSeeds
{
    static readonly string[] Generic =
    [
        "read the screen first, find the menu or goal text, then do one thing at a time and check it worked",
        "if nothing changes after a click, the click missed: click the button's text or find it by description instead of guessing",
        "Escape usually opens or closes the menu, scroll lists to see more, never type passwords or turn chat on",
    ];

    static readonly string[] Popup =
    [
        "if a popup, news card, ad, daily reward, tutorial or rate-us box covers the game, close it first (desktop_close_popup, its small X, Not now, Skip or Escape), never click Sign Up, Buy, Premium, Get, Allow or Enable",
    ];

    static readonly string[] Rivals =
    [
        "Rivals: a shooter, close the news or event popup before queuing, pick a mode from the lobby, aim with the mouse, left click shoots, R reloads, number keys switch weapons",
    ];

    static readonly string[] Roblox =
    [
        "Sober shows Roblox home with a search bar on top: use desktop_search with the game name, then click the game's tile",
        "after a game tile, a Play button joins: use roblox_join to click through loading and decline popups",
        "decline or close popups asking for chat, voice, age checks or camera, never enable them, and never type into game chat",
        "move with W A S D, jump with space, camera with right mouse drag, E or F usually interact, Escape opens the Roblox menu",
    ];

    static readonly string[] DressToImpress =
    [
        "Dress to Impress: a round shows a THEME at the top, then a dress-up timer runs (a few minutes), then a runway walk where others score you, then results",
        "while dressing: open the closet categories (tops, bottoms, shoes, hair, accessories, makeup) from the menu, click items to wear them, match the theme",
        "when the timer is nearly out make sure you wear a full outfit, finish early if there is a Done or Ready button, then you walk the runway",
        "on the runway stay on the stage and wait, as a judge look for the star or rating buttons and give fair scores, results show at the end",
        "Dress to Impress shows a big OUR NEXT BIG UPDATE news popup first: close it with the small round X at the card's top-right corner, never press its big Sign Up button",
        "the dress-up screen has the outfit categories on the sides and the timer on top, so close any popup before you look for clothes",
        "I haven't played this one much yet, so check what is actually on screen and save notes about the real button names",
    ];

    static readonly string[] Obby =
    [
        "obby: walk forward with W, jump with space just before an edge, look at the next platform before jumping, checkpoints save progress",
        "if you fall, you respawn at the last checkpoint, so go slower on hard jumps and re-aim the camera with a small mouse move",
    ];

    static readonly string[] Tycoon =
    [
        "tycoon: stand on a free plot's claim pad first, then walk onto the glowing buttons to buy droppers and upgrades, collect cash from the collector",
        "buy the cheapest button that adds income first, then keep reinvesting, don't spend real money or Robux, skip any shop or gamepass popup",
    ];

    static readonly string[] Minecraft =
    [
        "minecraft: WASD walk, space jump, left click mines or hits, right click uses or places, E opens the inventory, number keys pick hotbar slots",
        "punch trees for logs, craft planks then a crafting table, then a wooden pickaxe, eat when hungry, build a shelter before night",
        "never use chat or slash commands",
    ];

    static readonly string[] Steam =
    [
        "steam game menus: the main menu has Play or New Game, Options and Quit, use Escape to go back, choose Play first",
        "if the game shows a launcher or settings popup click Play or Launch, accept default graphics settings, skip tutorials only when asked",
    ];

    public static List<string> For(string slug, string kind = "")
    {
        var list = new List<string>(Popup);
        var roblox = kind == "roblox" || slug.Contains("roblox") || slug.Contains("rivals") || slug.Contains("dress") || slug.Contains("obby") || slug.Contains("tycoon");
        if (roblox) list.AddRange(Roblox);
        if (slug.Contains("dress") || slug == "dti") list.AddRange(DressToImpress);
        if (slug.Contains("rivals")) list.AddRange(Rivals);
        if (slug.Contains("obby")) list.AddRange(Obby);
        if (slug.Contains("tycoon")) list.AddRange(Tycoon);
        if (kind == "minecraft" || slug.Contains("minecraft")) list.AddRange(Minecraft);
        if (kind == "steam") list.AddRange(Steam);
        if (list.Count == Popup.Length || kind.Length == 0) list.AddRange(Generic);
        return list.Distinct().ToList();
    }
}
