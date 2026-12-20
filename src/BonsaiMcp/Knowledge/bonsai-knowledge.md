# Bonsai knowledge base

Verified Bonsai behaviour, served by the getBonsaiKnowledge tool. Every entry traces to Bonsai
source, the official documentation, a release note, a tracked issue or a device specification, and
the source line says which.

How to add an entry. Copy the shape below. Ids are stable and never reused, so a new fact in an
existing area takes the next free number. Tags are lowercase words someone might actually type, three
to six of them, reused from the tags already in this file wherever one fits. The body is two or three
plain sentences: what is true, what goes wrong if you ignore it, what to do instead. The source line
is required. No citation, no entry.

    ## AREA9
    tags: first, second, third
    Two or three sentences.
    source: where this was verified

Format rules for the parser: an entry starts with `## ` at the start of a line, the next line starts
with `tags:`, the last line of the entry starts with `source:`, and everything between them is the
body. Blank lines separate entries. Anything before the first `## ` is this preamble and is ignored.
No em dashes, no en dashes, and no hyphen used as sentence punctuation: a model reads this text.

## EXT1
tags: extensions, csharp, errors
Bonsai compiles script extensions, which are Extensions/*.cs, with the CodeDOM C# 5 compiler in every
release up to 2.9.3, not with Roslyn, so newer syntax fails at load with CS1056, CS1525, CS1519,
CS1002, CS1003, CS1026 or CS0103. String interpolation gives CS1056, ?. gives CS1525, nameof gives
CS0103, expression bodied members and auto property initializers give CS1519 or CS1002, and out var,
using var and pattern matching give CS1026 and CS1002. Write C# 5 only: string.Format instead of
interpolation, an explicit null check instead of ?., and `as` plus a null test instead of `is T x`.
source: ScriptExtensionsProvider.cs:164-166; bonsai-rx.org scripting extensions docs; each construct compiled with the .NET Framework 4.8 csc.exe, which supports up to C# 5, 2026-12-19

## EXT3
tags: extensions, csharp, packages
A successful dotnet build and a LangVersion in Extensions.csproj prove nothing about what Bonsai will
accept. Bonsai reads that csproj only for PackageReference ids, AllowUnsafeBlocks and UseWindowsForms,
then compiles Extensions/**/*.cs itself with only /unsafe and /optimize, ignoring DefineConstants
(#2121). Load the top level workflow in Bonsai to test a script extension. Library repositories that
ship package operators are the exception, where dotnet build is the real build.
source: ScriptExtensionsProjectMetadata.cs:55,70-83, ScriptExtensionsProvider.cs:93,147-154; issue #2121

## EXT4
tags: extensions, errors, editor
Script compile errors go only to stderr, and Bonsai then runs on without the Extensions assembly. What
you see instead is a red placeholder node or "proxy for the unknown type", which looks like a missing
package. Launch Bonsai from a terminal when debugging extensions so the real error is visible.
source: ScriptExtensionsProvider.cs:167-179; bonsai-rx.org scripting extensions docs

## EXT5
tags: extensions, environment
Compilation is skipped silently unless both Extensions.csproj sits in the workflow directory and at
least one .cs file exists under Extensions/. Loose .cs files with no csproj are never compiled and
nothing is reported. Create the csproj before expecting any script to load.
source: ScriptExtensionsProvider.cs:87-94

## EXT6
tags: extensions, editor
Scripts compile once per editor process, into %TEMP%\Extensions.<GUID>\, with no cache. Reload
Extensions kills and relaunches the editor child, requires a saved workflow and loses undo history,
and a newly added script node stays a placeholder reading "Extensions must be reloaded" until that
happens. Save the workflow first, then reload.
source: EditorForm.cs:2369-2382, ScriptComponentEditor.cs:206-262; issue #1834

## EXT7
tags: extensions, errors
An extension operator class must be public. Saving a workflow that contains a non public extension
type throws.
source: WorkflowBuilder.cs:206-211

## EXT8
tags: extensions, packages
PackageReferences in Extensions.csproj resolve only against packages installed in the Bonsai
environment, and references to non Bonsai packages are ignored silently (#2032). Generated code naming
an external type, for example Harp.Behavior.DigitalOutputs, fails with CS0234 when the matching
package is absent from the environment. Install the package in the environment, not only in the
csproj.
source: ScriptExtensionsProvider.cs:30-77,100-116; issue #2032

## EXT9
tags: extensions, packages, versions
Bonsai rewrites Extensions.csproj additively and only upward: it creates a net472 template when one is
missing and bumps PackageReference versions up, never down (#2275). The csproj therefore drifts above
Bonsai.config, so IntelliSense offers different types from the ones the workflow will run. Trust
Bonsai.config for the runtime version. Files damaged by the pre 2.9.0 newline stripping bug (#2055)
are not repaired (#2276).
source: ScriptExtensionsProjectMetadata.cs:28-38,100-108; issues #2275, #2055, #2276

## EXT10
tags: extensions, namespaces, xml
Extension types serialize as clr-namespace:<Namespace>;assembly=Extensions, and a class in the global
namespace as clr-namespace:;assembly=Extensions. Moving a class to another namespace breaks the xmlns
of every workflow that references it, and the node loads as a placeholder. Change the workflow xmlns
in the same edit as the namespace.
source: WorkflowBuilder.cs:742-837, the type resolution path described in XML1

## EXT13
tags: extensions, editor, versions
Smaller extension traps: collection properties need Reload Extensions before the property grid
initialises them (#2652), System.Design could not be referenced before 2.9.2 (#2693), debugging works
only through Visual Studio Attach to Process and not VS Code, and Mono on Linux accepts newer C# than
Windows does, so a script can compile on one operating system only (#2031).
source: issues #2652, #2693, #2031

## EXT14
tags: extensions, csharp, versions
The C# 5 ceiling ends with PR #2707, merged to main on 2026-11-18 and not yet in a release. It
compiles out of process with Roslyn through a portable .NET 8 Bonsai.Build tool, which makes
LangVersion load bearing, caches output in .bonsai/Build (gitignore it) and makes the .NET 8 runtime a
requirement (#2723). Until a release ships it, assume C# 5.
source: PR #2707; issue #2723

## EXT15
tags: extensions, csharp, operators
The editor's template for a new CSharpTransform node writes: `using Bonsai; using System; using
System.ComponentModel; using System.Collections.Generic; using System.Linq; using
System.Reactive.Linq; [Combinator] [Description("")]
[WorkflowElementCategory(ElementCategory.Transform)] public class TransformScript { public
IObservable<int> Process(IObservable<int> source) { return source.Select(value => value); } }`. Bonsai
calls the public method named Process, and the class sits in the global namespace (EXT10). The
template copies the upstream output type into both places, so change the return type to what the
transform produces, and keep the body C# 5 (EXT1).
source: ScriptComponentEditor.cs:160-198 and CSharpScript.cs:87-95 at tag 2.9.3; CombinatorAttribute.cs:45

## EXT16
tags: extensions, csharp, operators, sinks
The other script templates change only the category and the body. CSharpSource writes `public
IObservable<int> Process()` returning `Observable.Return(0)`, CSharpSink keeps the input type and
returns `source.Do(value => Console.WriteLine(value))`, and CSharpCombinator returns `source`. The
editor offers to save the file in Extensions as the category plus Script, such as SinkScript.cs, adds
usings for Bonsai, System, System.ComponentModel, System.Collections.Generic, System.Linq,
System.Reactive.Linq and the input type's namespace, and the node stays a placeholder until
Extensions are reloaded (EXT6).
source: ScriptComponentEditor.cs:24,112,137-141,160-198 and CSharpScript.cs:13,48-105 at tag 2.9.3

## XML1
tags: xml, namespaces, serialization
Types bind through the xsi:type prefix, mapped to clr-namespace:<Namespace>;assembly=<Assembly> and
loaded with Assembly.Load. The prefix is only a label: the URI is what binds. The root element is
<WorkflowBuilder Version="..." xmlns="https://bonsai-rx.org/2018/workflow">, and generic arguments go
in a TypeArguments attribute with its own bracket grammar. Declare the namespace on the root or the
node loads as a placeholder.
source: WorkflowBuilder.cs:742-837,1429-1462

## XML2
tags: xml, serialization, operators
Combinators and builders serialize differently. A [Combinator] class is written
<Expression xsi:type="Combinator"><Combinator xsi:type="rx:Timer" />, with its property elements in
the combinator's own namespace such as <rx:DueTime>. An ExpressionBuilder subclass is the Expression
element itself. Call getOperator for the exact XML rather than guessing which form applies.
source: CombinatorBuilder.cs:14,41-48

## XML3
tags: xml, namespaces
Prefixes come from the assembly level XmlNamespacePrefixAttribute, and namespaces without one get
positional p1, p2 and so on. Only namespaces actually in use are declared, duplicates gain a suffix
such as rx2, and sys and scg are special cased for System and System.Collections.Generic. A pN prefix
is not stable vocabulary: read the declaration on the root, never assume it.
source: WorkflowBuilder.cs:322-359

## XML4
tags: xml, namespaces, packages
Standard prefixes: rx Bonsai.Reactive in assembly Bonsai.Core, cv Vision, drw Vision.Drawing, dsp Dsp,
gl Shaders, gli Shaders.Input, glr Shaders.Rendering, al Audio, osc Osc, io Bonsai.IO in assembly
Bonsai.System rather than Bonsai.IO, port Bonsai.IO.Ports, res Bonsai.Resources, wie Windows.Input,
scr Scripting.Expressions, num Numerics, gui Gui, zg Gui.ZedGraph, and ui and viz Design.
source: the XmlNamespacePrefix assembly attributes of the installed packages

## XML5
tags: xml, subjects, errors
A bare xsi:type="PublishSubject", and the same for BehaviorSubject, AsyncSubject, ReplaySubject and
ResourceSubject, binds an obsolete builder in the default workflow namespace and draws hatched. Write
rx:PublishSubject with xmlns:rx="clr-namespace:Bonsai.Reactive;assembly=Bonsai.Core". Bare
SubscribeSubject and MulticastSubject are correct and need no prefix.
source: Bonsai.Core Expressions/*SubjectBuilder.cs, their XmlType and Obsolete attributes

## XML6
tags: xml, subjects
BehaviorSubject has two forms and mixing them breaks the file. The declaration is a source:
TypeArguments="sys:Boolean" plus <rx:Name>, and no input edge. The publication is a subject builder
sitting on a stream: <Name> unprefixed, no TypeArguments, fed by an edge.
source: Bonsai.Reactive BehaviorSubject.cs:18,42

## XML7
tags: xml, errors, serialization
A workflow that opens fine proves little. XmlSerializer ignores unknown property elements silently,
and a type that cannot be resolved becomes a fabricated UnknownTypeBuilder placeholder with the real
load error buried in its Description, round tripping back to the original type name on save. Build the
workflow to find out whether it is actually correct.
source: WorkflowBuilder.cs:507-590,927-949

## XML8
tags: xml, errors, properties
Invalid enum values do fail, unlike unknown property elements: an obsolete enum value stops the file
loading at all (#2159, open). Unknown built in core types do not round trip as unknown types (#606).
source: issues #2159, #606

## XML9
tags: xml, versions
The Version header is the writing Bonsai.Core version, and readers never gate on it. A file older than
2.9.0 is upgraded in memory with a warning and its file name is cleared, so it must be saved again. A
newer file opens with no warning at all, its unknown types become placeholders, and saving stamps the
older version over it. Check the header before editing a file that came from another machine.
source: WorkflowBuilder.cs:122-227, ElementStore.cs:56-61, UpgradeHelper.cs:104-115

## XML10
tags: xml, editor
XML comments do not survive the editor round trip, because the file is deserialized into objects and
written back out from them. Use an Annotation node for anything that has to stay in the file.
source: the round trip at WorkflowBuilder.cs:507-590 described in XML7

## XML11
tags: xml, properties, serialization
Workflow files and CLI values are invariant culture. TimeSpans serialize as XSD durations through
shadow string properties, so PT1S and not 00:00:01, and enums serialize as names. The property grid
edits in the current culture, so decimal comma confusion lives in the user interface, not in the file.
source: Bonsai.Reactive Timer.cs:24-57, IncludeWorkflowBuilder.cs:205

## XML12
tags: xml, graph, editing
Edges index nodes by position. <Nodes> is insertion order and <Edge From="0" To="1" Label="Source1" />
uses zero based indices into it, so inserting or removing a node shifts every later index and every
edge that names one. After renumbering by hand, delete the layout sidecar, which matches nodes by
position too (see ED7).
source: ExpressionBuilderGraphExtensions.cs:1366-1378, ExpressionBuilderArgument.cs:67-80

## XML14
tags: xml, editor, properties, git
Never commit a workflow that was saved while it was running. Running values are persisted on save,
including externalized properties driven by the workflow itself (#2248, open), and the stale literal
becomes the real value as soon as a mapping is lost. Leave operator defaults or obvious sentinels for
anything that is configured at run time.
source: issue #2248

## XML15
tags: xml, includes, editing
Greps over Bonsai XML mislead. An include is <Expression xsi:type="IncludeWorkflow" Path="...">, so
the pattern IncludeWorkflow Path= matches nothing, and a subject declaration uses <rx:Name> while a
publication uses <Name>. Treat an empty grep over workflow XML as suspect and check the real element
shape first.
source: IncludeWorkflowBuilder serialization and the combinator form in XML2

## XML16
tags: xml, properties, mapping
Externalized property rules: duplicate externalized names in one scope are rejected, a DisplayName
containing spaces breaks saving a workflow extension (#2398, open), and removing a property from a C#
operator makes the workflow fail to load until every mapping that names it is deleted too.
source: bonsai-rx.org property mapping docs; issue #2398

## XML17
tags: xml, serialization, versions
Serialization edge cases fixed in 2.9.2: two same named types from different namespaces as generic
arguments, for example the DigitalInput enums of two Harp packages, ran but failed on save or copy
(#2654), and one failed save poisoned the serializer cache for the rest of the session (#2656).
Duplicate xmlns prefixes can still throw on save (#897, open).
source: issues #2654, #2656, #897

## XML18
tags: xml, namespaces, packages
The mscorlib, System, System.Core and System.Drawing namespaces are force mapped to .NET Framework 4.0
identities, so they need no Bonsai.config entry. Every other assembly named in an xmlns must be
present in the environment.
source: WorkflowBuilder.cs:1410-1416

## XML19
tags: xml, versions
Files written before 2018 use the https://horizongir.org/bonsai namespace, are converted by XSLT on
read, and are rewritten wholesale when saved. Copy and paste between workflows is XML text on the
clipboard, which is how snippets are shared.
source: WorkflowBuilder.cs:596-673; 2.9.0 release notes

## XML20
tags: xml, operators, editing, errors
Call getOperator for every operator before writing it into a workflow, not only the unfamiliar ones.
In a rehearsal a model looked up two of nine operators and guessed the rest, and a guessed property
or a chain of mismatched types still loads (XML7) and fails only at build. getOperator gives the
summary, the properties with types and defaults, the xmlns and the exact XML, and a name in two
packages, such as Threshold in Bonsai.Vision and Bonsai.Dsp, comes back with both. Workflows already
in the folder are examples to check, not chains to copy: they can be wrong.
source: BonsaiTools.cs getOperator; CatalogueFormatter.cs FormatOperator; observed in panel rehearsals, December 2026

## INC1
tags: includes, paths, errors
Relative include paths resolve against the top level workflow's directory, at every nesting depth,
including includes inside included files. Loading is a bare File.OpenRead against the process working
directory, which the bootstrapper sets to the opened workflow's folder. There is no search path and
the Extensions folder is not probed: the literal path exists, or the build fails with "The specified
workflow could not be found".
source: IncludeWorkflowBuilder.cs:354-359, Program.cs:283-292

## INC2
tags: includes, editor
Never open an included workflow on its own to check it. Its own folder becomes the base, so its
relative includes and its Extensions folder resolve somewhere else, producing missing includes and
hatched nodes that are artefacts of how you opened it. Load check from the top level workflow.
source: the resolution rule at IncludeWorkflowBuilder.cs:354-359 described in INC1

## INC3
tags: includes, paths
Path forms: an extensionless path gets .bonsai appended, and a non rooted path containing a colon is
an embedded resource written Assembly:Rest.Of.Name, where the colon becomes a dot in the manifest name
and an empty assembly part throws. The editor writes backslash relative paths for files under the
project folder and absolute paths otherwise, and paths are not normalized across platforms (#1741).
source: IncludeWorkflowBuilder.cs:300-351, PathConvert.cs:21-33; issue #1741

## INC4
tags: includes, subjects, scope
Includes do not scope subjects. Two instances of an include that declares a subject collide with "A
variable with the specified name 'X' already exists", and an include can see its includer's subjects.
Wrap a reusable include's body in Defer so each invocation gets its own copy.
source: IncludeContext.cs; BuildContext.cs:50-99

## INC5
tags: includes, errors
Self inclusion is detected only by exact path equality up the include chain, so two spellings of the
same file are not caught. Circular top level includes corrupted editor state before 2.9.0 (#2234).
source: IncludeWorkflowBuilder.cs:362-375; issue #2234

## INC6
tags: includes, editor
Edits to an included file are picked up on the next build or validate, not live, because reload keys
on the file write time. Embedded resource includes load once per builder instance. Rebuild after
editing an include.
source: IncludeWorkflowBuilder.cs:387-409

## INC7
tags: includes, properties, mapping
Include property overrides are per instance and can vanish. They live as raw XML on the include node
in the including file, and on save an override is written only when every node mapped to it holds the
same value, otherwise it is dropped silently. Includes are read only in the editor, and Ungroup turns
one into an inline GroupWorkflow copy.
source: IncludeWorkflowBuilder.cs:153-209,283-298; bonsai-rx.org editor docs

## INC8
tags: includes, extensions, editor, mapping
When a workflow has repeated sections, propose saving one copy as a reusable workflow with
saveAsWorkflow and including it in place of the other copies, and make the change only after the user
agrees. In
editWorkflow, group one copy, then saveAsWorkflow the group with a name: that writes
Extensions\Name.bonsai, as the editor's Save As Extension command does, and replaces the group with an
IncludeWorkflow node. Delete each other copy, createInclude the same path in its place and reconnect
it. Externalized properties become include properties, so values that differ between copies become
per node overrides. Set the overrides in a later editWorkflow call. Includes do not scope subjects
(INC4).
source: EditorForm.cs SaveWorkflowExtension; WorkflowEditingService.cs SaveAsWorkflow

## INC9
tags: includes, sinks, logging, extensions
Included workflows do computation only: keep CsvWriter and other file sinks out of an Extensions
include, emit its results through a WorkflowOutput, and do the saving in the top level workflow that
includes it. This is a design convention, not an engine constraint, since Bonsai builds a sink in an
include like any other node. It keeps the include reusable and every file name in one place, and it
stops two instances of the include from writing to the same file (RT30). A workflow has at most one
WorkflowOutput and it must be a terminal node, with no successors, so join several results with Zip
or CombineLatest first.
source: project convention; IncludeWorkflowBuilder.cs:433-434, ExpressionBuilderGraphExtensions.cs:969-981

## INC10
tags: includes, properties, mapping, editing
An include exposes a property only through an ExternalizedMapping node at the included file's top
level: <Expression xsi:type="ExternalizedMapping"><Property Name="DueTime" DisplayName="Delay"
/></Expression>, with an <Edge> to the operator owning DueTime. DisplayName is optional and names the
include property. editWorkflow can add an empty mapping with createNode ExternalizedMapping, the
toolbox name without Builder, but cannot fill it: setProperty refuses its get only
ExternalizedProperties as read only. With the user's agreement, edit the saved file, or ask the user
to right click the node and choose Externalize Property. The includer sets <Delay>PT1S</Delay> on
the include node (INC7).
source: ExternalizedMappingBuilder.cs:16-29, ExternalizedMapping.cs:9-28, ExternalizedPropertyDescriptor.cs:26; Bonsai.Core.Tests IncludeWorkflow/SharedProperties/NestedOperator.bonsai; WorkflowElementLoader.cs:20-27,66-75; EditorForm.cs:765-786; WorkflowGraphView.cs:1456-1482; WorkflowEditingService.cs:477-507,870-873

## INC11
tags: includes, paths, headless, cli
A run with --no-boot keeps the caller's working directory. Normally the bootstrapper starts the editor,
or the --no-editor player, as a child whose working directory is the workflow's folder, which is what
relative include paths resolve against (INC1). With --no-boot there is no child and nothing changes the
directory, so a --no-boot --no-editor run resolves relative includes and compiles Extensions/*.cs
scripts from wherever it was started. Compiled assemblies in the workflow's own Extensions folder are
still registered, because that path is built from the absolute workflow path. Start the run from the
workflow's folder, or drop --no-boot.
source: Program.cs:63,102,120-126,165-181,270-316, ConfigurationHelper.cs:198-223, WorkflowRunner.cs, ScriptExtensionsProvider.cs:85 and IncludeWorkflowBuilder.cs:354 at tag 2.9.3

## PKG1
tags: packages, environment, git
Reproducibility rests on .bonsai/Bonsai.config plus NuGet.config: commit both, and gitignore Packages,
*.exe and *.exe.settings. Running bonsai --init creates the environment and scrapes dependencies from
every *.bonsai file below it.
source: bonsai-rx.org environments docs; Program.cs:200-230

## PKG2
tags: packages, environment, cli
The environment is chosen by location: the nearest .bonsai/Bonsai.config above the workflow wins,
including on double click since 2.9.0 (#2315), and that environment's own Bonsai.exe is re executed
unless --no-env is passed. A workflow under docs/workflows/ therefore runs in the repository
environment, not in one of its own.
source: EnvironmentSelector.cs:88-127; issue #2315

## PKG3
tags: packages, versions, environment
Version pinning is three way: the launcher exe, the Bonsai package pin in Bonsai.config, and the
workflow Version headers. The launcher checks an environment's bootstrapper against a hardcoded SHA256
table and rejects unknown pins with "unsupported bootstrapper version". Keep the launcher
ProductVersion equal to the pin. A 2.9.1 launcher rejecting a 2.9.0 environment was a regression fixed
in 2.9.2.
source: EnvironmentSelector.cs:31-47,176-208; 2.9.2 release notes

## PKG4
tags: packages, versions, errors
Updating the Bonsai package replaces Bonsai.exe on disk and leaves a Bonsai.exe.old backup. The 2.9.2
bootstrapper was broken (#2713), so an environment updated to it through the package manager fails
with "Could not load file or assembly 'Bonsai.Configuration'". Restore .bonsai/Bonsai.exe.old, or move
to 2.9.3.
source: PackageConfigurationUpdater.cs:470-482; issue #2713

## PKG5
tags: packages, environment, headless, errors
A --no-editor restore installs only the packages Bonsai.config lists, not their dependencies, and
still exits 0. The editor then fails later with FileNotFoundException on OpenCV.Net, OpenTK, ZedGraph
or System.Linq.Dynamic.Core. Compute the dependency closure from the nuspecs, or restore through the
package manager interface, and never run two bootstraps at once.
source: five independent lab reports; not confirmed against Bonsai source

## PKG6
tags: packages, environment
Bonsai.config anatomy: Packages is the restore manifest, AssemblyReferences lists the assemblies the
toolbox scans, AssemblyLocations maps a name plus processorArchitecture to a path under Packages/, and
LibraryFolders holds the native DLL directories per architecture. Extensions folders are runtime only.
Opening the package manager rewrites locations to forward slashes, and restoring from GitHub Packages
lowercases ids.
source: PackageConfiguration.cs:18-43, PackageConfigurationUpdater.cs:51-83

## PKG7
tags: packages, environment, errors
Assembly conflicts throw at install and shadow at load. Two packages providing the same assembly name
and architecture from different locations throw during install, while at load the first registration
wins, so a stale Bonsai.config entry silently shadows an Extensions or --lib DLL. Resolution tries
MSIL first, then the process architecture.
source: PackageConfigurationUpdater.cs:209-216, ConfigurationHelper.cs:55-70,217-222

## PKG8
tags: packages, environment
Patching a DLL inside Packages/ is reverted by the next package operation, and an installed copy of a
package you are developing shadows your compiled source (see PKG7). Bump the version of a locally
repacked package instead of overwriting it, and delete .bonsai/Packages/<id>.<version>/ to force a
reinstall.
source: bonsai-rx.org create package docs; PackageConfigurationUpdater.cs:209-216

## PKG9
tags: packages, environment
Feeds: nuget.org only, since MyGet went away in 2.9.0. A package appears in the manager only when it
declares PackageType BonsaiLibrary, plus Dependency, or BonsaiGallery. GitHub Packages needs a classic
personal access token with read:packages written literally into a gitignored .bonsai/NuGet.config,
because %VAR% expansion fails when Bonsai is started from Explorer.
source: 2.9.0 release notes, create package docs; Constants.cs:12-14

## PKG10
tags: packages, includes
A library package that embeds workflows embeds them as resources, so the package must be rebuilt after
every workflow edit. It must also declare every Bonsai package its embedded workflows use, and its
version must be bumped between releases or the environment keeps the old copy.
source: bonsai-rx.org create package docs

## PKG11
tags: packages, versions
Bonsai.Scripting.Expressions, which provides ExpressionTransform, moved to the
bonsai-rx/expression-scripting repository in 2.9.1 (PR #2439) and ships 2.10.x alongside core 2.9.x.
The Extensions compiler stayed in core. File ExpressionTransform issues in the new repository.
source: PR #2439

## PKG12
tags: versions, packages
Release timeline: 2.9.0 on 2025-06-03 brought the layout move, the NuGet migration, package types and
the local environment on double click; 2.9.1 on 2026-07-06 brought the WithLatestFrom fix, the
scripting split, --debug and layout robustness; 2.9.2 on 2026-11-12 brought serialization and CsvWriter
fixes and a broken bootstrapper; 2.9.3 on 2026-11-17 is the hotfix. Check the pin in Bonsai.config
before relying on any of those fixes.
source: Bonsai release notes

## PKG13
tags: packages, versions
Native dependencies pin versions hard. Bonsai.Sleap and DeepLabCut need tensorflow.dll beside Bonsai,
and Sleap on GPU needs CUDA 11.3 with cuDNN 8.2; Bonsai.Vimba needs Vimba SDK 5.1.0; some vendor
capture modules need --noboot. The Basler camera package is Bonsai.Pylon and its operator is
PylonCapture.
source: the package READMEs and nuget listings

## PKG14
tags: packages, operators, install, editor, errors
An operator missing from the catalogue belongs to a package the environment lacks, and a workflow that
names it anyway loads as a placeholder and fails to build. Install the package through Tools, Manage
Packages in the editor, or with installPackage once the user agrees, which confirms in an editor dialog.
Either way the package manager resolves the dependencies, records them in .bonsai/Bonsai.config and
restarts the editor on the same workflow, and a session running in the editor's own panel carries on after the restart.
Never add a package to Bonsai.config by hand, because a restore installs listed packages without
their dependencies.
source: Bootstrapper.cs:120-156; PackageExtensions.cs:138-148; EditorForm.cs:2426-2430; Program.cs:335-347; PackageInstallService.cs

## PKG15
tags: packages, operators, install
Bonsai.StarterPack depends on Bonsai.Arduino, Bonsai.Audio, Bonsai.Osc, Bonsai.Shaders.Design,
Bonsai.Vision.Design, Bonsai.Dsp.Design, Bonsai.System.Design, Bonsai.Design.Visualizers,
Bonsai.Windows.Input and Bonsai.Scripting.Expressions.Design, so one install brings all of them and
their runtime packages. An environment built from a short package list, as most project environments
are, can lack any of them, so check the catalogue before writing an operator from these packages.
source: Bonsai.StarterPack.csproj at the 42.42.42 fork build, 2026-12-02

## PKG16
tags: packages, operators, install
Bonsai.Core provides the Rx operators under the rx prefix (Bonsai.Reactive), among them Timer, Sample,
Zip, CombineLatest, WithLatestFrom, Merge, Concat, SelectMany, Take, Skip, Delay, Throttle,
BufferCount, WindowTime, Scan, Accumulate, Count, Timestamp, TimeInterval, PublishSubject,
BehaviorSubject, ReplaySubject, CreateObservable and Defer, and the default namespace builders such as
SubscribeSubject, MulticastSubject, GroupWorkflow, IncludeWorkflow, WorkflowInput, WorkflowOutput,
PropertyMapping, ExternalizedMapping, MemberSelector, Format, Parse and the arithmetic and comparison
operators. Every environment has it.
source: generated by bonsai-mcp scan of Bonsai.Core 42.42.42-dev0, 2026-12-02

## PKG17
tags: packages, operators, install
Bonsai.System provides CsvReader, CsvWriter, ReadAllText, WriteAllText, ReadLine, WriteLine,
EnumerateFiles, GetFiles, GetFileName, GetDirectoryName, ChangeExtension, StartProcess and
GetEnvironmentVariable under the io prefix (Bonsai.IO), SerialRead, SerialReadLine, SerialWrite and
SerialWriteLine under port (Bonsai.IO.Ports), and LoadResources under res. It is in every default
environment, with Bonsai.System.Design for its visualizers.
source: generated by bonsai-mcp scan of Bonsai.System 42.42.42-dev0, 2026-12-02

## PKG18
tags: packages, operators, install
Bonsai.Dsp provides signal processing on OpenCV matrices under the dsp prefix, among them Buffer,
ConvertToArray, ConvertFromArray, ConvertScale, SelectChannels, ReferenceChannels, FrequencyFilter,
Butterworth, FirFilter, IirFilter, DiscreteFourierTransform, Magnitude, Average, Sum, Range, Rescale,
Threshold, DetectSpikes, FunctionGenerator, Decimate, MatrixReader, MatrixWriter, Split and Slice.
Audio, ephys and acquisition packages build on it, and it is in every default environment with
Bonsai.Dsp.Design.
source: generated by bonsai-mcp scan of Bonsai.Dsp 42.42.42-dev0, 2026-12-02

## PKG19
tags: packages, operators, install, vision
Bonsai.Vision provides image processing under the cv prefix, among them CameraCapture, FileCapture,
VideoWriter, ImageWriter, LoadImage, SaveImage, Grayscale, ConvertColor, Threshold, HsvThreshold,
RangeThreshold, Smooth, Crop, Resize, Flip, FindContours, BinaryRegionAnalysis, LargestBinaryRegion,
Centroid, BackgroundSubtraction, RoiActivity, Canny and OpticalFlow, and drawing such as CreateCanvas,
Circle, Rectangle, AddText and DrawCanvas under drw (Bonsai.Vision.Drawing). It is in every default
environment with Bonsai.Vision.Design.
source: generated by bonsai-mcp scan of Bonsai.Vision 42.42.42-dev0, 2026-12-02

## PKG20
tags: packages, operators, install, devices
Bonsai.Audio provides AudioCapture, AudioPlayback, AudioReader, AudioWriter, CreateAudioContext,
CreateSource, PlaySource, PauseSource, StopSource, RewindSource, UpdateSource, UpdateListener,
UpdateBuffer and AudioResources under the al prefix (clr-namespace:Bonsai.Audio;assembly=Bonsai.Audio).
It plays and records through OpenAL, so installing it also installs openal.redist 2.0.7 from
nuget.org. It is not in a default environment, and the Starter Pack includes it.
source: generated by bonsai-mcp scan of Bonsai.Audio 42.42.42-dev0, 2026-12-02; Bonsai.Audio.csproj:8-13

## PKG21
tags: packages, operators, install
Bonsai.Osc provides CreateUdpClient, CreateTcpClient, CreateTcpServer, SendMessage, ReceiveMessage,
Format and Parse under the osc prefix (clr-namespace:Bonsai.Osc;assembly=Bonsai.Osc), for Open Sound
Control to and from programs such as Max, TouchDesigner or SuperCollider. A Create operator reserves a
channel under its Name, and SendMessage and ReceiveMessage refer to it through Connection. It is not in
a default environment, and the Starter Pack includes it.
source: generated by bonsai-mcp scan of Bonsai.Osc 42.42.42-dev0, 2026-12-02

## PKG22
tags: packages, operators, install
Bonsai.Shaders provides OpenGL rendering under the gl prefix, among them CreateWindow, RenderFrame,
UpdateFrame, ShaderResources, MeshResources, TextureResources, DrawMesh, UpdateUniform, BindTexture,
UpdateTexture, CreateMesh, LoadImage, LoadVideo, StoreImage, CreatePerspectiveFieldOfView,
CreateLookAt, Translate, RotateY and Scale, and window input such as KeyDown, MouseMove and Mouse under
gli (Bonsai.Shaders.Input). Bonsai.Shaders.Design adds the visualizers and Bonsai.Shaders.Rendering
loads scenes. It is not in a default environment, and the Starter Pack includes it.
source: generated by bonsai-mcp scan of Bonsai.Shaders 42.42.42-dev0, 2026-12-02

## PKG23
tags: packages, operators, install, devices
Bonsai.Arduino provides CreateArduino, AnalogInput, AnalogOutput, DigitalInput, DigitalOutput,
InputPullUp, ServoOutput, SendSysex and ReceiveSysex under the ard prefix, talking the Firmata
protocol over the serial port named by PortName, so the board must run a Firmata sketch. It is not in
a default environment, and the Starter Pack includes it.
source: generated by bonsai-mcp scan of Bonsai.Arduino 2.9.0, 2026-12-02

## PKG24
tags: packages, operators, install, devices
Bonsai.Video provides VideoCaptureDevice, ScreenCaptureStream, MjpegStream, MjpegServer, JpegStream
and JpegServer under the vid prefix: DirectShow cameras, screen capture and network MJPEG streams, all
producing IplImage frames for Bonsai.Vision. It is a separate install, with Bonsai.Video.Design for its
visualizers.
source: generated by bonsai-mcp scan of Bonsai.Video 2.5.0, 2026-12-02

## PKG25
tags: packages, operators, install, harp
Bonsai.Harp provides Device, CreateMessage, Parse, Format, FilterRegister, FilterMessageType,
GroupByRegister, MessageWriter, FileDevice, CreateTimestamped, ConvertTimestamped, OffsetTimestamp,
SynchronizeTimestamp and the TimestampSubject, MulticastTimestamp, WithLatestTimestamp and
CommandSubject workflows. Device packages such as Harp.Behavior, Harp.SoundCard and Harp.LoadCells add
a Device, CreateMessage, Parse and Format of their own with typed registers, under their own prefix.
source: generated by bonsai-mcp scan of Bonsai.Harp 3.6.1 and Harp.Behavior 0.2.0, 2026-12-02

## PKG26
tags: packages, operators, install, devices
Each camera package has one capture source: SpinnakerCapture in Bonsai.Spinnaker for FLIR cameras,
PylonCapture in Bonsai.Pylon for Basler cameras, CameraCapture in Bonsai.Vision for any camera Windows
exposes, and VideoCaptureDevice in Bonsai.Video for DirectShow devices. The vendor packages also need
the vendor runtime installed on the machine, which no package manager installs.
source: generated by bonsai-mcp scan of Bonsai.Spinnaker 0.10.0, Bonsai.Pylon 0.4.0, Bonsai.Vision and Bonsai.Video, 2026-12-02

## PKG27
tags: packages, operators, install
Pose estimation packages: Bonsai.Sleap provides PredictPoses, PredictSinglePose, PredictCentroids,
PredictPoseIdentities, GetBodyPart, GetMaximumConfidencePoseIdentity and FindPoseIdentityMatching under
sleap, and Bonsai.DeepLabCut provides PredictPose, PredictPoseMaps, GetBodyPart, ConfidenceThreshold
and GetBoundingBox under dlc. Both run an exported model on each image and need the native
TensorFlow library (see PKG13).
source: generated by bonsai-mcp scan of Bonsai.Sleap 0.5.0 and Bonsai.DeepLabCut 0.4.0, 2026-12-02

## PKG28
tags: packages, operators, install
Scripting packages: Bonsai.Scripting.Expressions provides ExpressionTransform, ExpressionCondition,
ExpressionSink and ExpressionSource under scr and is in every default environment; Bonsai.Scripting.IronPython
provides PythonTransform, PythonSource and PythonSelectMany under ipy; Bonsai.Scripting.Python
provides CreateRuntime, GetRuntime, ObserveOnGIL and Set under py for CPython. The CSharpTransform family
belongs to the editor itself and needs no package.
source: generated by bonsai-mcp scan of Bonsai.Scripting.Expressions 2.10.0, Bonsai.Scripting.IronPython 2.9.0 and Bonsai.Scripting.Python 0.3.0, 2026-12-02; EditorForm.cs:427-433

## PKG29
tags: packages, operators, install, gui
Bonsai.Gui provides Button, CheckBox, Slider, TextBox, Label, ComboBox, ListBox, ToggleButton,
RadioButton, PropertyGrid, TableLayoutPanel, GroupBox and TabControl under gui, and Bonsai.Windows.Input
provides KeyDown, KeyUp, KeyState, MouseMove, MouseButtonDown, MouseButtonUp, MouseWheel, SendKeys and
SetCursorPosition under wie. VisualizerWindow is in Bonsai.Design. Windows.Input and Design are in
every default environment, while Bonsai.Gui is a separate install.
source: generated by bonsai-mcp scan of Bonsai.Gui 0.2.0, Bonsai.Windows.Input and Bonsai.Design 42.42.42-dev0, 2026-12-02

## PKG30
tags: packages, operators, install, devices
OpenEphys.Onix1 provides the ONIX acquisition operators under onix1: CreateContext, then Configure
operators such as ConfigureBreakoutBoard, ConfigureHeadstage64, ConfigureHeadstageNeuropixelsV2e and
ConfigureHeadstageRhs2116, then Data sources such as NeuropixelsV2eData, Rhd2164Data, Bno055Data,
DigitalInput and AnalogInput. Bonsai.Numerics provides CreateRandom, the math functions and
DescriptiveStatistics under num, and Bonsai.ZeroMQ provides Response, SendResponse and Router under zmq.
source: generated by bonsai-mcp scan of OpenEphys.Onix1 0.8.0, Bonsai.Numerics 0.10.0 and Bonsai.ZeroMQ 0.3.0, 2026-12-02

## PKG31
tags: packages, operators, namespaces
Several operator names exist in more than one package, so the name alone does not say what to install:
KeyDown and MouseMove are in Bonsai.Windows.Input and Bonsai.Shaders, Delay and Timer in Bonsai.Core
and Bonsai.Shaders, LoadImage in Bonsai.Vision and Bonsai.Shaders, Abs, Log and Exp in Bonsai.Dsp and
Bonsai.Numerics, and Device, Parse and Format in Bonsai.Harp and every Harp device package. Choose by
the data the operator handles and write the xmlns of that package.
source: generated by bonsai-mcp scan of the packages in PKG16 to PKG30, 2026-12-02

## SGEN6
tags: sgen, serialization, packages
Known open Bonsai.Sgen issues: YAML writes enum member names rather than values (#115), tuples cannot
be read (#135), a scalar union produces an empty class (#134), PT style durations throw (#85),
external types do not serialize to JSON (#67), and generic local models are unsupported (#136). Check
these before blaming the schema.
source: Bonsai.Sgen issues #115, #135, #134, #85, #67, #136

## ED1
tags: editor, cli, environment
Bonsai.exe is a two stage bootstrapper: the parent restores packages and spawns the editor as a child
over a named pipe. Kill the whole process tree of a PID you started. Killing by name takes down the
user's other editors, and killing only the parent leaves an orphaned child holding cameras and serial
ports open.
source: Program.cs:249-345

## ED2
tags: editor, extensions, packages
The editor process relaunches when a workflow in another directory is opened, on Reload Extensions,
and on returning from the package manager, the gallery or an export. Undo history and unsaved
visualizer state die with it. Save before doing any of those.
source: EditorForm.cs UpdateWorkflowDirectory, Program.cs:267-335

## ED3
tags: cli, headless, errors
A --no-editor run exits 0 even when the workflow errors, because only bootstrap failures return -1.
Parse stderr to decide whether a headless run actually succeeded.
source: WorkflowRunner.cs:88-97, Launcher.cs:140-159

## ED4
tags: cli, headless, layout
A --no-editor run is not headless when a layout file exists: it opens visualizer windows and a tray
icon. A truly headless run needs no layout, and --visualizer-layout picks one explicitly.
source: WorkflowRunner.cs:17-85,126-135

## ED5
tags: cli, properties
CLI semantics: --start starts with debugging and --start-no-debug is the plain run, with the
auto-generated aliases -p, -s and -snd. A -p:Name=Value targets the externalized display name,
converts in invariant culture, and reaches nested workflows through dotted named group paths, throwing
when the name is ambiguous. --export-image writes SVG, --info prints the resolved environment, and
--debug, added in 2.9.1, is a headless debugger.
source: Program.cs:71-106, CommandLineParser.cs:29-57, ExpressionBuilderGraphExtensions.cs:56-105

## ED6
tags: layout, editor, git
Since 2.9.0 layout sidecars live in .bonsai\Settings\<relative dir>\<name>.layout with a matching
.editor file. A legacy <name>.bonsai.layout beside the workflow is still read as a fallback and is
deleted after the next save. They hold visualizer state only, so they are safe to delete and right to
gitignore.
source: Project.cs:14-19,79-110, LayoutHelper.cs:18-26; PR #1956

## ED7
tags: layout, editor, errors
Layouts match nodes by position, so after renumbering or disabling nodes the editor can crash on open
and a --no-editor run can throw InvalidCastException in MashupControlVisualizerBase.Load. Delete the
layout after renumbering by hand. To block a branch while keeping the layout, use Skip with a huge
count instead of Disable.
source: lab reports, with guards added in #2213, #2603 and #2594

## ED8
tags: editor, timing, graph
Editor shortcuts: Ctrl+D disables a node rather than duplicating it and Shift+Ctrl+D re enables it,
Shift+drag onto a node disconnects it, and double click opens editors only while stopped, with
Ctrl+double click while running. Watch mode caps at 10 Hz and does not track individual subscriptions,
so never judge timing from it.
source: bonsai-rx.org editor docs

## ED9
tags: editor, extensions
Workflows under Extensions/ appear in the toolbox namespaced by their folder path, and files that fail
to parse are skipped silently. When the working directory is the install folder or a system folder,
file dialogs redirect to My Documents. The editor window title is the file name, then a star while
there are unsaved changes, then " (Running)" while it runs, then the word Bonsai.
source: Project.cs:26-41,117-146

## ED10
tags: headless, errors, graph
Test a workflow with Build(), not just by loading it. Duplicate subjects, missing subjects, mapping
type mismatches and unknown externalized names surface only at build, and hardware nodes touch nothing
until subscribe, so a build needs no hardware. A headless WorkflowBuildException names no node, and
disabling nodes to bisect is unreliable (see ED7).
source: BuildContext.cs:50-72

## ED13
tags: layout, headless, cli, errors
A layout entry that does not name a visualizer is dropped without any message. Only a WindowSettings
element carrying VisualizerTypeName is kept, so a hand written <WindowSettings Index="9" /> runs
cleanly under --no-editor and opens no window. Give it the root node position as Index and a type such
as Bonsai.Design.ObjectTextVisualizer for plain values. Visible defaults to true, Size and Location
are optional, and the window title is the node name.
source: VisualizerLayoutMap.cs:194-208 at tag 2.9.3; run on the 42.42.42 fork build, 2026-11-26

## ED14
tags: layout, headless, editor, operators
Since 2.9.0 the VisualizerWindow operator in Bonsai.Design stores a window request in the workflow
itself. Wire it downstream of the operator to display and the window opens at start, titled with its
Text, with optional Visible, Location, Size, WindowState and VisualizerType. Its presence alone makes a
--no-editor run open windows and a tray icon with no layout file, so prefer it to a layout sidecar
when a window must travel with the workflow.
source: VisualizerWindow.cs, WorkflowRunner.cs:188-189 at tag 2.9.3; run on the 42.42.42 fork build, 2026-11-26

## ED16
tags: headless, cli, layout
Closing the last visualizer window does not end a --no-editor run. The process pair stays alive on its
tray icon and keeps any hardware it holds, so a script that only closes windows leaks runs. Use Stop on
the tray icon, or stop both the bootstrapper and its child by pid.
source: run on the 42.42.42 fork build, 2026-11-26

## GUI1
tags: gui, operators, properties, mapping
Bonsai.Gui control builders such as ButtonBuilder and LabelBuilder are sources with no data input.
Their Text, Enabled, Visible and Font are driven only through a PropertyMapping and update the live
control. A button emits a string on each click and the value is its Name, not its Text. Labels and
panels never emit, so nothing wired downstream of them ever fires.
source: Bonsai.Gui 0.2.0 ControlBuilderBase.cs, ButtonBuilder.cs, ButtonVisualizer.cs; run 2026-11-26

## GUI2
tags: gui, operators, layout, mapping
To compose a panel, send each child control through its own VisualizerMapping into a
TableLayoutPanelBuilder. The input index picks the cell: column is index modulo ColumnCount and row is
index divided by ColumnCount. CellSpans do not move later children, so a full width item above a row
of items needs a one column outer panel holding an inner multi column panel. A VisualizerWindow
downstream of the outer panel opens everything as one window.
source: Bonsai.Gui 0.2.0 TableLayoutPanelVisualizer.AddControl; VisualizerMappingBuilder.cs; run 2026-11-26

## GUI3
tags: gui, headless, errors
A Bonsai.Gui button only emits while its visualizer is loaded, because the click handler is attached
when the control is created. In a --no-editor run with no VisualizerWindow and no layout the buttons
do not exist, no click ever arrives and the workflow stays silent without any error. Put a
VisualizerWindow downstream of the panel so the controls open with the run.
source: Bonsai.Gui 0.2.0 ButtonVisualizer.cs CreateControl; run 2026-11-26

## GUI4
tags: gui, headless, editor
To drive Bonsai.Gui controls from a script without keyboard or mouse input, do not rely on the UI
Automation Invoke pattern: the WinForms buttons usually appear as Pane elements with no patterns and a
window handle as AutomationId. Find a control by its Name, press it through the MSAA default action
(AccessibleObjectFromWindow, then accDoDefaultAction), and read a label through its Name. The press
does not take the foreground.
source: runs on the 42.42.42 fork build with Bonsai.Gui 0.2.0, PowerShell 5.1 and 7.6, 2026-11-26

## RT1
tags: subjects, scope, errors
GroupWorkflow and IncludeWorkflow do not scope subjects, while Defer, SelectMany, CreateObservable and
every other nested workflow builder do. A name declared in a group or an include lands in the parent
scope, and a duplicate throws "A variable with the specified name 'X' already exists". Lookup walks
outward, so an inner scope sees outer subjects but not the reverse, which means wrapping setup in
Defer hides its subjects from everything else.
source: BuildContext.cs:50-99, WorkflowExpressionBuilder.cs:149, GroupContext.cs:33-41; subjects docs; issue #1758

## RT2
tags: subjects, errors
SubscribeSubject and MulticastSubject resolve by name at build time. A missing name throws "The
specified variable 'X' was not found in the current build context", a type mismatch throws, and an
empty name builds silently to nothing. The file loads in all three cases, so build it.
source: SubscribeSubject.cs:45-73, BuildContext.cs:62-72

## RT3
tags: subjects, timing, graph
A node with several successors is multicast, not resubscribed: at build it is wrapped in a
PublishBranchBuilder, or a ReplayLatestBranchBuilder for property mapping edges, so every branch shares
one upstream subscription. Late subscribers miss values silently, and Repeat on one branch does not
restart the shared source, it resumes mid stream.
source: ExpressionBuilderGraphExtensions.cs:985-994; bonsai-rx.org subjects docs

## RT4
tags: subjects, timing
Subject semantics differ and the choice is load bearing. PublishSubject drops values for late
subscribers. BehaviorSubject is a ReplaySubject(1) with no seed that ignores source completion, so a
headless run routed through one never completes. AsyncSubject emits only when its source completes, so
put Take(1) upstream. ResourceSubject needs IDisposable values and disposes them at scope end.
MulticastSubject forwards OnCompleted, so a command subject written from a short lived scope must be a
BehaviorSubject.
source: bonsai-rx.org subjects docs

## RT10
tags: mapping, properties, timing
Three mapping nodes, three timings. A PropertyMapping edge is not an input argument: it writes into
the single live operator instance asynchronously to the data flow. An InputMapping assigns and then
passes the element through as a real input, so it is synchronized. An ExternalizedMapping is build
time only, applying at deserialization, before any runtime PropertyMapping, which then overwrites it.
source: PropertyMappingBuilder.cs:64-75, InputMappingBuilder.cs:49-54, ExternalizedMappingBuilder.cs:56-59

## RT12
tags: mapping, properties
Mapping targets are single level: Value.Enable is not addressable, and selectors cannot index
dictionary keys. Mapping onto a nested group resolves one level of externalized names and fans out to
every node mapped to that name. Externalize the inner property explicitly instead of reaching through
a dotted path.
source: ExpressionBuilder.cs:1060-1086

## RT15
tags: mapping, timing, sinks, subscription
Some properties are read once, at subscribe, and later mappings are ignored silently: Timer's DueTime
and Period, the file name of CsvWriter and the other file sinks, and the path of sources such as
ReadAllText. An upstream Delay does not help, and an empty literal path fails at subscribe with "path
is not of a legal form". Put the sink inside a scope that already holds the value, for example a
SelectMany on the value, and map the path in there.
source: bonsai-rx.org property mapping docs

## RT17
tags: scheduling, scope
SelectMany runs its nested workflow once per element, on Observable.Return(element), and merges the
results unordered. CreateObservable builds the nested workflow but stays latent until a higher order
operator subscribes to it.
source: SelectMany.cs:64-84; bonsai-rx.org higher order docs

## RT18
tags: scheduling, timing
Concat subscribes to input N+1 only after input N completes successfully. A lazily subscribed second
input misses one shot values, a non terminating input stalls it forever, and all inputs must share one
element type or the build fails with "No method overload found". A BooleanProperty(false) into Take(1)
into Condition completes empty, which is a clean way to let Concat advance.
source: bonsai-rx.org combinator docs

## RT19
tags: scheduling, timing
Zip pairs by position and buffers without bound when the rates differ. CombineLatest and WithLatestFrom
emit nothing until every input has emitted at least once, and CombineLatest re fires on any later
input, which is a trap for hardware initialisation.
source: issue #683

## RT20
tags: scheduling, harp, versions, performance
Before 2.9.1 WithLatestFrom used one shared gate, so a slow consumer stalled the latest value side,
and with a 1 kHz Harp clock it stalled the Harp producer thread (#2600, fixed by PR #2630). On 2.9.0
avoid WithLatestFrom in a workflow that has Harp devices.
source: issue #2600, PR #2630

## RT24
tags: operators, errors, data-types
Binary operator builders such as Add and Equal convert operands only when both are primitive, so a
Nullable<T> against a T throws at build and you must select .Value first. On tuples they left fold
across all items, so Equal compares (Item1==Item2)==Item3; non string IEnumerables fold too and throw
when empty. With a single input, a hidden Operand property freezes its type at the first build.
source: BinaryOperatorBuilder.cs:54-169

## RT25
tags: scheduling, performance
Bonsai applies no SynchronizationContext, so blocking inside OnNext blocks the producer thread
(#1428). Move slow work off the producing thread with ObserveOn, and for a serialized request and
reply use Select into Observable.Defer followed by Concat.
source: issue #1428

## RT27
tags: sinks, logging, timing, subscription
Writers open at subscribe and buffer, so a 0 KB file means subscribed but no data yet. StreamSink
writers such as CsvWriter, MatrixWriter and ImageWriter queue writes on an unbounded background thread,
so a crash loses the tail (#2689), and CsvWriter flushes about 4 KB at a time and on completion. A
headless test must TakeUntil an end condition before reading the file.
source: issue #2689

## RT28
tags: sinks, logging, versions
CsvWriter quirks: a nested string member inherits the parent's column name (#2662), so flatten first;
nullable members misaligned the header until 2.9.2; there is no nested List<T> expansion (#2242);
member less types are degenerate (#2243); output is ASCII only (#2246); and it is intolerant of a
missing or changed file name (#2247).
source: issues #2662, #2242, #2243, #2246, #2247

## RT30
tags: sinks, logging
Two shapes lose data silently: a CsvWriter with Overwrite true and no Suffix inside a per trial
SelectMany keeps only the last trial, and two writers pointed at one file name fight over it. Give per
trial writers a suffix, or build the file name from the trial.
source: community discussion #2672

## RT32
tags: scheduling, operators
In Bonsai.Shaders and BonVision, gl:Timer and gl:Delay run on the render loop: they are frame
quantized and they stop when the render loop dies. Use them for frame locked stimuli and clock trial
logic with the ordinary reactive timers. Resources load after CreateWindow and before the first
RenderFrame, and draw order follows node order.
source: BonVision documentation

## RT37
tags: data-types, operators, vision
Bonsai.Vision and Bonsai.Dsp exchange OpenCV.Net IplImage and Mat values, not System.Drawing types,
and Dsp buffers are channels by samples. The IronPython scripting package is Python 2 and has no
numpy.
source: the package assemblies and their READMEs

## RT38
tags: vision, operators, data-types, errors
FindContours does not feed LargestBinaryRegion directly. The tracking chain is Threshold (IplImage to
IplImage), FindContours (IplImage to Contours), BinaryRegionAnalysis (Contours to
ConnectedComponentCollection), then LargestBinaryRegion (ConnectedComponentCollection to
ConnectedComponent), and Centroid, or a MemberSelector on Centroid, gives the Point2f position.
LargestBinaryRegion accepts nothing but a ConnectedComponentCollection, so FindContours wired straight
into it fails at build with "No method overload found for the given arguments".
source: Bonsai.Vision Threshold.cs:14, FindContours.cs:14, BinaryRegionAnalysis.cs:19,68, LargestBinaryRegion.cs:14,26, Centroid.cs:188, ConnectedComponent.cs:16; ExpressionBuilder.cs:783

## HARP1
tags: harp, devices
A Harp device emits no events until it is in Active mode, which is OperationControl register 10 with
bits 1:0 set to 1, where 0 is Standby. The Bonsai Device node writes its OperationMode, which defaults
to Active, at connect, and writes Standby on dispose, so a board left in Standby by another tool stays
silent.
source: Harp Device specification; Bonsai.Harp Device.cs

## HARP2
tags: harp, devices
Event streams also need their own enable register. On Behavior that is EventEnable, register 77 and
not "EnableEvents", defaulting to 31 with PortDI 0x1, PortDIO 0x2, AnalogData 0x4, Camera0 0x8 and
Camera1 0x10; StepperDriver has EnableEncoders and its siblings. A silent stream on a device that is
in Active mode usually means this register.
source: the device.yml files for Behavior and StepperDriver

## HARP3
tags: harp, timestamps
Heartbeat defaults disagree. The firmware ALIVE_EN bit, OperationControl bit 7, defaults on, but the
Bonsai Device node's Heartbeat property defaults to Disabled and rewrites OperationControl at connect.
Set it Enabled when a watchdog or chunked logging depends on it. The heartbeat arrives on register 8,
TimestampSeconds.
source: Harp Device specification against Bonsai.Harp Device.cs

## HARP4
tags: harp, logging
Every Write echoes back as a timestamped Write reply. Filter with FilterMessageType when you want only
Events, and log the echo as the hardware time of the actuation.
source: Harp protocol; bonsai-rx.org Bonsai.Harp operators article

## HARP5
tags: harp, errors, versions
Error replies, which are MessageType bit 3 giving 9 for a read error and 10 for a write error, throw
HarpException and stop the workflow unless IgnoreErrors is set. Firmware older than the typed package
means registers that do not exist, and their reads and writes come back as exactly these errors.
source: Bonsai.Harp Device.cs

## HARP6
tags: harp, logging
DumpRegisters defaults to true and floods a burst of Read messages covering every register at connect.
That is useful as a record of initial state and wrong to treat as live events.
source: Bonsai.Harp Device.cs

## HARP7
tags: harp, timestamps
Harp timestamps are Seconds as a U32 plus Micros as a U16 counted in 32 microsecond ticks, with a
maximum of 31249, so the time is Seconds + Micros * 32e-6. Register 9 uses the same unit, so reading it
as microseconds is wrong by a factor of 32.
source: Harp BinaryProtocol and Device specification

## HARP8
tags: harp, timestamps
Harp time is device clock seconds from the 1904-01-01 UTC epoch, and it is boot relative unless the
device is on a clock chain or TimestampSeconds has been written. SynchronizeTimestamp writes whole
seconds of host UTC only, and files named from unsynced timestamps show 1904 dates. Host Timestamped
values are a different timebase, so never compare the two directly.
source: CreateTimestamped.cs, SynchronizeTimestamp.cs, Harp clock specification

## HARP9
tags: harp, timestamps
Clock lock and clock chains override host writes. With CLK_LOCK set, which is register 14, a write to
TimestampSeconds is rejected, although devices power up unlocked. A device on a clock chain follows
the chain, which overwrites a host write every second.
source: Harp Device specification

## HARP10
tags: harp, errors, devices
A "HarpException ... WhoAmI" at start means the COM port mapping moved. Typed Device nodes check
WhoAmI, but the generic Bonsai.Harp Device has WhoAmI 0 and accepts anything, so two boards of the
same type that swap ports pass silently. Check the port assignment before changing the workflow.
source: Bonsai.Harp Device.cs

## HARP11
tags: harp, subjects
The wiring pattern for a Harp device is a PublishSubject on the Device output and a BehaviorSubject on
the Device input, because a BehaviorSubject ignores OnCompleted from transient command sources and so
keeps the port open. Commands go in through MulticastSubject.
source: bonsai-rx.org Bonsai.Harp operators article

## HARP12
tags: harp, logging
Log raw MessageBytes per register, never parsed values, as the primary record. GroupByRegister
followed by MessageWriter writes {base}_{address}{ext} files of concatenated Harp messages that
harp-python reads back.
source: Bonsai.Harp MessageWriter.cs; the Aeon LogHarp.bonsai workflow

## HARP13
tags: harp, packages, operators
Harp.<Device> packages are generated from device.yml by the Harp.Generators T4 templates in
harp-tech/generators, not by Bonsai.Harp.CodeGeneration. Each gives a Device with a baked WhoAmI, per
register Foo and TimestampedFoo types, and polymorphic Parse, Format, FilterRegister and CreateMessage
in the device namespace, where the chosen register reshapes the property grid. Bonsai.Harp itself
lives in bonsai-rx/harp, and the device dialog and firmware upload need Bonsai.Harp.Design.
source: the StepperDriver device.yml; bonsai-rx.org Bonsai.Harp operators article

## HARP14
tags: harp, devices
Protocol hygiene: write ResetDevice, register 11, one bit at a time; writing DeviceName, register 12,
resets the device; SerialNumber, register 13, is a two step write; and MUTE_RPL makes Writes appear to
vanish, so Bonsai keeps it off. Device.cs discards frames arriving before the first OperationControl
reply, and application registers start at 32.
source: Harp Device specification; Bonsai.Harp Device.cs

## HARP15
tags: harp, devices
Behavior register 44, AnalogData, carries ADC0, the encoder and ADC1 in a single event, so all three
arrive together and share one timestamp.
source: the Behavior device.yml
