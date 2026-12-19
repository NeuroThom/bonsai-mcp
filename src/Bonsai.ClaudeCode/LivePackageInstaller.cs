using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bonsai.Design;
using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Bridge.Mcp;

namespace Bonsai.ClaudeCode
{
    /// <summary>
    /// Serves <c>installPackage</c> on the live route: looks the package up in the package sources
    /// of the editor, and when it can be installed asks the user in the editor's own dialog. If the
    /// user agrees, the editor closes, installs the package as the package manager does and starts
    /// again with the same workflow open.
    /// </summary>
    /// <remarks>
    /// This is the only type that references <see cref="IPackageInstallService"/>, so editors built
    /// before the service existed fail to load it in one known place, and the plugin then runs
    /// without the tool. The tool does not depend on the live edit checkbox, because the editor's
    /// dialog is where the user agrees.
    /// </remarks>
    sealed class LivePackageInstaller
    {
        // A little less than the daemon waits, so the caller hears that the dialog is still open
        // rather than meeting a dead socket.
        static readonly TimeSpan DialogTimeout = PackageInstallContract.CallTimeout - TimeSpan.FromSeconds(30);

        const string Schema = @"{""type"":""object"",""required"":[""" + PackageInstallContract.Request.PackageId + @"""],""properties"":{" +
            @"""" + PackageInstallContract.Request.PackageId + @""":{""type"":""string"",""description"":""The package to install.""}," +
            @"""" + PackageInstallContract.Request.Version + @""":{""type"":""string"",""description"":""The version to install; omit for the highest stable version.""}" +
            @"},""additionalProperties"":false}";

        readonly IPackageInstallService service;
        readonly Func<Func<bool>, bool> invokeOnEditor;
        readonly Action<string, string> installAgreed;

        /// <summary>
        /// Initializes a new instance of the <see cref="LivePackageInstaller"/> class which shows its
        /// dialog on the thread of the specified editor window.
        /// </summary>
        /// <param name="service">The package install service of the editor.</param>
        /// <param name="editorForm">The editor window.</param>
        /// <param name="installAgreed">
        /// Receives the id and the version of a package the user agreed to install, on the editor
        /// thread and before the editor closes, or <see langword="null"/>.
        /// </param>
        public LivePackageInstaller(IPackageInstallService service, Control editorForm, Action<string, string> installAgreed)
            : this(service, action => InvokeOnEditor(editorForm, action), installAgreed)
        {
            if (editorForm == null)
            {
                throw new ArgumentNullException(nameof(editorForm));
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="LivePackageInstaller"/> class with the
        /// function which runs the confirmation on the editor thread.
        /// </summary>
        internal LivePackageInstaller(
            IPackageInstallService service,
            Func<Func<bool>, bool> invokeOnEditor,
            Action<string, string> installAgreed = null)
        {
            this.service = service ?? throw new ArgumentNullException(nameof(service));
            this.invokeOnEditor = invokeOnEditor ?? throw new ArgumentNullException(nameof(invokeOnEditor));
            this.installAgreed = installAgreed;
        }

        /// <summary>Creates the tool definition served on the live route.</summary>
        public ToolDefinition CreateTool()
        {
            return new ToolDefinition
            {
                Name = LiveProtocol.InstallPackageTool,
                Description = "Ask the user to install a package into this Bonsai editor's environment, which then restarts.",
                InputSchemaJson = Schema,
                Handler = InstallAsync,
            };
        }

        /// <summary>Adds the tool to a list of live tools, which may be null.</summary>
        public IReadOnlyList<ToolDefinition> AddTo(IReadOnlyList<ToolDefinition> tools)
        {
            var result = new List<ToolDefinition>();
            if (tools != null)
            {
                result.AddRange(tools);
            }

            result.Add(CreateTool());
            return result;
        }

        /// <summary>Looks the package up and, when it can be installed, asks the user.</summary>
        public async Task<string> InstallAsync(JsonElement? arguments, CancellationToken cancellationToken)
        {
            var packageId = ReadString(arguments, PackageInstallContract.Request.PackageId);
            var version = ReadString(arguments, PackageInstallContract.Request.Version);
            if (string.IsNullOrWhiteSpace(packageId))
            {
                throw new ToolException(PackageInstallContract.Request.PackageId + " is required");
            }

            PackageInstallInfo package;
            try
            {
                package = await service.FindPackageAsync(packageId, version, cancellationToken).ConfigureAwait(false);
            }
            catch (ArgumentException ex)
            {
                throw new ToolException(FirstLine(ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                throw new ToolException(ex.Message);
            }

            var result = new JsonObject();
            if (package == null)
            {
                result[PackageInstallContract.Result.Status] = PackageInstallContract.Statuses.NotFound;
                result[PackageInstallContract.Result.PackageId] = packageId.Trim();
                if (!string.IsNullOrWhiteSpace(version))
                {
                    result[PackageInstallContract.Result.Version] = version.Trim();
                }

                return result.ToJsonString();
            }

            result[PackageInstallContract.Result.PackageId] = package.Id;
            result[PackageInstallContract.Result.Version] = package.Version;
            if (package.SourceName != null)
            {
                result[PackageInstallContract.Result.SourceName] = package.SourceName;
            }

            if (package.Source != null)
            {
                result[PackageInstallContract.Result.Source] = package.Source;
            }

            string status;
            if (package.IsInstalled)
            {
                status = PackageInstallContract.Statuses.AlreadyInstalled;
                result[PackageInstallContract.Result.InstalledVersion] = package.InstalledVersion;
            }
            else if (package.RequiresLicenseAcceptance)
            {
                status = PackageInstallContract.Statuses.LicenseRequired;
            }
            else
            {
                // The check and the request run together on the editor thread, where a request that
                // arrives while the dialog is open runs inside the dialog's message loop, so it is
                // answered as busy instead of stacking a second dialog.
                var busy = false;
                bool agreed;
                try
                {
                    agreed = invokeOnEditor(() =>
                    {
                        if (service.IsInstallPending)
                        {
                            busy = true;
                            return false;
                        }

                        // Noted here, on the editor thread, because the editor closes a moment
                        // after the user agrees and the note must be in place by then.
                        var accepted = service.RequestInstall(package);
                        if (accepted && installAgreed != null)
                        {
                            installAgreed(package.Id, package.Version);
                        }

                        return accepted;
                    });
                }
                catch (InvalidOperationException ex)
                {
                    throw new ToolException(ex.Message);
                }

                status = busy ? PackageInstallContract.Statuses.Busy
                    : agreed ? PackageInstallContract.Statuses.Restarting
                    : PackageInstallContract.Statuses.Declined;
            }

            result[PackageInstallContract.Result.Status] = status;
            return result.ToJsonString();
        }

        /// <summary>
        /// The message of an argument error without the line naming the parameter, which .NET
        /// Framework appends and which means nothing to the caller of the tool.
        /// </summary>
        internal static string FirstLine(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return message;
            }

            var end = message.IndexOfAny(new[] { '\r', '\n' });
            return end < 0 ? message : message.Substring(0, end);
        }

        static string ReadString(JsonElement? arguments, string name)
        {
            JsonElement value;
            return arguments.HasValue
                && arguments.Value.ValueKind == JsonValueKind.Object
                && arguments.Value.TryGetProperty(name, out value)
                && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }

        /// <summary>
        /// Runs the confirmation on the editor thread and waits for the user. Nothing may escape a
        /// delegate posted with BeginInvoke, or the editor would show its unhandled exception
        /// dialog, so the error is carried back by hand.
        /// </summary>
        static bool InvokeOnEditor(Control editorForm, Func<bool> action)
        {
            if (!editorForm.InvokeRequired)
            {
                return action();
            }

            var agreed = false;
            Exception error = null;
            IAsyncResult call;
            try
            {
                call = editorForm.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        agreed = action();
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                }));
            }
            catch (InvalidOperationException)
            {
                throw new ToolException("the Bonsai editor window is closing, so nothing was installed");
            }

            if (!call.AsyncWaitHandle.WaitOne(DialogTimeout))
            {
                throw new ToolException("the user has not answered the install dialog in the Bonsai editor yet. "
                    + "Ask them whether they installed the package before calling again");
            }

            editorForm.EndInvoke(call);
            if (error is InvalidOperationException)
            {
                throw (InvalidOperationException)error;
            }

            if (error != null)
            {
                throw new ToolException(error.Message);
            }

            return agreed;
        }
    }
}
