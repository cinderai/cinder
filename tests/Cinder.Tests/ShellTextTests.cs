using Cinder.Core;

namespace Cinder.Tests;

public partial class ShellTests
{
    public static readonly string[] GoodText =
    [
        "ls -la", "pip install --user requests", "git clone https://github.com/x/y", "curl -sI https://example.com",
        "rm -rf ./build /tmp/junk", "python3 -c 'print(1)'", "chmod +x run.sh", "chmod 755 run.sh",
        "echo pseudo summit", "ssh-keygen -t ed25519 -f k -N ''", "gcc main.c -o main && ./main", "cat ~/notes.txt",
    ];

    public static IEnumerable<object[]> GoodCmds() => GoodText.Select(c => new object[] { c });

    [Theory]
    [MemberData(nameof(GoodCmds))]
    public void Blocklist_lets_normal_text_through(string cmd)
    {
        Assert.True(Shell.Blocked(cmd) == null, cmd);
    }
}
