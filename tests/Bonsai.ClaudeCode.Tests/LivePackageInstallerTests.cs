using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bonsai.Design;
using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Bridge.Mcp;
using Xunit;

namespace Bonsai.ClaudeCode.Tests
{
    /// <summary>
    /// The editor side of <c>installPackage</c>: the lookup comes first, the user is asked only about
    /// a package that can be installed, and every outcome is answered in the shape the daemon reads.
    /// </summary>
    public class LivePackageInstallerTests
    {
        static readonly PackageInstallInfo Audio = new PackageInstallInfo(
            "Bonsai.Audio", "2.9.0", "nuget.org", "https://api.nuget.org/v3/index.json", null, false);

        sealed class FakeInstallService : IPackageInstallService
        {
            public PackageInstallInfo Found { get; set; }

            public Exception FindError { get; set; }

            public bool Agree { get; set; }

            public Exception RequestError { get; set; }

            public string RequestedId { get; private set; }

            public string RequestedVersion { get; private set; }

            public PackageInstallInfo Asked { get; private set; }

            public bool IsInstallPending { get; set; }

            public Task<PackageInstallInfo> FindPackageAsync(string packageId, string version, CancellationToken cancellationToken)
            {
                RequestedId = packageId;
                RequestedVersion = version;
                if (FindError != null)
                {
                    var failed = new TaskCompletionSource<PackageInstallInfo>();
                    failed.SetException(FindError);
                    return failed.Task;
                }

                return Task.FromResult(Found);
            }

            public bool RequestInstall(PackageInstallInfo package)
            {
                Asked = package;
                if (RequestError != null)
                {
                    throw RequestError;
                }

                return Agree;
            }
        }

        static LivePackageInstaller Installer(FakeInstallService service, Action onEditor = null)
        {
            return new LivePackageInstaller(service, action =>
            {
                if (onEditor != null)
                {
                    onEditor();
                }

                return action();
            });
        }

        static JsonElement Arguments(string json)
        {
            using (var document = JsonDocument.Parse(json))
            {
                return document.RootElement.Clone();
            }
        }

        static JsonElement Install(LivePackageInstaller installer, string json)
        {
            using (var document = JsonDocument.Parse(installer.InstallAsync(Arguments(json), CancellationToken.None).GetAwaiter().GetResult()))
            {
                return document.RootElement.Clone();
            }
        }

        static string Text(JsonElement result, string name)
        {
            JsonElement value;
            return result.TryGetProperty(name, out value) ? value.GetString() : null;
        }

        [Fact]
        public void AnAgreedInstallAnswersRestarting()
        {
            var service = new FakeInstallService { Found = Audio, Agree = true };
            var onEditor = 0;
            var result = Install(Installer(service, () => onEditor++), @"{""packageId"":""bonsai.audio"",""version"":""2.9.0""}");

            Assert.Equal(PackageInstallContract.Statuses.Restarting, Text(result, PackageInstallContract.Result.Status));
            Assert.Equal("Bonsai.Audio", Text(result, PackageInstallContract.Result.PackageId));
            Assert.Equal("2.9.0", Text(result, PackageInstallContract.Result.Version));
            Assert.Equal("nuget.org", Text(result, PackageInstallContract.Result.SourceName));
            Assert.Equal("https://api.nuget.org/v3/index.json", Text(result, PackageInstallContract.Result.Source));
            Assert.Equal("bonsai.audio", service.RequestedId);
            Assert.Equal("2.9.0", service.RequestedVersion);
            Assert.Same(Audio, service.Asked);
            Assert.Equal(1, onEditor);
        }

        [Fact]
        public void AnAgreedInstallIsNotedForTheRestart()
        {
            string notedId = null, notedVersion = null;
            var service = new FakeInstallService { Found = Audio, Agree = true };
            var installer = new LivePackageInstaller(service, action => action(), (id, version) =>
            {
                notedId = id;
                notedVersion = version;
            });

            Install(installer, @"{""packageId"":""bonsai.audio""}");

            // the package as the package source spells it, which is what the editor installs
            Assert.Equal("Bonsai.Audio", notedId);
            Assert.Equal("2.9.0", notedVersion);
        }

        [Fact]
        public void ADeclinedOrRefusedInstallIsNotNoted()
        {
            var noted = 0;
            Action<string, string> note = (id, version) => noted++;

            Install(new LivePackageInstaller(new FakeInstallService { Found = Audio, Agree = false }, action => action(), note),
                @"{""packageId"":""Bonsai.Audio""}");
            Install(new LivePackageInstaller(new FakeInstallService { Found = Audio, Agree = true, IsInstallPending = true }, action => action(), note),
                @"{""packageId"":""Bonsai.Audio""}");
            Assert.Throws<ToolException>(() => Install(
                new LivePackageInstaller(
                    new FakeInstallService { Found = Audio, RequestError = new InvalidOperationException("closing") },
                    action => action(),
                    note),
                @"{""packageId"":""Bonsai.Audio""}"));

            Assert.Equal(0, noted);
        }

        [Fact]
        public void ADeclinedInstallAnswersDeclined()
        {
            var service = new FakeInstallService { Found = Audio, Agree = false };
            var result = Install(Installer(service), @"{""packageId"":""Bonsai.Audio""}");

            Assert.Equal(PackageInstallContract.Statuses.Declined, Text(result, PackageInstallContract.Result.Status));
            Assert.Null(service.RequestedVersion);
        }

        [Fact]
        public void AMissingPackageIsNeverAskedAbout()
        {
            var service = new FakeInstallService();
            var result = Install(Installer(service), @"{""packageId"":"" Bonsai.Audoi "",""version"":""1.0""}");

            Assert.Equal(PackageInstallContract.Statuses.NotFound, Text(result, PackageInstallContract.Result.Status));
            Assert.Equal("Bonsai.Audoi", Text(result, PackageInstallContract.Result.PackageId));
            Assert.Equal("1.0", Text(result, PackageInstallContract.Result.Version));
            Assert.Null(service.Asked);
        }

        [Fact]
        public void AnInstalledPackageIsNeverAskedAbout()
        {
            var service = new FakeInstallService
            {
                Found = new PackageInstallInfo("Bonsai.Audio", "2.8.0", null, null, "2.8.0", false),
                Agree = true,
            };
            var result = Install(Installer(service), @"{""packageId"":""Bonsai.Audio""}");

            Assert.Equal(PackageInstallContract.Statuses.AlreadyInstalled, Text(result, PackageInstallContract.Result.Status));
            Assert.Equal("2.8.0", Text(result, PackageInstallContract.Result.InstalledVersion));
            Assert.Null(Text(result, PackageInstallContract.Result.SourceName));
            Assert.Null(service.Asked);
        }

        [Fact]
        public void APackageNeedingALicenceIsNeverAskedAbout()
        {
            var service = new FakeInstallService
            {
                Found = new PackageInstallInfo("Licensed", "1.0.0", "nuget.org", "https://api.nuget.org/v3/index.json", null, true),
                Agree = true,
            };
            var result = Install(Installer(service), @"{""packageId"":""Licensed""}");

            Assert.Equal(PackageInstallContract.Statuses.LicenseRequired, Text(result, PackageInstallContract.Result.Status));
            Assert.Null(service.Asked);
        }

        [Fact]
        public void LookupFailuresAreToolErrors()
        {
            var invalid = new FakeInstallService { FindError = new ArgumentException("'x' is not a valid package version.") };
            var offline = new FakeInstallService { FindError = new InvalidOperationException("these package sources could not be reached") };

            Assert.Contains("not a valid package version",
                Assert.Throws<ToolException>(() => Install(Installer(invalid), @"{""packageId"":""A"",""version"":""x""}")).Message);
            Assert.Contains("could not be reached",
                Assert.Throws<ToolException>(() => Install(Installer(offline), @"{""packageId"":""A""}")).Message);
        }

        [Fact]
        public void AnInvalidVersionIsReportedWithoutTheParameterLine()
        {
            var service = new FakeInstallService
            {
                FindError = new ArgumentException("'x' is not a valid package version.", "version"),
            };

            var error = Assert.Throws<ToolException>(() => Install(Installer(service), @"{""packageId"":""A"",""version"":""x""}"));
            Assert.Equal("'x' is not a valid package version.", error.Message);
        }

        [Fact]
        public void AnEditorAlreadyClosingIsAToolError()
        {
            var service = new FakeInstallService
            {
                Found = Audio,
                RequestError = new InvalidOperationException("The editor is already closing to install a package."),
            };

            Assert.Contains("already closing",
                Assert.Throws<ToolException>(() => Install(Installer(service), @"{""packageId"":""Bonsai.Audio""}")).Message);
        }

        [Fact]
        public void AnEditorAlreadyAskingAnswersBusyWithoutAskingAgain()
        {
            var service = new FakeInstallService { Found = Audio, Agree = true, IsInstallPending = true };
            var onEditor = 0;
            var result = Install(Installer(service, () => onEditor++), @"{""packageId"":""Bonsai.Audio""}");

            Assert.Equal(PackageInstallContract.Statuses.Busy, Text(result, PackageInstallContract.Result.Status));
            Assert.Equal("Bonsai.Audio", Text(result, PackageInstallContract.Result.PackageId));
            Assert.Equal("2.9.0", Text(result, PackageInstallContract.Result.Version));
            Assert.Null(service.Asked);
            Assert.Equal(1, onEditor);
        }

        [Fact]
        public void AnEditorStartedWithoutTheBootstrapperIsAToolError()
        {
            var service = new FakeInstallService
            {
                Found = Audio,
                RequestError = new InvalidOperationException(
                    "This editor was started without the Bonsai bootstrapper, for example with --no-boot, so it "
                    + "cannot restart to install a package. Install Bonsai.Audio with Tools > Manage Packages, or "
                    + "start the editor normally and ask again."),
            };

            var error = Assert.Throws<ToolException>(() => Install(Installer(service), @"{""packageId"":""Bonsai.Audio""}"));
            Assert.Contains("Tools > Manage Packages", error.Message);
        }

        [Fact]
        public void APackageIdIsRequired()
        {
            var service = new FakeInstallService { Found = Audio };

            Assert.Contains("packageId is required",
                Assert.Throws<ToolException>(() => Install(Installer(service), @"{""version"":""1.0""}")).Message);
            Assert.Null(service.RequestedId);
        }

        [Fact]
        public void TheToolIsAddedBesideTheLiveWorkflowTools()
        {
            var installer = Installer(new FakeInstallService());
            var existing = new[]
            {
                new ToolDefinition
                {
                    Name = LiveProtocol.EditWorkflowTool,
                    Description = LiveProtocol.EditWorkflowTool,
                    InputSchemaJson = "{}",
                    Handler = (arguments, cancellationToken) => Task.FromResult(string.Empty),
                },
            };

            var tools = installer.AddTo(existing);
            Assert.Equal(2, tools.Count);
            Assert.Equal(LiveProtocol.EditWorkflowTool, tools[0].Name);
            Assert.Equal(LiveProtocol.InstallPackageTool, tools[1].Name);
            Assert.Single(installer.AddTo(null));
        }
    }
}
