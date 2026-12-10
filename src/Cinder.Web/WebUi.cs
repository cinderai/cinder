using Cinder.Core;

namespace Cinder.Web;

public static class WebUi
{
    static string? here;
    static (string Page, string Css, string Js)? cached;

    public static string Here
    {
        get => here ??= Environment.GetEnvironmentVariable("CINDER_UI") is { Length: > 0 } ui ? ui : System.IO.Path.Join(Config.Root, "ui");
        set
        {
            here = value;
            cached = null;
        }
    }

    public static string Read(string name) => File.ReadAllText(System.IO.Path.Join(Here, name));

    public static (string Page, string Css, string Js) Parts() => (Read("page.html"), Read("app.css"), Read("app.js"));

    public static string Render(string nonce, string @base, string csrf)
    {
        var (page, css, js) = cached ??= Parts();
        page = page.Replace("__CSS__", css).Replace("__JS__", js);
        return page.Replace("__NONCE__", nonce).Replace("__BASE__", @base).Replace("__CSRF__", csrf);
    }

    public static string RenderScreen(string nonce, string @base, string csrf) =>
        Read("screen.html").Replace("__CSS__", Read("screen.css")).Replace("__JS__", Read("screen.js"))
            .Replace("__NONCE__", nonce).Replace("__BASE__", @base).Replace("__CSRF__", csrf);

    public static string Escape(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#x27;");
}
