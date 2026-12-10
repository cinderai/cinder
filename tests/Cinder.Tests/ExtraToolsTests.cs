using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public partial class ExtraTests
{
    [Fact]
    public void Tool_schemas_match_python_bytes()
    {
        var text = Py.JsonDumps(new JsonArray(Tools.Schemas().Where(s => !Steam.ToolNames.Contains((string)s!["function"]!["name"]!) && !Launchers.ToolNames.Contains((string)s!["function"]!["name"]!) && (string)s!["function"]!["name"]! != "set_background" && (string)s!["function"]!["name"]! != "set_outfit" && (string)s!["function"]!["name"]! != "stage_screen" && (string)s!["function"]!["name"]! != "set_voice" && !Tools.CurateTools.Contains((string)s!["function"]!["name"]!) && (string)s!["function"]!["name"]! != "desktop_window" && (string)s!["function"]!["name"]! != "paint_open" && (string)s!["function"]!["name"]! != "paint_do").Select(s => s!.DeepClone()).ToArray()), JsonStyle.Canonical with { EnsureAscii = false });
        Assert.Equal("025168cf9f207a3e3dc1dbf8c9d66f5e6d5c85e0e33b23f6307b0aaa8b3d486d", Py.Sha256Hex(Py.Utf8(text)));
    }

    [Fact]
    public void Dispatch_errors_read_like_python()
    {
        var r = new ToolRig();
        r.Ctx.Offered = [.. Tools.Always];
        Assert.Equal("error: bad arguments for reply_to (Tools.reply_to() got an unexpected keyword argument 'txt'. Did you mean 'text'?)", r.Call("reply_to", """{"message_id": 131, "txt": "yeah"}"""));
        Assert.Equal("error: bad arguments for reply_to (Tools.reply_to() missing 1 required positional argument: 'message_id')", r.Call("reply_to", """{"text": "yeah"}"""));
        Assert.Equal("error: bad arguments for reply_to (Tools.reply_to() missing 2 required positional arguments: 'message_id' and 'text')", r.Call("reply_to", "{}"));
        Assert.Equal("error: bad arguments for reply_to (Tools.reply_to() got multiple values for argument 'ctx')", r.Call("reply_to", """{"ctx": 1}"""));
        Assert.Equal("error: bad arguments for remember (Tools.remember() got an unexpected keyword argument 'abot'. Did you mean 'about'?)", r.Call("remember", """{"fact": "x", "abot": 1}"""));
        Assert.Equal("error: bad arguments for reply_to (Tools.reply_to() got an unexpected keyword argument 'zzz')", r.Call("reply_to", """{"zzz": 1}"""));
        Assert.Equal("error: no tool called nope_tool", r.Call("nope_tool", "{}"));
        Assert.Equal("error: screenshot isn't available for this message", r.Call("screenshot", "{}"));
        Assert.Equal("error: arguments for send_message weren't valid json", r.CallRaw("send_message", JsonValue.Create("{oops")));
        Assert.Equal("error: arguments for send_message must be an object", r.CallRaw("send_message", new JsonArray(1)));
        Assert.Equal("tool screenshot not offered, offered=['forget_fact', 'generate_image', 'react', 'remember', 'reply_to', 'send_message', 'set_expression', 'set_mood']", r.Out.Lines.Single(l => l.Contains("not offered")));
    }
}
