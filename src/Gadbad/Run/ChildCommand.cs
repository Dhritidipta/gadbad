using System.ComponentModel;
using System.Diagnostics;

namespace Gadbad.Run;

/// <summary>Starts the user's command in this console and waits for it.</summary>
public static class ChildCommand
{
    /// <summary>Returns the command's own exit code.</summary>
    /// <exception cref="ArgumentException">The command could not be started.</exception>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> command, IReadOnlyDictionary<string, string> variables, CancellationToken cancellation)
    {
        var program = OperatingSystem.IsWindows() ? FindOnWindows(command[0]) : command[0];
        var start = new ProcessStartInfo(program, command.Skip(1)) { UseShellExecute = false };
        foreach (var (name, value) in variables)
        {
            start.Environment[name] = value;
        }

        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Win32Exception error)
        {
            throw new ArgumentException($"Could not start {command[0]}: {error.Message}", error);
        }

        using (process)
        {
            try
            {
                await process.WaitForExitAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }

            return process.ExitCode;
        }
    }

    /// <summary>Windows starts an .exe by its bare name, but not the .cmd files that npm and others install.</summary>
    private static string FindOnWindows(string name) =>
        FindScript(name, Environment.GetEnvironmentVariable("PATH") ?? "", File.Exists) ?? name;

    internal static string? FindScript(string name, string path, Func<string, bool> exists)
    {
        if (Path.HasExtension(name) || name.AsSpan().ContainsAny('/', '\\'))
        {
            return null;
        }

        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var extension in (string[])[".exe", ".cmd", ".bat"])
            {
                var candidate = Path.Combine(folder, name + extension);
                if (exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
