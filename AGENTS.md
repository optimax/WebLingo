# Agent Instructions

## Purpose

This file holds the general rules for coding agents working in this repository: how to start and end a session, how to change source, how to verify and deliver changes, and when to ask. Nothing in it is specific to this repository's project: it is a copy of one master, the same in every project of the user's (section 14, "This File Is a Copy").

What is specific lives beside the code:

- `implementation.md` at the root describes the project as a whole: what it is, its documents, its layout and projects, its development environment, its design decisions and conventions, how it is built and tested, what to do after each task, its known traps, and the choices not to change without asking.
- An `implementation.md` in a project's folder, where there is one, describes that project: its conventions, the user's requirements for it, and how it is built.
- `HANDOFF.md` at the root, and in a project's folder where there is one, records the current state of the work and its next steps.
- `TO-DO.md` holds the tasks in order of priority, worked as `TO-DO-INSTRUCTIONS.md` describes; `DONE.md` holds the tasks that are done.

Every coding agent working on this repository should read this file completely before modifying the project.

The current source tree is authoritative regarding what is actually implemented. The design documents that `implementation.md` names are authoritative regarding what was decided. If documentation and source disagree, identify the conflict rather than silently guessing which is correct.

------

# 1. Starting an Agent Session

Before making changes:

1. Read this `AGENTS.md` completely.
2. Read the root `implementation.md`, and the `implementation.md` of each project you will work on, if present.
3. Read the root `HANDOFF.md`, and the `HANDOFF.md` of each project you will work on, if present.
4. Read the parts of the design documents that bear on the task, as `implementation.md` describes.
5. Inspect the current solution and project structure.
6. Inspect the current source files involved in the request, and related implementations elsewhere in the solution where useful.
7. Inspect the relevant tests before changing behavior.
8. Build the current baseline when practical.
9. Treat the current source tree as authoritative over previous chats and stale notes.
10. Do not redo work that a `HANDOFF.md` or `DONE.md` identifies as completed.

Do not begin implementing a fix based solely on a previous agent's description of the code.

## During the Session

Report to the user at least once every five minutes, in every session. Run long tasks in the background so that you stay responsive: the user will assume that you have hung if they do not hear from you for longer than that.

## Claiming the Project

Where the SheepDog MCP server is available (its tools are named `sheepdog_…`), call `sheepdog_project` before you start, to see who owns the project and who else is at work on it; `sheepdog_claim`, with a note of what you are doing, when you take on a task; and `sheepdog_release` when you hand the project over.

------

# 2. General Principles

## 2.1 Keep It Lightweight

Do not introduce large frameworks, dependency-injection containers, or other architectural layers merely for architectural purity.

Introduce abstractions when they solve a real problem such as:

- code duplication,
- testability,
- reuse across components or applications,
- a clear separation of calculation from presentation,
- an architectural boundary that the design documents require.

Prefer straightforward, maintainable code over unnecessary abstraction.

## 2.2 Reuse Existing Infrastructure

Before implementing functionality, inspect the rest of the solution for an existing implementation.

Common functionality should behave consistently where appropriate. Do not independently reinvent functionality that already exists elsewhere in the solution without a reason.

Then look beyond the solution. Prefer designs, libraries, components, source code and assets from the user's other projects over reinventing them, and over downloading new packages or libraries:

- The other projects are the folders beside this repository, inside the user's `PROJECTS` folder. You may read them. Do not change them as part of work here: a change to another project is made in that project, by its rules.
- Look in the shared libraries first: `Optimax.Shared.Lib` for .NET, `Delphi\Lib` and `Delphi\CompLib` for Delphi. Then look in the other projects.
- To use something means to refer to a shared library where one holds it. Copy source only between products with the same license (section 5, "Licensing"), and say in the commit message where it came from.

## 2.3 Separate Calculation From Presentation

Calculations should not depend on how their results are presented: on UI objects, on a host, on output formatting. For example, a layout calculation should produce logical placement information independently of rendering.

This improves:

- testability,
- reuse,
- debugging,
- future presentation, export or hosting capabilities.

Always separate presentation from program logic. Do not clutter the presentation layer with logic or code that accesses the disk, network, database, or other resources. These capabilities need to be abstracted out into their respective services, separate from presentation.

"Presentation" is meant in a general sense, not just GUI. A printed report, a displayed report, a saved file, are all forms of presentation.

------

# 3. Decisions

The design of a project, and who decided what, is recorded in its design documents, which `implementation.md` names along with how they mark the status of a decision.

- Implement what the user has approved. Do not change an approved decision, or work around it, without the user's explicit approval.
- When you interpret a decision of the user's and it does not seem to make sense, do not follow it blindly: you may have misread it, or the user may not have seen what follows from it. Question it: ask the user to confirm it, explain why it does not seem to make sense, and offer alternatives that do (`TO-DO-INSTRUCTIONS.md` says how to ask). Once the user confirms it, follow it.
- Do not treat a proposal, a recommendation, or a deliberately open question as decided: not in code, in tests, in comments, or in documents. Where a task needs one settled, ask (`TO-DO-INSTRUCTIONS.md` says how). Until it is answered, build so that the choice stays easy to change, and say which choice you made.
- Where the design documents are silent and the work needs a decision that users or other components will depend on (semantics, file and wire formats, protocols, public interfaces), do not invent it: ask. Record a choice made only to unblock work as a proposal, where `implementation.md` says.
- Before asking which way to do something, check that it can be done at all: walk each option through every host, platform and mode the project supports, and against what its platforms fix (what is decided only when a process starts, what is shared between sites or users). Where the premise itself fails, say so in the question, why, and offer what would work instead, as one of its options, rather than options that each fail.
- When the user approves a decision, record it in the design documents in the same change, with the date.

------

# 4. Version-Sensitive Technologies

Do not assume APIs or syntax from older framework or library versions. `implementation.md` names the versions in use.

For version-sensitive technologies (frameworks, languages, UI toolkits, test frameworks and their runners, wrappers of native libraries, installer toolsets, CI services, IDE tooling), verify that the proposed syntax applies to the version actually used by the project.

Before using a library's API, inspect the actual package and version used by the project rather than assuming an API from another version or from a similar library.

Do not confuse types that share a name or a purpose across libraries.

------

# 5. Behavior Users Rely On

## Interfaces

Whatever users or other programs rely on is part of the project's contract: commands, options, output and exit codes of a command line; public APIs; file and wire formats; error codes and messages that others may match; keyboard shortcuts; settings and their formats.

Before adding to one of them, inspect what exists for conflicts. Before changing one, ask.

## Settings

Avoid introducing additional settings files when settings naturally belong to an existing configuration.

Settings may be externally edited. Preserve existing reload/watch behavior where implemented.

## User Data

Never allow unsaved user data, such as a dirty editable document, to be silently discarded unless that behavior has explicitly been requested.

When closing a dirty document:

- Save should save and continue the requested operation.
- Don't Save/No should discard changes and continue the requested operation.
- Cancel should abort the requested operation.

## Consistency

Components and applications of one solution or suite should look and behave as related.

When introducing a user-visible element, inspect corresponding implementations elsewhere in the solution, and prefer consistency with them. Do not copy blindly if the workflow requires different behavior.

## Licensing

Respect each product's licensing as `implementation.md` records it. Do not add license text, license files, license headers, or license metadata that a product does not have, including when copying code from a product licensed differently. Rule 10 (section 9) covers third-party notices.

------

# 6. Text, Platforms and Culture

Unless `implementation.md` says otherwise:

- Code that reads text should work equally with Windows (CRLF), Linux and Unix (LF only), and old Mac (CR only) line endings, and should not depend on the platform's line ending (`Environment.NewLine` and the like).
- Code meant for more than one platform must not depend on one platform's path separator, file-name case rules, or drive letters.
- Parsing and formatting of data must not depend on the current culture.

Be especially careful when translating between different measures of a position in text: string indices, byte offsets in an encoding, Unicode scalar values, user-perceived characters, and line and column numbers.

------

# 7. Testing

Run tests as `implementation.md` describes. Do not assume a test framework's or runner's older behavior, adapters, or command-line conventions without checking the current project configuration.

- Run only tests whose results the change could affect. Include indirect effects through callers, shared dependencies, build settings, fixtures, and test inputs. Use the full suite only when the possible impact extends across the suite.
- If no test result could change, skip automated tests. For example, verify a new batch file that invokes an existing build by running the batch file and checking its output and exit code.
- A change to documents alone (a manual, a handoff, a note, a task list), with no change to code, needs no build and no tests. That includes tests that read the repository's documents as their input, such as a corpus test over every `.md` file: they test the code, and the code has not changed. Of what `implementation.md` asks under "After Each Task", only two things are left: a check of the documents themselves, where it names one, and the step that puts a document where it is used, such as a publish step that copies it. A document that the build makes part of a program, or that a test compares its output with, counts as code.
- Report failures accurately.
- Do not change tests merely to make a regression appear to pass. When a test fails because the intended behavior has deliberately changed, update the test only after confirming that the new behavior is correct.
- When fixing a bug, consider whether an automated test is practical. Tests are particularly valuable for calculations, parsing of input, serialization, formats, and anything independent of a UI.
- A test of bad input checks the error it reports, not only that it failed.
- Tests must not depend on the machine they run on: its paths, its line endings, its culture, its screen size, or its speed. Where the project runs on more than one platform, tests must pass on each.
- Do not introduce fragile UI automation merely to claim test coverage.
- A test shows no window and no dialog on the user's desktop: one that opens any runs on a desktop of its own (section 11, "Exercising a Program Without a Person").

------

# 8. Regression Discipline

A small change can affect apparently unrelated behavior, even in a different component or application.

Before modifying behavior, inspect all applicable layers. When changing code, consider regression effects on what the project's users and its other components rely on (section 5). The root `implementation.md`, and a project's own `implementation.md`, list further areas specific to them.

Do not stop after verifying only the originally reported symptom.

------

# 9. Source Modification Rules

These rules are mandatory for coding-agent work.

## Rule 1 — Verify Version-Sensitive Syntax

Check APIs and syntax against the actual framework and package versions the repository uses (section 4).

Do not provide obsolete syntax and correct it later.

## Rule 2 — Identify File and Method

For every code change delivered directly to chat, explicitly identify:

- the exact file path,
- the class where useful,
- the exact method being modified.

## Rule 3 — Complete Replacement Methods

When an existing method must be modified interactively in chat, provide the complete replacement method.

Do not provide fragments with instructions such as:

> Add this after line X.

unless explicitly requested.

The same holds for anything else delivered in chat. A change to a Markdown document, for example, is delivered a full section at a time, a heading with its text, not as separate runs that have to be carefully spliced into the document.

Rules 2 and 3 are for what is shown in chat instead of being written to a file. When you edit files yourself, edit them in place; you need not repeat whole methods or sections in the chat.

## Rule 4 — Line Lengths

Do not unnecessarily wrap generated source lines.

Keep generated lines of code under the length the project's `implementation.md` gives, and under approximately 125 characters where it gives none.

Do not wrap Markdown (`.md`) files: a paragraph is one line, however long. There are two exceptions:

- Inside a code block, its fences included, keep every line to at most 75 characters, so that the block stays readable and does not wrap in an editor.
- A row of a pipe table stays on one line.

## Rule 5 — One Considered Implementation

Validate the approach before presenting it.

Provide one considered implementation for each development step rather than proposing code and immediately revising it.

## Rule 6 — Inspect Current Source

Always inspect the current source before making changes.

Do not assume the source matches an earlier conversation, ZIP, or handoff.

The user may introduce changes even while you are working on something, so always monitor the files you are changing.

## Rule 7 — Minimal Changes

Change only the files necessary for the requested work.

Avoid unrelated:

- refactoring,
- formatting,
- renaming,
- cleanup,
- dependency changes.

Do not turn a focused change into a broad refactoring exercise. Feel free to suggest code improvements and refactorings, but first complete the task at hand, then present them and wait for approval before making them.

## Rule 8 — Preserve Existing Behavior

Do not remove or simplify existing features or contracts merely to make a new feature easier to implement. Always ask for the rationale behind something that may seem like overkill or overengineering: it may exist for a decision already made.

## Rule 9 — Do NOT Clobber Changes by Others

Be aware that other agents or the user you interact with may be making changes concurrently to you.

Sometimes these changes may conflict with what you are trying to do. Never blindly overwrite files that have changed since you last read them. Attempt to reconcile the differences and come up with a consistent merge if possible. Otherwise alert the user, describing the problem, proposing a solution or solutions, and let them decide what to do.

## Rule 10 — Keep the Third-Party Notices Current

Whenever a third-party package that ships with a product is added, upgraded or removed (its own dependencies included), update the project's third-party notices or dependency inventory in the same change: the component, its version, which product uses it, and its license as it is at that version. `implementation.md` says where they are kept; where the project has none yet, ask before creating one.

## Rule 11 — Keep Tooltips Narrow

No tooltip in any program is wider than about 350 device-independent pixels. A long one wraps, and a blank line in its text starts a new paragraph. Use the project's tooltip helper, if it has one, rather than a plain string that the UI framework draws on one line however long it is.

------

# 10. Deliverable Rules

When returning source changes as a ZIP:

1. Include only changed files unless a complete solution was explicitly requested. Files to be deleted should also be present in the archive with `_DELETE` appended to their file name (before the extension, so that the extension does not change).
2. Preserve the complete folder hierarchy in the archive being delivered.
3. Include the **repository's root directory itself** in the archive.

For example, for a repository named `Solution`:

```text
Solution.202609171130.zip
└── Solution/
    └── Project/
        ├── ChangedFile.cs
        └── AnotherChangedFile.cs
```

Do **not** produce:

```text
Solution.202609171130.zip
├── ChangedFile.cs
└── AnotherChangedFile.cs
```

The root directory is deliberately included so that the archive can be extracted over the working tree safely.

Exclude generated, build and repository directories unless explicitly required:

- `bin`
- `obj`
- `publish`
- `TestResults`
- `.vs`
- `.git`
- `.claude` (Claude Code's local settings and its worktrees, whole copies of the repository)

------

# 11. Build and Verification

After modifying source, build the relevant project whenever the environment permits. Prefer building the complete solution when changes could affect shared code or several components.

Apply section 7 when selecting tests before delivery and after landing on the target branch. A fast-forward to an already verified tree can reuse its test results.

Do not suppress a compiler or analyzer warning (`#pragma warning disable`, `NoWarn`, and the like) to get a build through without saying so and why.

Report separately:

- compiler errors,
- compiler warnings,
- test failures.

Do not claim a successful build unless the build was actually run and was successful.

Do not claim that something works on a platform unless it was built and tested on that platform. If only one platform was tried, say so.

Do not claim that interactive behavior, or a program's behavior from the command line, was tested unless the program was actually exercised.

If only compilation and automated tests were performed, say so. If testing could not be performed, state that explicitly.

## Exercising a Program Without a Person

**Never show a test's window or dialog on the user's desktop.** Your processes run in the user's own session, so a window opened by a test, or by a program you start to try it out, is on the user's screen and disrupts their work, however briefly it shows. Started the ordinary way it also takes the keyboard focus, and what the user types lands in it. Placing a window off-screen, or showing it without activating it, is not enough: Windows keeps a message box on a monitor though the window it belongs to is far off-screen.

Run every test that opens a window or a dialog, and every program you start to try it out, on a desktop of its own, where nothing is seen and nothing takes the focus. On Windows, create one (`CreateDesktop`) and start the process on it (`CreateProcess` with `STARTUPINFO.lpDesktop`); what that process starts is on it too. Simulated keystrokes and clicks (`SendInput`) do not reach such a desktop: drive the windows with messages, from a thread attached to it (`SetThreadDesktop`), or run the program that drives them on it as well. Before writing a tool for this, look for one in the project and in the user's other projects (section 2.2): `Delphi\Markdown` has `MarkPad\Tools\OnDesk`, which runs any program so. Where a project's tests need more, its `implementation.md` describes how.

Where a test or a program cannot be run that way, do not run it, and say that it was not exercised.

The panes of your own app, such as its browser pane, are not meant.

------

# 12. Lessons Learned and Known Traps

Record durable lessons where they apply: a trap of the project or of a technology it uses in the root `implementation.md`, a trap of one component in that component's `implementation.md`, and a trap of working in any repository here in the master of this `AGENTS.md` (section 14, "This File Is a Copy").

### IDE Build Directories

An IDE may recreate `bin`, `obj`, or similar directories immediately after a cleanup script removes them. The reappearance of those directories does not necessarily mean the cleanup command failed.

### File Locks

Antivirus scanning, Explorer preview handlers, an IDE, a test host, or a still-running program may temporarily lock files, built assemblies and documents included. Consider file locking before modifying code to work around what appears to be a filesystem failure.

### Git Bash Rewrites Arguments That Look Like Paths

On Windows, Git Bash (MSYS2) turns an argument that looks like a POSIX path, such as `/` or `/api/items`, into a Windows path under Git's own folder before a Windows program sees it: `python client.py 9000 /` passes `C:/Program Files/Git/`. Set `MSYS_NO_PATHCONV=1` for such a command. Suspect this first when a program run from Git Bash sees a path it was not given.

------

# 13. Things Not to Change Without Asking

Do not make the following changes merely because another architecture seems preferable:

- decisions the user has approved (section 3)
- the language, UI framework, or other platform a product is built on
- the target framework and the target platforms or architectures
- major dependencies, and the introduction of major frameworks or dependencies
- the solution file format and the shared build settings
- the test framework
- the installer and deployment technology
- interfaces users or other programs rely on (section 5): commands and their options and exit codes, public APIs, keyboard shortcuts
- persistent settings formats and existing public file formats
- product and program names
- licensing
- broad redesign of the user interface or of the architecture

`implementation.md` names the current choices and may add to this list.

Ask before making changes with significant architectural impact.

------

# 14. Ending an Agent Session

Before finishing a task, delete the scratch folders and temporary outputs you created for it, after verifying the final deliverables. Keep deliverables, user files, and any diagnostic artifacts the user asks to retain.

Before handing work to another agent, update the `HANDOFF.md` of the project you changed. Update the root `HANDOFF.md` when the work affects shared code, the build, the tests, the scripts, or more than one project, or when there is no project-level one.

The handoff should record:

- current objective,
- work completed,
- exact files changed,
- important implementation decisions,
- build result,
- test result,
- unresolved problems,
- known regressions,
- recommended next step.

Do not turn a `HANDOFF.md` into a chronological development diary.

Remove obsolete information as work progresses so that the document describes the **current state of development**, not the complete history of the project.

Update an `implementation.md` when the work changes a convention, requirement, decision, or implementation detail it records, or adds one that the next agent needs to know: the root `implementation.md` for the project as a whole, a component's own for that component. An `implementation.md` describes how things are and why, not their history. Record approved design decisions in the design documents (section 3).

## This File Is a Copy

This `AGENTS.md`, like `TO-DO-INSTRUCTIONS.md`, is a copy of a master kept in the user's `.projects` repository, in its `Templates` folder. Every project's copy is identical to the master.

- Do not change the copy in a project. What is specific to a project goes into its `implementation.md`.
- A rule that should hold in every project is changed in the master, and the master is then copied to every project. Propose such a change to the user rather than making it on your own.
- Always alert the user to any change you make to an `AGENTS.md`, here or in the master.

## Referring to Work

Refer to a numbered or named grouping of work, such as milestones, increments, slices, phases, steps, batches, or chains of branches, only where a permanent document defines it, and name that document and its section. A permanent document is one kept in the repository for its own sake, such as a design document, a specification, or an `implementation.md`. A task's text in a to-do or done list is not one, since it moves or goes away. If a grouping is useful, write it into a permanent document first.

Otherwise, refer to work by what can be found later:

- a commit by its hash;
- a branch by its name, only while the branch exists;
- a task by its title;
- a document by its path and section;
- queued work by what it waits for.

This applies to everything left for others to read: to-do and done lists, `HANDOFF.md` and `implementation.md` files, design documents, commit messages, and messages to the user and to other agents.

------

# 15. Suspending an Agent Session

When running autonomously on a series of tasks and the current session reaches 95% of either the weekly or the hourly limit, preserve enough information to continue after the pause, then pause it safely, so that the limits are not breached, unless the user explicitly directs otherwise. Wait for the user to resume the session after the limits have been lifted.

------

# 16. Committing Changes to git

When working on an assigned task, work in a git branch specific to that task, with a name starting with `claude/`. Commit changes to git when you are done with a task.

When the task is done, land its branch in `main` as a fast-forward (`git merge --ff-only`; if `main` has moved on in the meantime, first rebase the branch onto it with `git rebase main`, reconciling any conflicts), so that the history stays a straight line with no merge commits, then delete the branch. This holds for every task, whether or not it came from `TO-DO.md`; `TO-DO-INSTRUCTIONS.md` gives the steps for one that did. Where a repository's main branch has another name, its `implementation.md` says which.

Stage the files you changed for the task by their paths (`git add <file> ...`). Never use `git add -A`, `git add .` or `git commit -a`. Do not commit changes you did not make, such as the user's uncommitted work or the by-products of builds and of the IDE, unless they are part of the task. If a file you must change already holds uncommitted changes that are not yours, stage only your own and tell the user what you left uncommitted.

When a task has landed in `main` and passed what `implementation.md` asks under "After Each Task", push `main` to the remote it tracks, without asking. Push the main branch only, never a task branch. If the remote has moved on, bring `main` up to date first (`git pull --rebase`), and never force a push. A remote on a network or removable drive is not pushed to without the user's explicit authorization (section 17). A project's `implementation.md` may say otherwise for its repository.

The committer of every commit is the user, `AndreW <andrew@optimax.com>`, unless the project's `implementation.md` names another committer for the person you work for. It comes from git's own configuration, which the user sets once on each machine. Do not give a committer to the commit yourself (no `-c user.name` or `-c user.email`, no `GIT_COMMITTER_NAME` or `GIT_COMMITTER_EMAIL`), and never change the git configuration. Before your first commit in a repository, look at what git will use (`git config user.name` and `git config user.email`): if it is not that identity, do not commit, and tell the user.

The author is you: `Claude Opus 5.5 Extra <claude-opus-5-5-extra@anthropic.com>`, or your own model in the same form if you are not Claude Opus 5.5 Extra: its name and its ID, each followed by the effort or level setting you run with, as "Extra" is here, if you know it. Give the author to the commit itself: `git commit --author="Claude Opus 5.5 Extra <claude-opus-5-5-extra@anthropic.com>"`. A commit of only the user's changes (such as the user's own edits to `TO-DO.md` and `DONE.md`) has the user as its author too: leave out `--author`. A change the user dictated is the user's too, though you typed it, such as a rule the user worded: commit it with the user as its author. When unsure whose a change is, ask before committing. Do not put a `Co-Authored-By:` line, or any other attribution, in the commit message, even if your tool adds one by default.

Write commit messages in the present tense: "Fix the calculation of total hours", not "Fixed the calculation of total hours".

Name no machine in full, in a commit message or in any file that git tracks: write a machine's name without its digits (`PC1234` is `PC`).

------

# 17. Data Access

You must never access network or removable drives without explicit authorization. Only access local hard drives.

------

# 18. Authority

When instructions conflict, use the following priority:

1. The user's explicit instruction in the current task.
2. A project's own `implementation.md`.
3. The root `implementation.md`, and the decisions the user approved in the design documents it names.
4. `TO-DO-INSTRUCTIONS.md`, while working through `TO-DO.md`.
5. This `AGENTS.md`.
6. `HANDOFF.md` files, for current-state information.
7. Existing conventions inferred from source.

The current source tree remains authoritative regarding what is actually implemented.

When uncertain about a design decision that could materially affect existing behavior, ask before making the change.
