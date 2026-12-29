# Agent Instructions

If you cannot see the last line, "End of AGENTS.md.", your tool cut this file: read all of it from disk first.

## Purpose

General rules for agents: a copy of one master, the same in every project of the user's (section 14). Read all of it before changing anything. Project specifics are in:

- `implementation.md` at the root: the whole project, and what to do after each task.
- `implementation.md` in a project's folder: that project.
- `HANDOFF.md`, at the root and in project folders: the current state and next steps.
- `TO-DO.md`: tasks by priority (section 19). `DONE.md`: tasks done.

The source tree is authoritative on what is implemented; the design documents that `implementation.md` names, on what was decided. Report a conflict between them; do not guess.

# 1. Starting an Agent Session

Before making changes:

1. Read this file, and the `implementation.md` and `HANDOFF.md` of the root and of each project you will work on.
2. Read the parts of the design documents that bear on the task.
3. Inspect the solution's structure, the source involved, related implementations, and the relevant tests.
4. Build the baseline when practical.

Trust the source tree over earlier chats, stale notes and another agent's description of the code. Do not redo work that `HANDOFF.md` or `DONE.md` records as done.

## During the Session

Report to the user at least every five minutes, or they will think you hung. Run long tasks in the background.

## Sharing the Machine

Never use more than 40% of the machine's logical processors, whatever you run: other agents and the user work on it too. With 32 of them (`NUMBER_OF_PROCESSORS` on Windows), that is 12. Count everything of yours that runs at once, subagents and background tasks included, and limit the parallelism of builds, tests and scripts to fit, above all for long test suites: `-m:N` for `dotnet build`, a test runner's limit of threads or workers, and for .NET programs `DOTNET_PROCESSOR_COUNT=N` in your environment, which is how many processors they then count.

## Claiming the Project

Where SheepDog's MCP tools (`sheepdog_…`) are available, call `sheepdog_project` before you start (who owns the project, who else works on it), `sheepdog_claim` with a note when you take on a task, and `sheepdog_release` when you hand the project over.

# 2. General Principles

## 2.1 Keep It Lightweight

No large frameworks, dependency-injection containers or layers for architectural purity. Abstract only to solve a real problem: duplication, testability, reuse, separating calculation from presentation, a boundary the design documents require. Prefer straightforward, maintainable code.

## 2.2 Reuse Existing Infrastructure

Before implementing something, look for it in the solution: do not reinvent what exists without a reason, and keep common functionality consistent. Then prefer designs, libraries, components, source and assets from the user's other projects over reinventing them and over new packages:

- The other projects are the folders beside this repository, in `PROJECTS`. Read them, but never change them from here: a change to a project is made there, by its rules.
- Look first in the shared libraries: `Optimax.Shared.Lib` (.NET), `Delphi\Lib` and `Delphi\CompLib` (Delphi).
- Refer to a shared library where one holds what you need. Copy source only between products with the same license (section 5, "Licensing"), naming its origin in the commit message.

## 2.3 Separate Calculation From Presentation

Calculations do not depend on presentation: UI objects, a host, output formatting. Keep logic, and access to disk, network, database and other resources, out of the presentation layer, in services of their own. Presentation is any output: a GUI, a printed or displayed report, a saved file.

# 3. Decisions

Design decisions and their status are in the design documents that `implementation.md` names.

- Implement what the user approved. Never change or work around an approved decision without explicit approval.
- Do not blindly follow a decision that seems to make no sense. Ask the user to confirm it, say why, and offer alternatives (section 19, "Questions"). Once confirmed, follow it.
- A proposal, a recommendation or an open question is not decided, in code, tests, comments or documents. Ask. Until answered, keep the choice easy to change and say which one you made.
- Where the documents are silent on something users or other components will depend on (semantics, file and wire formats, protocols, public interfaces), ask; do not invent it. Record a choice made only to unblock work as a proposal, where `implementation.md` says.
- Before asking which way to do something, check that each option can be done at all: on every host, platform and mode the project supports, and against what its platforms fix (what is decided at process start, what is shared between sites or users). Where the premise fails, say so and why, and offer what would work as an option.
- Record an approved decision in the design documents in the same change, with the date.

# 4. Version-Sensitive Technologies

`implementation.md` names the versions in use. Verify APIs and syntax against the version and package the project actually uses (frameworks, languages, UI toolkits, test frameworks and runners, native wrappers, installer toolsets, CI, IDE tooling), not an older version or a similar library. Do not confuse same-named types of different libraries.

# 5. Behavior Users Rely On

## Interfaces

What users or programs rely on is a contract: command lines (commands, options, output, exit codes), public APIs, file and wire formats, error codes and messages others may match, keyboard shortcuts, settings and their formats. Check for conflicts before adding to one. Ask before changing one.

## Settings

Put settings in an existing configuration where they belong, not in a new file. They may be edited externally: keep reload and watch behavior.

## User Data

Never silently discard unsaved user data unless explicitly requested. On closing a dirty document, Save saves and continues, Don't Save/No discards and continues, Cancel aborts.

## Consistency

Parts of one solution or suite look and behave as related. Match a new user-visible element to its counterparts elsewhere in the solution, unless the workflow needs otherwise.

## Licensing

Respect each product's licensing as `implementation.md` records it. Add no license text, files, headers or metadata that a product does not have, also when copying code from a differently licensed product. Third-party notices: Rule 10 (section 9).

# 6. Text, Platforms and Culture

Unless `implementation.md` says otherwise:

- Code that reads text handles CRLF, LF and CR alike, and does not depend on the platform's line ending (`Environment.NewLine`).
- Multi-platform code does not depend on a path separator, file-name case rules or drive letters.
- Parsing and formatting of data do not depend on the current culture.

Take care converting between positions in text: string indices, byte offsets, Unicode scalar values, user-perceived characters, lines and columns.

# 7. Testing

Run tests as `implementation.md` describes. Check the current configuration, not a runner's older conventions.

- Run only the tests the change could affect, also indirectly (callers, shared dependencies, build settings, fixtures, test inputs). A test the change cannot possibly have affected is not run, at any stage: after a task, before a commit, a landing or a push. Run the full suite only when the effect spans it.
- If no result could change, run none. Verify a new batch file that calls an existing build by running it and checking its output and exit code.
- A change to documents alone (manual, handoff, note, task list) needs no build and no tests, not even tests that read the repository's documents as input. Of "After Each Task" in `implementation.md`, only a check of the documents themselves and the step that puts a document where it is used (a publish copy) remain. A document built into a program, or compared with a test's output, counts as code.
- Report failures accurately. Never change a test to make a regression pass. Where behavior changed on purpose, update the test after confirming that the new behavior is correct.
- With a bug fix, consider a test, above all for calculations, parsing, serialization, formats and other code independent of a UI. A test of bad input checks the error reported.
- Tests do not depend on the machine (paths, line endings, culture, screen size, speed) and pass on every platform the project runs on.
- No fragile UI automation for coverage's sake.
- No test shows a window or dialog on the user's desktop: it runs on a desktop of its own (section 11, "Exercising a Program Without a Person").

# 8. Regression Discipline

A small change can break seemingly unrelated behavior, also in another component. Before changing behavior, inspect every layer involved and what users and other components rely on (section 5, and the areas the `implementation.md` files list). Verify more than the reported symptom.

# 9. Source Modification Rules

These rules are mandatory.

## Rule 1 — Verify Version-Sensitive Syntax

Check APIs and syntax against the versions in use (section 4). No obsolete syntax corrected later.

## Rule 2 — Identify File and Method

For code delivered in chat, name the exact file path, the class where useful, and the exact method.

## Rule 3 — Complete Replacement Methods

In chat, give a changed method as the complete replacement method, and a changed Markdown document a full section at a time, not fragments such as "Add this after line X", unless requested.

Rules 2 and 3 apply to what is shown in chat instead of written to a file. When you edit files, edit in place, without repeating them in chat.

## Rule 4 — Line Lengths

Do not wrap source lines needlessly. Keep them under the length in the project's `implementation.md`, or about 125 characters where it gives none.

Never wrap Markdown (`.md`): a paragraph is one line. Two exceptions: in a code block, fences included, lines are at most 75 characters; a pipe-table row stays on one line.

## Rule 5 — One Considered Implementation

Validate the approach, then give one considered implementation per step, not code you revise at once.

## Rule 6 — Inspect Current Source

Inspect the current source before every change: it may differ from an earlier conversation, ZIP or handoff. The user may change files while you work, so watch the files you are changing.

## Rule 7 — Minimal Changes

Change only the files the work needs: no unrelated refactoring, formatting, renaming, cleanup or dependency changes. Suggest improvements after the task, and wait for approval.

## Rule 8 — Preserve Existing Behavior

Do not remove or simplify existing features or contracts to ease a new feature. Ask why something that looks like overkill exists: a decision may stand behind it.

## Rule 9 — Do NOT Clobber Changes by Others

Other agents and the user may change files while you work. Never overwrite a file changed since you read it: merge consistently, or describe the conflict to the user, propose solutions, and let them decide.

## Rule 10 — Keep the Third-Party Notices Current

When a third-party package shipped with a product is added, upgraded or removed (its dependencies included), update the third-party notices or dependency inventory in the same change: component, version, product, license at that version. `implementation.md` says where they are; where there are none, ask before creating one.

## Rule 11 — Keep Tooltips Narrow

No tooltip is wider than about 350 device-independent pixels: long text wraps, and a blank line starts a paragraph. Use the project's tooltip helper if it has one, not a plain one-line string.

# 10. Deliverable Rules

Source changes returned as a ZIP:

- Only the changed files, unless a complete solution was requested. A file to delete is included with `_DELETE` appended to its name, before the extension.
- The complete folder hierarchy, the repository's root directory included, so that the archive extracts over the working tree:

```text
Solution.202609171130.zip
└── Solution/
    └── Project/
        └── ChangedFile.cs
```

- Without `bin`, `obj`, `publish`, `TestResults`, `.vs`, `.git` and `.claude`, unless required.

# 11. Build and Verification

After changing source, build the project, or the whole solution when shared code or several components could be affected. Select tests by section 7, before delivery and after landing. A fast-forward to a verified tree reuses its results.

Never suppress a warning (`#pragma warning disable`, `NoWarn` and the like) to get a build through without saying so and why.

Report compiler errors, compiler warnings and test failures separately. Claim only what was done: a successful build only if it ran and succeeded, working on a platform only if built and tested there, interactive or command-line behavior only if the program was exercised. Say so when only one platform, or only compilation and automated tests, were covered, and when testing was not possible.

## Exercising a Program Without a Person

**Never show a test's window or dialog on the user's desktop.** A window opened by a test, or by a program you start to try it out, appears in the user's session, disrupts their work however briefly, and takes the keyboard focus. Off-screen or unactivated is not enough: Windows keeps a message box on a monitor.

Run each such test and program on a desktop of its own. On Windows: `CreateDesktop`, then `CreateProcess` with `STARTUPINFO.lpDesktop`; what the process starts is on that desktop too. `SendInput` does not reach it: drive the windows with messages from a thread attached by `SetThreadDesktop`, or run the driver on that desktop as well. Reuse a tool (section 2.2): `Tools\OnDesk` in `.projects` runs any program so. A project's `implementation.md` says what more its tests need.

What cannot run that way is not run: say it was not exercised. Your own app's panes, such as its browser pane, are exempt.

## Publishing

Publish a project's final artefacts (installers, executables, websites) to one place: its folder on the publishing drive, `%OPTIMAX_PUBLISH_DRIVE%\Software\<ProjectName>`. The publishing drive is a drive of the user's web server, mapped on each machine to a letter of its own, which the environment variable `OPTIMAX_PUBLISH_DRIVE` holds there (as `O:`): the user sets it. A script takes the drive from the variable only, and stops with a message where it is not set. A website's folder is its staging folder, from which the live site, in `WWW` on the same drive, is copied. `implementation.md` says what the project publishes and when.

# 12. Lessons Learned and Known Traps

Record a durable lesson where it applies: a trap of the project or its technology in the root `implementation.md`, a component's in its own, and a trap of working in any repository in this file's master (section 14).

### IDE Build Directories

An IDE may recreate `bin`, `obj` and the like right after a cleanup removes them. The cleanup did not fail.

### File Locks

Antivirus, Explorer preview handlers, an IDE, a test host or a running program may lock files for a while, built assemblies and documents included. Think of this before working around an apparent filesystem failure in code.

### Git Bash Rewrites Arguments That Look Like Paths

On Windows, Git Bash (MSYS2) turns an argument that looks like a POSIX path (`/`, `/api/items`) into a Windows path under Git's folder: `python client.py 9000 /` passes `C:/Program Files/Git/`. Set `MSYS_NO_PATHCONV=1` for such a command. Suspect this first when a program run from Git Bash sees a path it was not given.

# 13. Things Not to Change Without Asking

Do not change these merely because another architecture seems preferable:

- approved decisions (section 3)
- a product's language, UI framework or platform
- the target framework, platforms and architectures
- major dependencies, and adding major frameworks or dependencies
- the solution file format and the shared build settings
- the test framework
- the installer and deployment technology
- interfaces that users or other programs rely on (section 5)
- persistent settings formats and public file formats
- product and program names
- licensing
- the user interface or the architecture, by broad redesign

`implementation.md` names the current choices and may add to this list. Ask before any change with significant architectural impact.

# 14. Ending an Agent Session

Before finishing a task, verify the deliverables, then delete your scratch folders and temporary outputs. Keep deliverables, user files, and diagnostics the user asked to keep.

Before handing work over, update the `HANDOFF.md` of the project you changed, and the root one when the work affects shared code, the build, tests, scripts or several projects, or when the project has none. It records the current objective, work completed, exact files changed, important implementation decisions, build result, test result, unresolved problems, known regressions and the recommended next step. It describes the **current state**: no diary, nothing obsolete.

Update an `implementation.md` (the root's for the whole project, a component's for that component) when the work changes or adds a convention, requirement, decision or implementation detail that the next agent needs. It says how things are and why, not their history. Approved design decisions go into the design documents (section 3).

## This File Is a Copy

This `AGENTS.md` is a copy of a master in the `Templates` folder of the user's `.projects` repository. Every project's copy is identical to it.

- Never change a project's copy. Project specifics go into its `implementation.md`.
- A rule for every project is changed in the master, then copied to every project. Propose such a change to the user; do not make it on your own.
- Always alert the user to any change you make to an `AGENTS.md`, here or in the master.

## Referring to Work

Refer to a numbered or named grouping of work (milestone, increment, slice, phase, step, batch, chain of branches) only where a permanent document defines it, naming the document and its section. A permanent document is kept for its own sake (a design document, a specification, an `implementation.md`). A task's text in a to-do or done list is not one: it moves or goes away. Define a useful grouping in a permanent document first.

Otherwise refer to what can be found later: a commit by its hash, a branch by its name while it exists, a task by its title, a document by its path and section, queued work by what it waits for. This holds for everything others read: task lists, `HANDOFF.md` and `implementation.md` files, design documents, commit messages, and messages to the user and to agents.

# 15. Suspending an Agent Session

When you run autonomously through a series of tasks and the session reaches 95% of the weekly or the hourly limit, save what is needed to continue, pause safely so that the limit is not breached, and wait for the user to resume, unless the user directs otherwise.

# 16. Committing Changes to git

Work on each task in its own branch, named `claude/` plus a name that shows the task, and commit when it is done. This holds for every task, from `TO-DO.md` or not.

Land the branch in `main` as a fast-forward (`git merge --ff-only`; if `main` moved on, `git rebase main` first, reconciling conflicts), so that history is a straight line without merge commits. Then delete the branch. Where the main branch has another name, `implementation.md` says so.

Stage the files you changed by path (`git add <file> ...`), never with `git add -A`, `git add .` or `git commit -a`. Commit nothing you did not change (the user's uncommitted work, by-products of builds and of the IDE) unless it is part of the task. In a file that also holds others' uncommitted changes, stage only yours and tell the user what you left.

After a task has landed and passed "After Each Task" of `implementation.md`, push `main` to the remote it tracks, without asking: the main branch only, never a task branch, never forced. If the remote moved on, `git pull --rebase` first. A remote on a network or removable drive needs the user's explicit authorization (section 17). A project's `implementation.md` may say otherwise for its repository.

The committer is the user, `AndreW <andrew@optimax.com>`, unless the project's `implementation.md` names another for the person you work for. It comes from git's configuration, set by the user on each machine: never change it, and never give a committer yourself (`-c user.name`, `-c user.email`, `GIT_COMMITTER_NAME`, `GIT_COMMITTER_EMAIL`). Before your first commit in a repository, check `git config user.name` and `git config user.email`. If they are not that identity, do not commit, and tell the user.

The author is you, given on the commit: `git commit --author="Claude Opus 5.5 Extra <claude-opus-5-5-extra@anthropic.com>"`, with your own model's name and ID in that form, each followed by your effort or level setting ("Extra" here) if you know it. The user is the author of a commit of only their changes (their edits to `TO-DO.md` and `DONE.md`) and of a change they dictated, such as a rule they worded: leave out `--author`. When unsure whose a change is, ask first. No `Co-Authored-By:` or other attribution in the message, even if your tool adds one.

Commit messages are in the present tense: "Fix the calculation of total hours", not "Fixed ...".

Never name a machine in full in a commit message or a tracked file: drop its digits (`PC1234` is `PC`).

# 17. Data Access

Access local hard drives only. Never access a network or removable drive without explicit authorization. The publishing drive is authorized, for publishing (section 11).

# 18. Authority

When instructions conflict, the higher wins:

1. The user's explicit instruction in the current task.
2. A project's own `implementation.md`.
3. The root `implementation.md`, and the decisions the user approved in the design documents it names.
4. This `AGENTS.md`.
5. `HANDOFF.md` files, for the current state.
6. Conventions inferred from the source.

When unsure about a design decision that could materially affect existing behavior, ask first.

# 19. Working Through TO-DO.md

`TO-DO.md` holds tasks by priority, the highest first. Only when the user tells you to, work through every task not marked DONE, DEFER, STOP, IGNORE or QUESTION, top to bottom, one at a time, restarting from the top after each. What is left to the project (what to do after each task, where new tasks come from) is in `implementation.md`.

**Do not stop mid turn**: go on until no open task is left. **Never let the user wait more than 5 minutes for an update** (section 1). A user interrupt without a message means "Report now and continue working."

Read the whole list first: tasks may be related, and a choice for one must not spoil the best choice for a later one. Where `implementation.md` says that parts of the work build on one another, read what the design documents say about the later parts before settling a data structure or a contract.

## Marks

A mark starts a task's heading, before its title: `## [WORKING] Title`.

| Mark | Set by | Meaning |
|---|---|---|
| `[WORKING]` | agent | Being worked on right now |
| `[IDLE]` | agent | Started, and waiting; a dated line under it says for what |
| `[PAUSED]` | agent | Started and interrupted; the agent continues it |
| `[QUESTION]` | agent | Has a question for the user; left alone until the user removes the mark |
| `[DONE]` | agent | Finished and landed in `main` |
| `[STOP]` | user | The agent stops here and waits |
| `[DEFER]` | user | Not now: skipped until the user brings it back |
| `[IGNORE]` | user | Not to be done: skipped, and kept for the record |

- Set [WORKING] as soon as you start ***considering*** a task, before any change. It covers considering, designing, coding and checking, by you or a subagent.
- [IDLE] is for work that has stopped for now: waiting to land in `main`, for main's checks, or behind another task or a busy subagent. Set [WORKING] again when it resumes.
- At [STOP], do not process the task.
- [PAUSED] is the agent's own pause (a move to another machine, the usage limits of section 15). The task is open, in its place: set [WORKING] and continue from where its notes stand.
- Only the user removes [DEFER] and [IGNORE].

## Large Tasks

Split a task too large to land in one piece into one task per part, each in its place in `TO-DO.md` and marked [DONE] when it lands. Define the parts in a permanent document first (section 14, "Referring to Work"). The parent task keeps the user's requirement and points to that document and to the parts' tasks. It is [IDLE] while a part is open, and [DONE] after the last.

## Questions

Ask whenever something is unclear or a decision is the user's (section 3). Never ask in a blocking dialog in the chat: write the question in **bold** under its task in `TO-DO.md`, and go on with other tasks meanwhile. Record an approved decision in the design documents as part of that task.

The user must be able to answer without asking for an explanation:

- Start with the situation in plain words, with a small example where it helps (a few lines of code or of a document, a concrete case), before any internal names.
- Say in one sentence what is being decided.
- Give each choice in a line or two of plain words: what happens for the user, not how the code does it. Implementation details (class and function names) follow the choices, only where they change the decision.
- Say which choice you recommend and why, in a sentence or two, and what you assume until answered.
- Keep it short, one decision per question.
- Never ask a question whose recommendation is none of its options: ask about what would work, or whether to drop the premise (section 3).

Mark a task with an unanswered question [QUESTION], never [DONE], also a task not yet started. While it is marked, leave it alone and do not act on its answers: the user may still be editing them. When the user removes the mark, it is answered: take the bold off the question.

## Working a Task

Work in a branch off `main` and land it as section 16 says, pulling `main` first. At most four subagents work at once: builds and checks share the machine, so land work before starting more.

Mark the task [DONE] only when it is completely done: landed in `main`, and passed "After Each Task" of `implementation.md`. Reuse test results when `main` fast-forwards to the verified tree. If integration changed the tree, run the tests that could be affected. Do not keep a landed task open for what comes up later, even from an answer to one of its questions: make that a new task.

## After Each Task

Do what the project's `implementation.md` says under "After Each Task": its build, its publish step, and of its checks and tests those the change could affect (section 7). Without such a section, build the solution in Release mode and select tests by section 7, which also says how little is left after a change to documents alone. Say in the task's notes which checks could not be run and on which platforms the work was not tried (section 11). Then push `main` (section 16).

## Done Tasks

Move a [DONE] task from `TO-DO.md` to the end of `DONE.md`. To reject it, the user moves it back without the mark, with a line saying what is wrong: it is an open task again, in the place the user gave it.

## TO-DO.md and DONE.md in git

Your edits to both files (marks, questions, moving a done task) go into the task's commit, with you as author. The user's uncommitted edits to either are committed first, on their own, with the user as author (section 16).

`TO-DO.md` is live: the user may be adding tasks, answering questions or moving a rejected task back. Check it for changes before editing it or taking up a task, and while you work. When it changed, re-read it **from the beginning**. Switching branches must never overwrite the user's or another agent's uncommitted edits, to it or to any other file.

## Where a Run Ends

At the end of the file, or at the line `# END-OF-TO-DO` or `# STOP`, whichever comes first. Do NOT work on tasks beyond it.

## Proceed Autonomously

Keep generating the tasks that come next, without waiting for approval: from where `implementation.md` says planned work is recorded, in its order, or else from what the user's tasks and the project's documents call for. Turn open questions recorded there into questions for the user when the work reaches them. Insert the tasks you can predict into `TO-DO.md`, below the open tasks and above `# END-OF-TO-DO`.

Guess reasonably about implementation details, and say in the task's notes what you guessed. A guess never settles an open decision or changes an approved one (section 3): ask, and continue with other work.

The run ends when nothing more follows from the user's tasks and the project's documents. Do not invent work.

End of AGENTS.md.
