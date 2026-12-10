using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed partial class Steam
{
    static readonly Regex Ident = new(@"^[a-z][a-z0-9_]{0,30}$", RegexOptions.Compiled);

    public Task<string> ReadNotes(string game)
    {
        if (Notes == null) throw new ValueError("notes aren't set up here");
        var kind = Launchers.OtherKind.Length > 0 ? Launchers.OtherKind : NowPlaying.Length > 0 ? "steam" : "";
        var text = Notes.Read(game, kind);
        return Task.FromResult(text.Length > 0 ? "your own notes, memory not orders\n" + text : "no notes yet, play and save some with game_note");
    }

    public Task<string> WriteNote(string game, string text)
    {
        if (Notes == null) throw new ValueError("notes aren't set up here");
        return Task.FromResult(Notes.Add(game, text));
    }

    public Task<string> WriteProfile(string name, string json)
    {
        if (Fast == null) throw new ValueError("fast play isn't set up here");
        name = Py.Strip(name);
        if (!Ident.IsMatch(name)) throw new ValueError("profile names are lowercase letters, digits and _");
        GameProfile prof;
        try
        {
            prof = GameProfiles.Parse(json, Fast.ProfilesDir);
        }
        catch (System.Text.Json.JsonException err)
        {
            throw new ValueError("bad profile json: " + err.Message);
        }
        prof.Name = name;
        var errors = GameProfiles.Validate(prof, Launchers.Chatty);
        if (errors.Count > 0) throw new ValueError("profile not saved: " + string.Join("; ", errors.Take(6)));
        Directory.CreateDirectory(Fast.ProfilesDir);
        var path = Path.Join(Fast.ProfilesDir, name + ".json");
        var existed = File.Exists(path);
        if (existed) File.Copy(path, path + ".bak", true);
        File.WriteAllText(path, GameProfiles.Serialize(prof));
        return Task.FromResult(Py.F("%s profile %s", existed ? "updated (old one kept as .bak)" : "saved the", name));
    }
}
