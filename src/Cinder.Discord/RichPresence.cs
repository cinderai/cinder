using System.Reflection;

namespace Cinder.Discord;

public static class RichPresence
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static MethodInfo? Sender(out PropertyInfo? api)
    {
        api = typeof(DiscordSocketClient).GetProperties(Any).FirstOrDefault(p => p.Name == "ApiClient" && p.PropertyType.Name == "DiscordSocketApiClient");
        return api?.PropertyType.GetMethod("SendPresenceUpdateAsync", Any);
    }

    static object? Convert(Type type, object value)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Optional<>))
        {
            var inner = type.GetGenericArguments()[0];
            return Activator.CreateInstance(type, Convert(inner, value));
        }
        var plain = Nullable.GetUnderlyingType(type) ?? type;
        if (value is double d && plain == typeof(DateTimeOffset)) return DateTimeOffset.FromUnixTimeMilliseconds((long)(d * 1000));
        return plain.IsInstanceOfType(value) ? value : System.Convert.ChangeType(value, plain);
    }

    static void Assign(object target, string name, object? value)
    {
        if (value == null) return;
        var prop = target.GetType().GetProperty(name, Any) ?? throw new MissingMemberException(target.GetType().Name, name);
        prop.SetValue(target, Convert(prop.PropertyType, value));
    }

    public static object Build(Type gameType, string name, string? state, double? start)
    {
        var game = Activator.CreateInstance(gameType)!;
        Assign(game, "Name", name);
        Assign(game, "Type", ActivityType.Playing);
        Assign(game, "State", state);
        if (start != null)
        {
            var stampType = gameType.GetProperty("Timestamps", Any)!.PropertyType;
            if (stampType.IsGenericType && stampType.GetGenericTypeDefinition() == typeof(Optional<>)) stampType = stampType.GetGenericArguments()[0];
            var stamps = Activator.CreateInstance(stampType)!;
            Assign(stamps, "Start", start);
            Assign(game, "Timestamps", stamps);
        }
        return game;
    }

    public static async Task<bool> Send(DiscordSocketClient client, string name, string? state, double? start)
    {
        try
        {
            var send = Sender(out var api);
            if (send == null || api == null) return false;
            var ps = send.GetParameters();
            var gameType = ps[3].ParameterType;
            var game = Build(gameType, name, state, start);
            var args = new object?[ps.Length];
            args[0] = client.Status;
            args[1] = false;
            args[2] = null;
            args[3] = game;
            for (var i = 4; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
            await (Task)send.Invoke(api.GetValue(client), args)!;
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }
}
