using System.Collections.Immutable;

namespace Noqaro.Workbench.Features.Terminal;

public sealed class TerminalLauncher
{
    public ImmutableArray<TerminalProfile> DiscoverProfiles()
    {
        var profiles = ImmutableArray.CreateBuilder<TerminalProfile>();

        if (OperatingSystem.IsWindows())
        {
            AddIfFound(profiles, "pwsh", "PowerShell", "pwsh.exe", ["-NoLogo"]);
            AddIfFound(profiles, "powershell", "Windows PowerShell", "powershell.exe", ["-NoLogo"]);
            AddIfFound(profiles, "cmd", "Command Prompt", "cmd.exe", []);
            AddGitBashIfFound(profiles);
            AddIfFound(profiles, "wsl", "WSL", "wsl.exe", []);
        }
        else
        {
            var userShell = Environment.GetEnvironmentVariable("SHELL");
            if (!string.IsNullOrWhiteSpace(userShell) && File.Exists(userShell))
            {
                var name = Path.GetFileName(userShell);
                profiles.Add(new TerminalProfile(name, name, userShell, ["-l"]));
            }

            AddUnixShellIfMissing(profiles, "zsh", "/bin/zsh");
            AddUnixShellIfMissing(profiles, "bash", "/bin/bash");
            AddUnixShellIfMissing(profiles, "sh", "/bin/sh");
        }

        if (profiles.Count == 0)
        {
            profiles.Add(OperatingSystem.IsWindows()
                ? new TerminalProfile("cmd", "Command Prompt", "cmd.exe", [], IsDefault: true)
                : new TerminalProfile("sh", "sh", "/bin/sh", [], IsDefault: true));
            return profiles.ToImmutable();
        }

        profiles[0] = profiles[0] with { IsDefault = true };
        return profiles.ToImmutable();
    }

    public ITerminalProcess Launch(TerminalStartOptions options)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            try
            {
                return new WindowsConPtyTerminalProcess(options);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or PlatformNotSupportedException)
            {
                // Fall back to redirected standard streams when ConPTY initialization fails.
            }
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            try
            {
                return new UnixPtyTerminalProcess(options);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or PlatformNotSupportedException or DllNotFoundException or FileNotFoundException)
            {
                // Fall back to redirected standard streams when Unix PTY initialization fails.
            }
        }

        return new RedirectedTerminalProcess(options);
    }

    private static void AddIfFound(
        ImmutableArray<TerminalProfile>.Builder profiles,
        string id,
        string displayName,
        string fileName,
        ImmutableArray<string> args)
    {
        var resolved = ResolveExecutableOnPath(fileName);
        if (resolved is not null)
            profiles.Add(new TerminalProfile(id, displayName, resolved, args));
    }

    private static void AddGitBashIfFound(ImmutableArray<TerminalProfile>.Builder profiles)
    {
        ReadOnlySpan<string> candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Git", "bin", "bash.exe"),
        ];

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                profiles.Add(new TerminalProfile("git-bash", "Git Bash", path, ["--login", "-i"]));
                return;
            }
        }
    }

    private static void AddUnixShellIfMissing(
        ImmutableArray<TerminalProfile>.Builder profiles,
        string id,
        string path)
    {
        if (!File.Exists(path))
            return;

        foreach (var existing in profiles)
        {
            if (string.Equals(existing.Executable, path, StringComparison.Ordinal))
                return;
        }

        profiles.Add(new TerminalProfile(id, id, path, ["-l"]));
    }

    private static string? ResolveExecutableOnPath(string fileName)
    {
        if (Path.IsPathRooted(fileName))
            return File.Exists(fileName) ? fileName : null;

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv))
            return null;

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
