using Cinder.Core;

namespace Cinder.Tests;

public partial class DesktopTests
{
    const string Head = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext";

    static string Word(int block, int line, int left, int top, int width, int height, string text, int conf = 90) =>
        Py.F("5\t1\t%d\t1\t%d\t1\t%d\t%d\t%d\t%d\t%s\t%s", block, line, left, top, width, height, conf, text);

    public static readonly string Tsv = string.Join("\n", new[]
    {
        Head,
        "4\t1\t1\t1\t1\t0\t10\t10\t200\t20\t-1\t",
        Word(1, 1, 10, 10, 40, 20, "File"),
        Word(1, 1, 60, 10, 40, 20, "Edit"),
        Word(2, 1, 100, 300, 50, 20, "Save"),
        Word(2, 1, 160, 300, 30, 20, "as"),
        Word(3, 1, 400, 500, 50, 20, "Save"),
        Word(3, 2, 400, 600, 50, 20, "noise", conf: 10),
    });

    [Fact]
    public void Tsv_lines_and_centers()
    {
        var lines = Desktop.ParseTsv(Tsv);
        Assert.Equal(["File Edit", "Save as", "Save"], lines.Select(l => l.Str("text")));
        Assert.Equal((55L, 20L), (lines[0].Long("x"), lines[0].Long("y")));
        Assert.Equal((145L, 310L), (lines[1].Long("x"), lines[1].Long("y")));
    }

    [Fact]
    public void Find_text_picks_the_words()
    {
        var lines = Desktop.ParseTsv(Tsv);
        var hits = Desktop.FindText(lines, "save");
        Assert.Equal([(125L, 310L), (425L, 510L)], hits.Select(h => (h.Long("x"), h.Long("y"))));
        Assert.Equal("Save as", Desktop.FindText(lines, "save as")[0].Str("text"));
        Assert.Equal(80, Desktop.FindText(lines, "edit")[0].Long("x"));
    }

    [Fact]
    public void Key_combos()
    {
        Assert.Equal("ctrl+t", Desktop.CheckCombo("ctrl+t"));
        Assert.Equal("ctrl+shift+Tab", Desktop.CheckCombo("Control+Shift+Tab"));
        Assert.Equal("Return", Desktop.CheckCombo("Return"));
        foreach (var bad in new[] { "ctrl+alt+F2", "ctrl+alt+Delete", "ctrl+alt+BackSpace", "super+r", "super", "win+e", "XF86PowerOff", "ctrl+", "a b", "ctrl+alt+shift+meta+x" })
            Assert.Throws<ValueError>(() => Desktop.CheckCombo(bad));
    }
}
