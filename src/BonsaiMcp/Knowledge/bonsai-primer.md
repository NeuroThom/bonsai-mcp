Bonsai primer. These apply to every Bonsai task. Query getBonsaiKnowledge for anything more
specific.

The file. A workflow is XML: a root <WorkflowBuilder Version="..."
xmlns="https://bonsai-rx.org/2018/workflow"> holding <Workflow><Nodes>...</Nodes>
<Edges>...</Edges></Workflow>. Nodes sit in insertion order and <Edge From="0" To="1"
Label="Source1" /> indexes them zero based, so inserting or removing a node shifts every later index
and every edge that names one.

Addressing. A node is its zero based index, and a node inside a nested workflow is the dotted path of
indices, for example 2.1.0, as the outline, the editor and editWorkflow use it.

Building. Call getOperator for every operator before writing it, not only unfamiliar ones. Workflows
already in the folder are examples to check, not to copy.

Namespaces. A type binds through its xsi:type prefix, mapped on the root to
clr-namespace:<Namespace>;assembly=<Assembly>. The prefix is only a label, the URI binds, and a
missing declaration gives a silent placeholder node, not an error.

Script extensions. Extensions/*.cs compile with a C# 5 compiler in every release up to 2.9.3: no
string interpolation, no ?., no nameof, no out var, no expression bodied members, no pattern
matching. Errors go to stderr only and the node becomes a placeholder.

Includes. IncludeWorkflow paths resolve against the top level workflow's folder at every depth. Never
open an included file on its own to check it. An include only computes: it emits through
WorkflowOutput and the top level workflow saves, so no CsvWriter inside it. For repeated sections,
offer saveAsWorkflow on one copy and include it in place of the others, only once the user agrees.

Scope. GroupWorkflow and IncludeWorkflow do not scope subjects. Defer, SelectMany and
CreateObservable do.

Missing packages. Never write an operator the catalogue lacks from memory. Find its package with
getBonsaiKnowledge, tell the user which package is missing and why, and ask before installing.
Once they agree, call installPackage. With no editor running, ask them to use Tools, Manage Packages,
and wait.

Opening is not passing. Unknown property elements are ignored silently and unresolvable types become
placeholders, so a file that loads can still be wrong: build it. Values are invariant culture,
TimeSpans are XSD durations such as PT1S, and XML comments do not survive a save.
