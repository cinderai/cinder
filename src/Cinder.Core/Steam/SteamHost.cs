namespace Cinder.Core;

public interface ISteamHost
{
    Task<(int Code, string Out)> Run(IReadOnlyList<string> argv, int seconds);

    Task Start(string unit, IReadOnlyList<string> argv, bool gpu = false);

    Task Stop(string unit);

    Task<string?> ReadFile(string path);

    Task<List<string>> Procs();
}

public sealed class SandboxHost(Platform platform) : ISteamHost
{
    public const string Unit = "cinder-steam";
    public const string Memory = "4G";

    public const string GameBlock = "-/dev/nvidia-uvm-tools -/dev/dri/card0";

    public static readonly IReadOnlyList<KeyValuePair<string, string>> GameEnv =
    [
        new("__GLX_VENDOR_LIBRARY_NAME", "nvidia"),
        new("__EGL_VENDOR_LIBRARY_FILENAMES", "/usr/share/glvnd/egl_vendor.d/10_nvidia.json"),
        new("VK_ICD_FILENAMES", "/usr/share/vulkan/icd.d/nvidia_icd.json"),
    ];

    public static IReadOnlyList<string> Props(bool gpu = false)
    {
        var props = Shell.Sandbox.ToList();
        if (gpu)
        {
            var wall = props.IndexOf("InaccessiblePaths=" + Shell.Gpu);
            if (wall >= 0) props[wall] = "InaccessiblePaths=" + GameBlock;
            foreach (var kv in GameEnv)
            {
                props.RemoveAll(p => p.StartsWith("--setenv=" + kv.Key + "=", StringComparison.Ordinal));
                props.Add(Py.F("--setenv=%s=%s", kv.Key, kv.Value));
            }
        }
        var at = props.IndexOf("MemoryMax=3G");
        if (at >= 0) props[at] = "MemoryMax=" + Memory;
        var nnp = props.IndexOf("NoNewPrivileges=yes");
        if (nnp >= 0 && Environment.GetEnvironmentVariable("LAUNCHER_ALLOW_NEW_PRIVS") == "1") props[nnp] = "NoNewPrivileges=no";
        return props;
    }

    public async Task<(int Code, string Out)> Run(IReadOnlyList<string> argv, int seconds)
    {
        var done = await platform.Processes.Run(Shell.Unit(["/bin/bash", "-lc", Shell.Dbus + "exec \"$@\"", "app", .. argv], seconds), seconds + 15, env: ShellRunner.Env);
        return (done.Code, Py.DecodeUtf8Replace(done.Stdout) + Py.DecodeUtf8Replace(done.Stderr));
    }

    public async Task Start(string unit, IReadOnlyList<string> argv, bool gpu = false)
    {
        await platform.Processes.Run(["sudo", "-n", "systemctl", "reset-failed", unit], 15, env: ShellRunner.Env);
        var head = new List<string> { "sudo", "-n", "systemd-run", "--quiet", "--collect", "--expand-environment=no", "--unit=" + unit, "-p", "StandardOutput=null", "-p", "StandardError=null" };
        var line = new List<string>([.. head, .. Props(gpu), "--", "/bin/bash", "-lc", Shell.Dbus + "exec \"$@\"", "app", .. argv]);
        var done = await platform.Processes.Run(line, 30, env: ShellRunner.Env);
        if (done.Code != 0 && Py.DecodeUtf8Replace(done.Stderr).Contains("already loaded", StringComparison.Ordinal))
        {
            var live = await platform.Processes.Run(["systemctl", "is-active", unit], 10, env: ShellRunner.Env);
            if (Py.DecodeUtf8Replace(live.Stdout).Trim() is "active" or "activating") return;
        }
        if (done.Code != 0) throw new RuntimeError(Py.F("couldn't start it: %s", Desktop.Short(Py.DecodeUtf8Replace(done.Stderr), 160)));
    }

    public Task Stop(string unit) => platform.Processes.Run(["sudo", "-n", "systemctl", "stop", unit], 30, env: ShellRunner.Env);

    public async Task<string?> ReadFile(string path)
    {
        var (code, output) = await Run(["/bin/cat", "--", path], 10);
        return code == 0 ? output : null;
    }

    public async Task<List<string>> Procs()
    {
        var done = await platform.Processes.Run(["ps", "-u", Life.DesktopUser, "-o", "pid=,args="], 5, env: ShellRunner.Env);
        return done.Code == 0 ? Py.DecodeUtf8Replace(done.Stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList() : [];
    }
}
