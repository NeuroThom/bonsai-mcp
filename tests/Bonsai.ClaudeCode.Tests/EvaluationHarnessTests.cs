using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Xunit;

namespace Bonsai.ClaudeCode.Tests
{
    /// <summary>
    /// The evaluation harness in tools\evaluation reads the panel's tool list and the variables the
    /// panel removes from the plugin source. These tests run its parser and compare the result with
    /// the compiled values, so a change to either side that the parser misreads fails here.
    /// </summary>
    public class EvaluationHarnessTests
    {
        [PwshFact]
        public void TheHarnessReadsThePanelToolsAsCompiled()
        {
            var settings = ShowPanelSettings();

            Assert.Equal(ClaudeSessionOptions.PanelTools, (string)settings["panelTools"]);
        }

        [PwshFact]
        public void TheHarnessReadsTheRemovedVariablesAsCompiled()
        {
            var settings = ShowPanelSettings();
            var field = typeof(ClaudeCodeView).GetField(
                "InheritedSessionVariables",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(field);
            var expected = (string[])field.GetValue(null);

            var parsed = settings["inheritedSessionVariables"].AsArray().Select(node => (string)node).ToArray();

            Assert.Equal(expected, parsed);
        }

        /// <summary>
        /// Runs the harness with -ShowPanelSettings, which reads the two source files and prints one
        /// line of JSON without checking, creating or starting anything else. It runs in an empty
        /// temporary folder, which is removed afterwards.
        /// </summary>
        static JsonObject ShowPanelSettings()
        {
            var script = Path.Combine(RepositoryRoot(), "tools", "evaluation", "run-trial.ps1");
            Assert.True(File.Exists(script), "the harness is missing: " + script);
            var folder = Path.Combine(Path.GetTempPath(), "bonsai-mcp-harness-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var info = new ProcessStartInfo
                {
                    FileName = PwshFactAttribute.PwshPath,
                    Arguments = "-NoProfile -NonInteractive -File \"" + script + "\" -ShowPanelSettings",
                    WorkingDirectory = folder,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var process = Process.Start(info))
                {
                    var errors = process.StandardError.ReadToEndAsync();
                    var output = process.StandardOutput.ReadToEnd();
                    Assert.True(process.WaitForExit(60000), "the harness did not finish within a minute");
                    Assert.True(process.ExitCode == 0, "the harness failed: " + output + errors.Result);
                    var line = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Last();
                    return JsonNode.Parse(line).AsObject();
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        static string RepositoryRoot()
        {
            var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (folder != null && !File.Exists(Path.Combine(folder.FullName, "tools", "evaluation", "run-trial.ps1")))
            {
                folder = folder.Parent;
            }

            Assert.True(folder != null, "no repository holding tools\\evaluation\\run-trial.ps1 above the test output");
            return folder.FullName;
        }
    }

    /// <summary>
    /// A test that runs the evaluation harness with PowerShell 7. Skipped where pwsh is not on the
    /// PATH, so the suite still runs on a machine without it.
    /// </summary>
    public sealed class PwshFactAttribute : FactAttribute
    {
        /// <summary>The full path of pwsh.exe found on the PATH, or null.</summary>
        public static readonly string PwshPath = FindOnPath("pwsh.exe");

        public PwshFactAttribute()
        {
            if (PwshPath == null)
            {
                Skip = "pwsh.exe is not on the PATH, so the evaluation harness cannot be run.";
            }
        }

        static string FindOnPath(string fileName)
        {
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var entry in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(entry))
                {
                    continue;
                }

                try
                {
                    var candidate = Path.Combine(entry.Trim().Trim('"'), fileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // An entry with characters a path cannot hold is skipped.
                }
            }

            return null;
        }
    }
}
