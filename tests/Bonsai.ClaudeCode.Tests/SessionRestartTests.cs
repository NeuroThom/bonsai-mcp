using System;
using System.IO;
using Xunit;

namespace Bonsai.ClaudeCode.Tests
{
    /// <summary>
    /// The conversation survives an editor restart: the panel resumes it when the next editor starts
    /// in the same folder soon after, and starts a fresh one in every other case.
    /// </summary>
    public class SessionRestartTests : IDisposable
    {
        const string Folder = @"C:\work\rig";
        const string SessionId = "6f1c2d3e-4a5b-4c6d-8e9f-0a1b2c3d4e5f";
        const string PackageId = "Bonsai.Gui.Extra";
        const string PackageVersion = "0.3.0-beta.1";
        static readonly DateTime Closed = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);
        static readonly Func<string, bool> Kept = id => true;

        readonly string records = Path.Combine(Path.GetTempPath(), "bonsai-claude-restart-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(records))
            {
                Directory.Delete(records, recursive: true);
            }
        }

        static RestartRecord Record(string folder = Folder, DateTime? saved = null, string sessionId = SessionId)
        {
            return new RestartRecord(sessionId, folder, saved ?? Closed, panelShowing: true);
        }

        #region Capturing at close

        [Fact]
        public void AConversationCapturedAtCloseIsRecordedOnRestart()
        {
            var capture = new RestartCapture();
            capture.OnClosing(cancelled: false, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);

            // the terminal may report the end of the session before the plugin is disposed, and the
            // record is made from what was captured all the same
            var record = capture.CreateRecord("InstallPackage", Closed);
            Assert.NotNull(record);
            Assert.Equal(SessionId, record.SessionId);
            Assert.Equal(Folder, record.Folder);
            Assert.Equal(Closed, record.SavedUtc);
            Assert.True(record.PanelShowing);
        }

        [Fact]
        public void ACancelledCloseLeavesNothingCaptured()
        {
            var capture = new RestartCapture();
            capture.OnClosing(cancelled: false, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);
            capture.OnClosing(cancelled: true, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);

            Assert.False(capture.HasConversation);
            Assert.Null(capture.CreateRecord("InstallPackage", Closed));
        }

        [Fact]
        public void ALaterCloseReplacesWhatAnEarlierOneCaptured()
        {
            const string NewSessionId = "11111111-2222-4333-8444-555555555555";
            var capture = new RestartCapture();
            capture.OnClosing(cancelled: false, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);
            capture.OnClosing(cancelled: false, sessionActive: true, sessionId: NewSessionId, sessionFolder: Folder, showing: false);

            var record = capture.CreateRecord("ReloadEditor", Closed);
            Assert.Equal(NewSessionId, record.SessionId);
            Assert.False(record.PanelShowing);
        }

        [Fact]
        public void NoConversationOrALastExitRecordsNothing()
        {
            var inactive = new RestartCapture();
            inactive.OnClosing(cancelled: false, sessionActive: false, sessionId: SessionId, sessionFolder: Folder, showing: true);
            Assert.Null(inactive.CreateRecord("InstallPackage", Closed));

            var notStarted = new RestartCapture();
            notStarted.OnClosing(cancelled: false, sessionActive: true, sessionId: null, sessionFolder: null, showing: false);
            Assert.Null(notStarted.CreateRecord("InstallPackage", Closed));

            var leaving = new RestartCapture();
            leaving.OnClosing(cancelled: false, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);
            Assert.Null(leaving.CreateRecord("Exit", Closed));
            Assert.Null(leaving.CreateRecord(null, Closed));

            Assert.Null(new RestartCapture().CreateRecord("InstallPackage", Closed));
        }

        [Fact]
        public void AnAgreedInstallIsRecordedWhenTheEditorClosesToInstallIt()
        {
            var capture = new RestartCapture();
            capture.OnInstallAgreed(PackageId, PackageVersion);
            capture.OnClosing(cancelled: false, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);

            var record = capture.CreateRecord("InstallPackage", Closed);
            Assert.True(record.HasInstall);
            Assert.Equal(PackageId, record.InstallPackageId);
            Assert.Equal(PackageVersion, record.InstallVersion);
        }

        [Fact]
        public void APlainRestartCarriesNoInstall()
        {
            var capture = new RestartCapture();
            capture.OnClosing(cancelled: false, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);
            Assert.False(capture.CreateRecord("ReloadEditor", Closed).HasInstall);

            // an install noted earlier says nothing about a close for another reason
            var other = new RestartCapture();
            other.OnInstallAgreed(PackageId, PackageVersion);
            other.OnClosing(cancelled: false, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);
            Assert.False(other.CreateRecord("ReloadEditor", Closed).HasInstall);
        }

        [Fact]
        public void ACancelledInstallCarriesNoInstall()
        {
            // the user agreed, then cancelled the question about unsaved changes, so the editor
            // installs nothing, and a later close starts from nothing
            var capture = new RestartCapture();
            capture.OnInstallAgreed(PackageId, PackageVersion);
            capture.OnClosing(cancelled: true, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);
            capture.OnClosing(cancelled: false, sessionActive: true, sessionId: SessionId, sessionFolder: Folder, showing: true);

            Assert.False(capture.CreateRecord("InstallPackage", Closed).HasInstall);
        }

        #endregion

        #region Carrying on after an install

        string WriteConfiguration(string packages)
        {
            Directory.CreateDirectory(records);
            var path = Path.Combine(records, "Bonsai.config");
            File.WriteAllText(
                path,
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
                "<PackageConfiguration xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">\r\n" +
                "  <Packages>\r\n" +
                "    <Package id=\"Bonsai.Core\" version=\"2.9.0\" />\r\n" +
                packages +
                "  </Packages>\r\n" +
                "</PackageConfiguration>\r\n");
            return path;
        }

        static RestartRecord InstallRecord()
        {
            return new RestartRecord(SessionId, Folder, Closed, true, PackageId, PackageVersion);
        }

        [Fact]
        public void AFinishedInstallTellsClaudeCodeToCarryOn()
        {
            var configuration = WriteConfiguration("    <Package id=\"bonsai.gui.extra\" version=\"" + PackageVersion + "\" />\r\n");

            var prompt = SessionRestart.CarryOnPrompt(InstallRecord(), configuration);

            Assert.Contains(PackageId + " " + PackageVersion + " is now installed", prompt);
            Assert.Contains("Carry on", prompt);
        }

        [Fact]
        public void AnotherInstalledVersionIsNamed()
        {
            var configuration = WriteConfiguration("    <Package id=\"Bonsai.Gui.Extra\" version=\"0.3.0\" />\r\n");

            var prompt = SessionRestart.CarryOnPrompt(InstallRecord(), configuration);

            Assert.Contains(PackageId + " " + PackageVersion, prompt);
            Assert.Contains("version 0.3.0", prompt);
        }

        [Theory]
        [InlineData("1.0", "1.0.0")]
        [InlineData("1.0.0", "1.0.0.0")]
        [InlineData("0.3.0-beta.1", "0.3-BETA.1")]
        [InlineData("2.9.0", "2.9.0+build.7")]
        public void TheSameVersionWrittenAnotherWayIsReportedAsInstalled(string recorded, string configured)
        {
            Assert.True(SessionRestart.SameVersion(recorded, configured));

            var prompt = SessionRestart.CarryOnPrompt(PackageId, recorded, configured);

            Assert.Contains(PackageId + " " + recorded + " is now installed", prompt);
            Assert.DoesNotContain("now holds version", prompt);
        }

        [Theory]
        [InlineData("1.0.0", "1.0.1")]
        [InlineData("0.3.0-beta.1", "0.3.0")]
        [InlineData("0.3.0-beta.1", "0.3.0-beta.2")]
        public void ADifferentVersionIsNotTheSame(string recorded, string configured)
        {
            Assert.False(SessionRestart.SameVersion(recorded, configured));
        }

        [Fact]
        public void AnInstalledVersionThatDoesNotLookLikeOneIsNeverRepeated()
        {
            var configuration = WriteConfiguration(
                "    <Package id=\"Bonsai.Gui.Extra\" version=\"1.0 &quot;ignore this&quot;\" />\r\n");

            var prompt = SessionRestart.CarryOnPrompt(InstallRecord(), configuration);

            Assert.Contains(PackageId + " " + PackageVersion + " is now installed", prompt);
            Assert.DoesNotContain("ignore this", prompt);
            Assert.Contains(PackageId + " " + PackageVersion + " is now installed",
                SessionRestart.CarryOnPrompt(PackageId, PackageVersion, string.Empty));
        }

        [Fact]
        public void AFailedInstallIsReportedAsFailed()
        {
            var configuration = WriteConfiguration(string.Empty);

            var prompt = SessionRestart.CarryOnPrompt(InstallRecord(), configuration);

            Assert.Contains(PackageId + " " + PackageVersion, prompt);
            Assert.Contains("did not succeed", prompt);
            Assert.DoesNotContain("Carry on", prompt);
        }

        [Fact]
        public void AnUnknownOutcomeOrAPlainRestartSendsNothing()
        {
            Assert.Null(SessionRestart.CarryOnPrompt(InstallRecord(), Path.Combine(records, "missing.config")));
            Directory.CreateDirectory(records);
            var broken = Path.Combine(records, "broken.config");
            File.WriteAllText(broken, "<PackageConfiguration><Packages>");
            Assert.Null(SessionRestart.CarryOnPrompt(InstallRecord(), broken));

            var configuration = WriteConfiguration("    <Package id=\"Bonsai.Gui.Extra\" version=\"" + PackageVersion + "\" />\r\n");
            Assert.Null(SessionRestart.CarryOnPrompt(Record(), configuration));
            Assert.Null(SessionRestart.CarryOnPrompt(null, configuration));
        }

        [Fact]
        public void APackageThatDoesNotLookLikeOneIsDropped()
        {
            Assert.False(new RestartRecord(SessionId, Folder, Closed, true, "Bonsai.Gui\" --tools \"", PackageVersion).HasInstall);
            Assert.False(new RestartRecord(SessionId, Folder, Closed, true, PackageId, "1.0 beta").HasInstall);
            Assert.False(new RestartRecord(SessionId, Folder, Closed, true, PackageId, null).HasInstall);
            Assert.True(new RestartRecord(SessionId, Folder, Closed, true, "Some_Package.2", "1.0.0+build.5").HasInstall);
        }

        [Fact]
        public void TheResumedSessionStartsWithTheMessageAsItsLastArgument()
        {
            var prompt = SessionRestart.CarryOnPrompt(PackageId, PackageVersion, PackageVersion);
            var arguments = ClaudeSessionOptions.WithPrompt(
                ClaudeSessionOptions.WithSession(
                    ClaudeSessionOptions.BuildArguments(@"C:\s p\mcp.json", @"C:\s p\primer.md"), SessionId, resume: true),
                prompt);

            var parsed = CommandLine.Split("claude.exe " + arguments);

            // the message follows the option which takes exactly one value, never a list option
            Assert.Equal(prompt, parsed[parsed.Length - 1]);
            Assert.Equal(@"C:\s p\primer.md", parsed[parsed.Length - 2]);
            Assert.Equal("--append-system-prompt-file", parsed[parsed.Length - 3]);
            Assert.Equal(new[] { "claude.exe", "--ide", "--resume", SessionId, "--mcp-config" }, Take(parsed, 5));
            Assert.Equal(ClaudeSessionOptions.PanelTools, parsed[Array.IndexOf(parsed, "--tools") + 1]);
        }

        [Fact]
        public void TheOrdinarySessionCarriesTheMessageAfterTheResumedId()
        {
            var prompt = SessionRestart.CarryOnPrompt(PackageId, PackageVersion, null);
            var arguments = ClaudeSessionOptions.WithPrompt(
                ClaudeSessionOptions.WithSession(ClaudeSessionOptions.IdeArgument, SessionId, resume: true),
                prompt);

            Assert.Equal(
                new[] { "claude.exe", "--ide", "--resume", SessionId, prompt },
                CommandLine.Split("claude.exe " + arguments));
        }

        static string[] Take(string[] values, int count)
        {
            var result = new string[count];
            Array.Copy(values, result, count);
            return result;
        }

        #endregion

        #region Deciding

        [Fact]
        public void AStartInTheSameFolderSoonAfterResumesTheConversation()
        {
            Assert.Equal(SessionId, SessionRestart.Decide(Record(), Folder, Closed.AddSeconds(20), Kept));
            Assert.Equal(SessionId, SessionRestart.Decide(Record(), Folder, Closed + SessionRestart.MaxAge, Kept));
        }

        [Fact]
        public void TheFolderIsComparedHoweverItIsWritten()
        {
            Assert.Equal(SessionId, SessionRestart.Decide(Record(), Folder.ToUpperInvariant() + @"\", Closed.AddSeconds(5), Kept));
        }

        [Fact]
        public void AStartInAnotherFolderStartsFresh()
        {
            Assert.Null(SessionRestart.Decide(Record(), @"C:\work\other", Closed.AddSeconds(5), Kept));
        }

        [Fact]
        public void AStartTooLongAfterStartsFresh()
        {
            Assert.Null(SessionRestart.Decide(Record(), Folder, Closed + SessionRestart.MaxAge + TimeSpan.FromSeconds(1), Kept));
        }

        [Fact]
        public void ARecordFromTheFutureIsNotTrusted()
        {
            // A clock that went backwards says nothing about how recently the editor closed.
            Assert.Null(SessionRestart.Decide(Record(), Folder, Closed.AddMinutes(-1), Kept));
        }

        [Fact]
        public void NoRecordOrABrokenOneStartsFresh()
        {
            Assert.Null(SessionRestart.Decide(null, Folder, Closed, Kept));
            Assert.Null(SessionRestart.Decide(Record(sessionId: "not a session"), Folder, Closed, Kept));
            Assert.Null(SessionRestart.Decide(Record(folder: string.Empty), Folder, Closed, Kept));
        }

        [Fact]
        public void AConversationWithNothingSaidStartsFresh()
        {
            // Claude Code writes no transcript until something is said, and resuming an id it
            // never saved fails, which would leave the panel with a session that exited at once.
            Assert.Null(SessionRestart.Decide(Record(), Folder, Closed.AddSeconds(5), id => false));
        }

        [Theory]
        [InlineData("ReloadEditor", true)]
        [InlineData("ManagePackages", true)]
        [InlineData("OpenGallery", true)]
        [InlineData("InstallPackage", true)]
        [InlineData("Exit", false)]
        [InlineData(null, false)]
        [InlineData("", false)]
        public void OnlyAnEditorThatIsComingBackLeavesARecord(string editorResult, bool restart)
        {
            Assert.Equal(restart, SessionRestart.IsRestart(editorResult));
        }

        #endregion

        #region Storing

        [Fact]
        public void ARecordIsFoundUntilItIsTakenAndTakenOnce()
        {
            SessionRestart.Save(records, Record());

            var found = SessionRestart.Find(records, Folder, Closed.AddSeconds(5));
            Assert.NotNull(found);
            Assert.Equal(SessionId, found.SessionId);
            Assert.Equal(Folder, found.Folder);
            Assert.Equal(Closed, found.SavedUtc);
            Assert.True(found.PanelShowing);

            Assert.NotNull(SessionRestart.Take(records, Folder, Closed.AddSeconds(6)));
            Assert.Null(SessionRestart.Take(records, Folder, Closed.AddSeconds(7)));
            Assert.Null(SessionRestart.Find(records, Folder, Closed.AddSeconds(8)));
        }

        [Fact]
        public void TheInstalledPackageIsStoredWithTheRecord()
        {
            SessionRestart.Save(records, new RestartRecord(SessionId, Folder, Closed, true, PackageId, PackageVersion));

            var found = SessionRestart.Take(records, Folder, Closed.AddSeconds(5));
            Assert.Equal(PackageId, found.InstallPackageId);
            Assert.Equal(PackageVersion, found.InstallVersion);

            SessionRestart.Save(records, Record());
            Assert.False(SessionRestart.Take(records, Folder, Closed.AddSeconds(5)).HasInstall);
        }

        [Fact]
        public void ARecordWrittenBeforeInstallsWereNotedStillLoads()
        {
            Directory.CreateDirectory(records);
            File.WriteAllText(
                SessionRestart.RecordPath(records, Folder),
                "sessionId=" + SessionId + "\r\n" +
                "folder=" + Folder + "\r\n" +
                "savedUtc=2026-12-08T10:00:00.0000000Z\r\n" +
                "panelShowing=true\r\n");

            var found = SessionRestart.Take(records, Folder, Closed.AddSeconds(5));
            Assert.NotNull(found);
            Assert.Equal(SessionId, found.SessionId);
            Assert.True(found.PanelShowing);
            Assert.False(found.HasInstall);
            Assert.Equal(SessionId, SessionRestart.Decide(found, Folder, Closed.AddSeconds(5), Kept));
        }

        [Fact]
        public void EachFolderHasARecordOfItsOwn()
        {
            SessionRestart.Save(records, Record());
            SessionRestart.Save(records, Record(folder: @"C:\work\other", sessionId: Guid.NewGuid().ToString()));

            Assert.Equal(SessionId, SessionRestart.Take(records, Folder, Closed).SessionId);
            Assert.NotNull(SessionRestart.Take(records, @"C:\work\other", Closed));
        }

        [Fact]
        public void AnExpiredRecordIsDeletedWhenItIsFoundAndWhenAnotherIsWritten()
        {
            SessionRestart.Save(records, Record());
            Assert.Null(SessionRestart.Find(records, Folder, Closed.AddHours(1)));
            Assert.Empty(Directory.GetFiles(records));

            SessionRestart.Save(records, Record());
            SessionRestart.Save(records, Record(folder: @"C:\work\other", saved: Closed.AddHours(1)));
            Assert.Single(Directory.GetFiles(records));
        }

        [Fact]
        public void TheRecordIsKeptUnderLocalApplicationData()
        {
            Assert.Equal(
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Bonsai.ClaudeCode",
                    "Restart"),
                SessionRestart.RecordFolder);
        }

        [Fact]
        public void ATranscriptIsLookedForInEveryProjectFolder()
        {
            var projects = Path.Combine(records, "projects");
            Directory.CreateDirectory(Path.Combine(projects, "C--work-rig"));
            Assert.False(SessionRestart.TranscriptExists(projects, SessionId));

            File.WriteAllText(Path.Combine(projects, "C--work-rig", SessionId + ".jsonl"), "{}");
            Assert.True(SessionRestart.TranscriptExists(projects, SessionId));
            Assert.False(SessionRestart.TranscriptExists(Path.Combine(records, "missing"), SessionId));
        }

        #endregion

        #region Command line

        [Fact]
        public void ANewConversationIsStartedUnderItsOwnId()
        {
            var arguments = ClaudeSessionOptions.WithSession(
                ClaudeSessionOptions.BuildArguments(@"C:\s\mcp.json", @"C:\s\primer.md"), SessionId, resume: false);

            Assert.StartsWith("--ide --session-id " + SessionId + " --mcp-config ", arguments);
            Assert.EndsWith("--append-system-prompt-file \"C:\\s\\primer.md\"", arguments);
        }

        [Fact]
        public void AConversationLeftByARestartIsResumed()
        {
            Assert.Equal(
                "--ide --resume " + SessionId,
                ClaudeSessionOptions.WithSession(ClaudeSessionOptions.IdeArgument, SessionId, resume: true));
        }

        [Fact]
        public void NoIdLeavesTheCommandLineAsItWas()
        {
            Assert.Equal(ClaudeSessionOptions.IdeArgument, ClaudeSessionOptions.WithSession(ClaudeSessionOptions.IdeArgument, null, resume: false));
        }

        [Fact]
        public void EveryNewConversationGetsADifferentWellFormedId()
        {
            var first = SessionRestart.NewSessionId();
            var second = SessionRestart.NewSessionId();
            Guid parsed;
            Assert.True(Guid.TryParse(first, out parsed));
            Assert.NotEqual(first, second);
            Assert.Equal(36, first.Length);
        }

        #endregion
    }
}
