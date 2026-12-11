using System.Runtime.InteropServices;

namespace ContainerForest.Cli.Updates;

/// <summary>
/// The <c>forest</c> binary on disk and how to replace it (ADR-0029). The new binary is written next to the old one
/// and renamed over it: on Linux and macOS the rename is atomic and the running process keeps its old file. Windows
/// can't replace a running <c>.exe</c> but can rename it, so the old one is renamed out of the way first. The previous
/// binary stays as <c>forest.prev</c> (<c>forest.prev.exe</c>) for <c>forest cli update --rollback</c>.
/// </summary>
internal sealed class CliInstallation(string executablePath)
{
    public string ExecutablePath { get; } = executablePath;

    private string Directory => Path.GetDirectoryName(ExecutablePath)!;

    private static string Extension => OperatingSystem.IsWindows() ? ".exe" : "";

    /// <summary>The binary before the last update.</summary>
    public string PreviousPath => Path.Combine(Directory, "forest.prev" + Extension);

    /// <summary>Where Windows' running binary goes during a rollback; deleted on the next start.</summary>
    private string RetiredPath => ExecutablePath + ".old";

    /// <summary>The release file for this platform, e.g. "forest-linux-arm64"; null when no release has one.</summary>
    public static string? AssetName()
    {
        var architecture = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => null,
        };
        var name = (OperatingSystem.IsLinux(), OperatingSystem.IsMacOS(), OperatingSystem.IsWindows(), architecture) switch
        {
            (true, _, _, "x64" or "arm64") => $"forest-linux-{architecture}",
            (_, true, _, "arm64") => "forest-osx-arm64",
            (_, _, true, "x64") => "forest-win-x64.exe",
            _ => null,
        };
        return name;
    }

    /// <summary>Why this binary must not replace itself; null when it may.</summary>
    public string? Refusal()
    {
        var fileName = Path.GetFileName(ExecutablePath);
        if (!string.Equals(fileName, "forest" + Extension, StringComparison.OrdinalIgnoreCase))
        {
            return $"this forest isn't a release binary (it runs as {ExecutablePath}); install one from the releases first.";
        }

        if (ExecutablePath.StartsWith("/nix/store/", StringComparison.Ordinal))
        {
            return "this forest comes from Nix; update it there: 'nix profile upgrade' or a newer tag of the flake.";
        }

        return null;
    }

    /// <summary>A new file next to the binary, for the download; the caller renames it with <see cref="Replace"/> or deletes it.</summary>
    /// <exception cref="CliException">The directory isn't writable.</exception>
    public FileStream CreateDownload(out string path)
    {
        // Not a dot file: the new binary runs from here for its --version check, and System.CommandLine names the root
        // command after the file name without its extension, which is empty for ".forest-update-…" (it then crashes).
        path = Path.Combine(Directory, $"forest-update-{Guid.NewGuid():N}{Extension}");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            return new FileStream(path, options);
        }
        catch (UnauthorizedAccessException)
        {
            throw NotWritable();
        }
    }

    /// <summary>Gives the downloaded file the old binary's permissions (Unix), so it can run.</summary>
    public void MakeExecutable(string downloadPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(downloadPath, File.GetUnixFileMode(ExecutablePath) | UnixFileMode.UserExecute | UnixFileMode.UserRead);
        }
    }

    /// <summary>Puts the downloaded file in place of the binary and keeps the binary as <see cref="PreviousPath"/>.</summary>
    public void Replace(string downloadPath)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                File.Delete(PreviousPath);
                File.Move(ExecutablePath, PreviousPath);
                try
                {
                    File.Move(downloadPath, ExecutablePath);
                }
                catch
                {
                    File.Move(PreviousPath, ExecutablePath);
                    throw;
                }

                return;
            }

            // A copy, so the binary's name never points at nothing; the rename over it is atomic.
            File.Copy(ExecutablePath, PreviousPath, overwrite: true);
            File.Move(downloadPath, ExecutablePath, overwrite: true);
        }
        catch (UnauthorizedAccessException)
        {
            throw NotWritable();
        }
    }

    /// <summary>Puts <see cref="PreviousPath"/> back in place of the binary.</summary>
    /// <exception cref="CliException">There is no previous binary.</exception>
    public void RollBack()
    {
        if (!File.Exists(PreviousPath))
        {
            throw new CliException($"There is no previous forest to go back to ({PreviousPath}).");
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                File.Delete(RetiredPath);
                File.Move(ExecutablePath, RetiredPath);
                File.Move(PreviousPath, ExecutablePath);
                return;
            }

            File.Move(PreviousPath, ExecutablePath, overwrite: true);
        }
        catch (UnauthorizedAccessException)
        {
            throw NotWritable();
        }
    }

    /// <summary>Deletes what a rollback on Windows left behind; it couldn't delete a running binary then.</summary>
    public void CleanUp()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.Delete(RetiredPath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private CliException NotWritable() => new(
        $"Can't write to {Directory}. Run the update as the user who installed forest (e.g. with sudo), or move forest to a directory you own.",
        ExitCodes.Denied);
}
