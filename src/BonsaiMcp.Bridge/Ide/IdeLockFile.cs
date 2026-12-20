using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using BonsaiMcp.Bridge.Live;

namespace BonsaiMcp.Bridge.Ide;

/// <summary>
/// The Claude Code IDE discovery file: <c>&lt;lock dir&gt;/&lt;port&gt;.lock</c> with the daemon pid,
/// workspace folders, display name and auth token. The CLI scans the directory, checks the pid is
/// alive and connects to <c>ws://127.0.0.1:&lt;port&gt;</c> with the token in a header.
/// </summary>
public sealed class IdeLockFile
{
    /// <summary>The IDE display name the CLI shows in <c>/ide</c>.</summary>
    public const string IdeName = "Bonsai";

    /// <summary>The request header that carries the auth token on the WebSocket upgrade.</summary>
    public const string AuthHeader = "x-claude-code-ide-authorization";

    /// <summary>The process name of bonsai-mcp, which writes a lock from <c>bonsai-mcp serve</c>.</summary>
    const string BridgeProcessName = "bonsai-mcp";

    /// <summary>
    /// The process name of the dotnet host, which a bridge runs as when started from its dll, for
    /// example with <c>dotnet run</c>.
    /// </summary>
    const string DotnetHostProcessName = "dotnet";

    readonly int pid;

    /// <summary>
    /// Describes the lock for <paramref name="port"/> in <paramref name="directory"/>; nothing is
    /// written until <see cref="Write"/>. The pid defaults to this process and the token to a fresh one.
    /// </summary>
    public IdeLockFile(string directory, int port, int? pid = null, string? authToken = null)
    {
        Path = System.IO.Path.Combine(directory, port + ".lock");
        this.pid = pid ?? CurrentProcessId;
        AuthToken = authToken ?? NewToken();
    }

    /// <summary>The full path of the lock file.</summary>
    public string Path { get; }

    /// <summary>32 hex characters, fresh per daemon run.</summary>
    public string AuthToken { get; }

    /// <summary>
    /// The directory Claude Code scans for IDE lock files: <c>$CLAUDE_CONFIG_DIR/ide</c>, else
    /// <c>~/.claude/ide</c>.
    /// </summary>
    public static string DefaultDirectory()
    {
        var configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrEmpty(configDir))
        {
            configDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        }

        return System.IO.Path.Combine(configDir, "ide");
    }

    static int CurrentProcessId
    {
        get
        {
#if NET5_0_OR_GREATER
            return Environment.ProcessId;
#else
            using var process = Process.GetCurrentProcess();
            return process.Id;
#endif
        }
    }

    /// <summary>
    /// A fresh auth token (32 lowercase hex characters), for hosts that must create the
    /// <see cref="IdeWebSocketHost"/> before they know the port the lock is named after.
    /// </summary>
    public static string NewToken()
    {
#if NET5_0_OR_GREATER
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
#else
        var bytes = new byte[16];
        using (var random = RandomNumberGenerator.Create())
        {
            random.GetBytes(bytes);
        }

        return BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
#endif
    }

    /// <summary>Writes the lock atomically (temp file + rename) so the CLI never reads half a file.</summary>
    public void Write(IReadOnlyList<string> workspaceFolders)
    {
        var folders = new JsonArray();
        foreach (var folder in workspaceFolders)
        {
            // The implicit string conversion picks the primitive node; the generic Add<T> would make a
            // node that cannot serialise under custom JsonSerializerOptions without a type resolver.
            folders.Add((JsonNode)folder);
        }

        var content = new JsonObject
        {
            ["pid"] = pid,
            ["workspaceFolders"] = folders,
            ["ideName"] = IdeName,
            ["transport"] = "ws",
            ["authToken"] = AuthToken,
            ["runningInWindows"] = true,
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + "." + CurrentProcessId + ".tmp";
        File.WriteAllText(temp, content);
#if NETCOREAPP3_0_OR_GREATER
        File.Move(temp, Path, overwrite: true);
#else
        if (File.Exists(Path))
        {
            File.Replace(temp, Path, destinationBackupFileName: null);
        }
        else
        {
            File.Move(temp, Path);
        }
#endif
    }

    /// <summary>Safe to call any number of times, from any of the cleanup paths.</summary>
    public void Delete()
    {
        try
        {
            File.Delete(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The pid of a live daemon already serving this lock, or null when the lock is missing, stale or
    /// unreadable. "Live" means the pid exists and runs an executable of the same name as ours, so a
    /// recycled pid does not block startup.
    /// </summary>
    public static int? FindLiveOwner(string lockPath)
    {
        if (!TryRead(lockPath, out var pid, out _))
        {
            return null;
        }

        using var current = Process.GetCurrentProcess();
        return string.Equals(ProcessNameOf(pid), current.ProcessName, StringComparison.OrdinalIgnoreCase)
            ? pid
            : null;
    }

    /// <summary>
    /// The Bonsai locks in <paramref name="directory"/> whose owner is gone, read without touching any
    /// of them. A lock is ours when its IDE name is <see cref="IdeName"/>. It is stale when its pid is
    /// not running, or was recycled into a program that cannot write a Bonsai lock. The
    /// locks of other IDEs, files that cannot be read or parsed, and the lock of this process are
    /// never listed.
    /// </summary>
    /// <param name="directory">The lock directory to scan.</param>
    /// <param name="processName">
    /// Returns the process name of a pid, or null when no such process runs. It defaults to the real
    /// process table, and tests pass their own.
    /// </param>
    public static IReadOnlyList<string> FindStaleLocks(string directory, Func<int, string?>? processName = null)
    {
        var lookup = processName ?? ProcessNameOf;
        var stale = new List<string>();
        string[] files;
        try
        {
            files = Directory.GetFiles(directory, "*.lock");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return stale;
        }

        var ownPid = CurrentProcessId;
        foreach (var file in files)
        {
            if (!TryRead(file, out var pid, out var ideName)
                || !string.Equals(ideName, IdeName, StringComparison.Ordinal)
                || pid == ownPid
                || IsOwnerName(lookup(pid)))
            {
                continue;
            }

            stale.Add(file);
        }

        return stale;
    }

    /// <summary>
    /// Deletes the locks that <see cref="FindStaleLocks"/> lists, so an editor or bridge that was
    /// killed leaves no dead Bonsai entry for Claude Code to offer. A file that vanishes, is in use or
    /// cannot be deleted is skipped. Returns the paths that were deleted.
    /// </summary>
    /// <param name="directory">The lock directory to sweep.</param>
    /// <param name="processName">The process lookup, as for <see cref="FindStaleLocks"/>.</param>
    public static IReadOnlyList<string> DeleteStaleLocks(string directory, Func<int, string?>? processName = null)
    {
        var deleted = new List<string>();
        foreach (var file in FindStaleLocks(directory, processName))
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                    deleted.Add(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return deleted;
    }

    /// <summary>
    /// True for the programs that write Bonsai locks. These are the Bonsai editor, bonsai-mcp, the
    /// dotnet host that a bridge started from its dll runs as, and whatever this process runs as.
    /// </summary>
    static bool IsOwnerName(string? name)
    {
        if (name == null)
        {
            return false;
        }

        if (string.Equals(name, LiveProtocol.EditorProcessName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, BridgeProcessName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, DotnetHostProcessName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        using var current = Process.GetCurrentProcess();
        return string.Equals(name, current.ProcessName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The process name of <paramref name="pid"/>, or null when no such process runs.</summary>
    static string? ProcessNameOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Reads the pid and IDE name of a lock. False when the file is missing or not a lock.</summary>
    static bool TryRead(string lockPath, out int pid, out string? ideName)
    {
        pid = 0;
        ideName = null;
        string json;
        try
        {
            json = File.ReadAllText(lockPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("pid", out var pidElement)
                || pidElement.ValueKind != JsonValueKind.Number
                || !pidElement.TryGetInt32(out pid))
            {
                return false;
            }

            if (root.TryGetProperty("ideName", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
            {
                ideName = nameElement.GetString();
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
