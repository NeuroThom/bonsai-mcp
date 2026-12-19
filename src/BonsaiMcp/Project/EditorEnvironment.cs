using BonsaiMcp.Editors;

namespace BonsaiMcp.Project;

/// <summary>
/// The Bonsai environment a running editor was started from, used when a workflow has no saved path
/// inside a project. The editor reads its packages from the <c>Bonsai.config</c> beside its own
/// executable (<c>ConfigurationHelper.GetConfigurationRoot</c> in Bonsai.Configuration). An editor
/// started from an environment runs <c>&lt;root&gt;\.bonsai\Bonsai.exe</c>, and a global install keeps
/// the config beside its executable in the same way.
/// </summary>
/// <param name="Config">The configuration the editor loaded its packages from.</param>
/// <param name="Editor">The editor the environment was taken from.</param>
public sealed record EditorEnvironment(BonsaiConfig Config, EditorInfo Editor)
{
    /// <summary>The <c>Bonsai.config</c> beside an editor executable, or null when there is none.</summary>
    public static string? FindConfig(string? bonsaiExe)
    {
        if (string.IsNullOrEmpty(bonsaiExe))
        {
            return null;
        }

        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(bonsaiExe));
            if (folder == null)
            {
                return null;
            }

            var config = Path.Combine(folder, BonsaiConfig.FileName);
            return File.Exists(config) ? config : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// The environment to use from the running editors. The preferred editor comes first, normally the
    /// one the live bridge is connected to. Then the active editor, then the only editor. Several
    /// editors started from the same environment are not ambiguous. Anything less certain throws an
    /// <see cref="InvalidOperationException"/> whose message lists the editors and their environments.
    /// </summary>
    /// <param name="editors">The running editors.</param>
    /// <param name="preferredPid">The process id of the editor to prefer, when there is one.</param>
    public static EditorEnvironment Choose(IReadOnlyList<EditorInfo> editors, int? preferredPid = null)
    {
        if (editors.Count == 0)
        {
            throw new InvalidOperationException("no Bonsai editor is running to take the environment from");
        }

        var chosen = editors.FirstOrDefault(e => preferredPid != null && e.Pid == preferredPid)
            ?? editors.FirstOrDefault(e => e.IsActive)
            ?? (editors.Count == 1 ? editors[0] : null);
        if (chosen == null)
        {
            var configs = editors.Select(e => FindConfig(e.BonsaiExe)).ToList();
            var distinct = configs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinct.Count != 1 || distinct[0] == null)
            {
                throw new InvalidOperationException("several Bonsai editors are running and none is the "
                    + "active one: " + Listing(editors));
            }

            chosen = editors[0];
        }

        var path = FindConfig(chosen.BonsaiExe)
            ?? throw new InvalidOperationException($"the Bonsai editor (pid {chosen.Pid}) runs "
                + $"{chosen.BonsaiExe ?? "an unknown Bonsai.exe"}, which has no {BonsaiConfig.FileName} beside it");
        return new EditorEnvironment(BonsaiConfig.Load(path), chosen);
    }

    /// <summary>The editors with the environment each one runs from, for an error message.</summary>
    static string Listing(IReadOnlyList<EditorInfo> editors)
    {
        return string.Join(", ", editors.Select(e =>
        {
            var config = FindConfig(e.BonsaiExe);
            var environment = config != null
                ? BonsaiConfig.ProjectRootOf(config)
                : $"no {BonsaiConfig.FileName} beside {e.BonsaiExe ?? "an unknown Bonsai.exe"}";
            return $"pid {e.Pid} {environment}";
        }));
    }
}
