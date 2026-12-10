using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class VoiceOverride(Func<JsonObject?> saved, Func<double> clock)
{
    public static readonly (double Pitch, double Tempo, double Length) DefaultVoice = (1.1, 1.04, 0.92);
    public const int Replies = 3;
    public const double Seconds = 90;
    public const double PitchLow = 0.5, PitchHigh = 2.0, SpeedLow = 0.6, SpeedHigh = 1.6;

    double pitch = 1, speed = 1, until;
    int left;

    public bool Active => left > 0 && clock() < until;

    static double Clamp(double v, double low, double high) => Math.Round(Math.Max(low, Math.Min(high, v)), 3);

    public string Set(double? pitchBy, double? speedBy, bool reset)
    {
        if (reset || (pitchBy == null && speedBy == null))
        {
            Reset();
            return "back to my normal voice";
        }
        pitch = Clamp(pitchBy ?? 1, PitchLow, PitchHigh);
        speed = Clamp(speedBy ?? 1, SpeedLow, SpeedHigh);
        left = Replies;
        until = clock() + Seconds;
        return "voice set: " + Describe() + " for the next replies";
    }

    public void Reset()
    {
        pitch = speed = 1;
        left = 0;
    }

    string Describe()
    {
        var parts = new List<string>();
        if (pitch < 0.95) parts.Add("deeper");
        else if (pitch > 1.05) parts.Add("higher");
        if (speed < 0.95) parts.Add("slower");
        else if (speed > 1.05) parts.Add("faster");
        return parts.Count == 0 ? "about normal" : string.Join(", ", parts);
    }

    public JsonObject? Next()
    {
        if (!Active)
        {
            left = 0;
            return null;
        }
        left--;
        var basis = saved();
        double Base(string key, double fallback) => basis?[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;
        return new JsonObject
        {
            ["pitch"] = Clamp(Base("pitch", DefaultVoice.Pitch) * pitch, 0.5, 2.0),
            ["tempo"] = Clamp(Base("tempo", DefaultVoice.Tempo) * speed, 0.5, 2.0),
            ["length"] = Clamp(Base("length", DefaultVoice.Length), 0.5, 2.0),
        };
    }
}
