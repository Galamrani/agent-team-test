# Agent Team: architecture (Ports & Adapters)

> This is the structural design of Agent Team: **Ports & Adapters in one process**. It covers what each part is, why we need it, and how the main flows move through the parts. The structure is settled: §8 lists the design decisions, and §9 explains why this shape was chosen over four others.
>
> **Building it?** Start with [SPEC.md](SPEC.md): the full behaviour, file formats, external commands, tests and build plan. This document is its companion for the code structure.
>
> **Diagrams.** The diagrams are Mermaid. They render on GitHub, in JetBrains IDEs, and in VS Code's built-in Markdown preview (version 1.121 or later; no extension needed). The big picture is also drawn in plain text (§1) so it can be read anywhere.

**Contents**
1. [The idea in one picture](#1-the-idea-in-one-picture)
2. [Why ports: turning one dependency around](#2-why-ports-turning-one-dependency-around)
3. [The parts: what each one is and why we need it](#3-the-parts-what-each-one-is-and-why-we-need-it)
4. [Who may talk to whom](#4-who-may-talk-to-whom)
5. [Flows](#5-flows)
6. [Code layout](#6-code-layout)
7. [Errors and outcomes](#7-errors-and-outcomes)
8. [Design decisions](#8-design-decisions)
9. [Why this shape](#9-why-this-shape)

---

## 1. The idea in one picture

The system has an **inside** and an **outside**.

- **Inside** is the *core*: the rules of the team. It covers the plan, the dev ⇄ QA loop, the review, and when to call you.
- **Outside** is everything the core can't control: you, the task board, herdr, git, GitHub, bash.

The core never talks to the outside directly. For each thing it needs, it defines a small interface, called a **port**. A small class, called an **adapter**, implements that port for one technology. To replace a technology, you write a new adapter. The core doesn't change.

```
  you:  team run T1 --yes
          │
┌─ FRONTEND · AgentTeam.Cli ──────────────────────────────────────────────────────
│  parse args · print progress · ask "approve plan? [y/N]" · ring the bell
└─────────┬───────────────────────────────────────────────────────────────────────
          │ calls TeamApi
┌─────────▼─ CORE · AgentTeam.Core ───────────────────────────────────────────────
│  API       TeamApi: Board · Add · Run · Answer · Clean · Doctor   ← the only way in
│  Workflow  TaskRunner: Start checks → Planning → Build (Dev ⇄ QA waves) → Review → Publish
│  Agents    one turn = assignment file → prompt → check (files + git) → nudge
│  Domain    TaskItem · Plan · RunState · Waves · Outcome         (pure, no I/O)
│  Ports     ITaskBoard  IAgentRuntime  ISourceControl  ICodeHost  IShell  IRunStore  IOperator
└─────────▲───────────────────────────────────────────────────────────────────────
          │ implement the ports   (dependencies point INTO the core)
┌─────────┴─ ADAPTERS · AgentTeam.Adapters ───────────────────────────────────────
│  ITaskBoard      ◄ JsonFileBoard      tasks.json               ← your "DB"   later: Jira
│  IAgentRuntime   ◄ HerdrRuntime       herdr CLI                              later: tmux
│  ISourceControl  ◄ GitSourceControl   git worktrees, merge, push
│  ICodeHost       ◄ GitHubCli          gh pr create                           later: GitLab
│  IShell          ◄ BashShell          TEST_CMD, SETUP_CMD, each with a time limit
│  IRunStore       ◄ FileRunStore       .team/runs/<task>/
│  IOperator       ◄ ConsoleOperator    (lives in the Cli: the frontend reaches the human)
└─────────────────────────────────────────────────────────────────────────────────
```

The same picture, rendered:

```mermaid
flowchart TB
    you(["You, in a herdr pane"])

    subgraph FRONT["FRONTEND · AgentTeam.Cli"]
        cli["Commands<br/>board · add · run · answer · clean · doctor"]
        cop["ConsoleOperator<br/>progress · y/N · bell"]
    end

    subgraph CORE["CORE · AgentTeam.Core"]
        api["API · TeamApi<br/>the only way in"]
        wf["Workflow<br/>TaskRunner + stages"]
        ag["Agents<br/>the turn protocol"]
        dom["Domain<br/>pure rules and data"]
        subgraph PORTS["PORTS · interfaces owned by the core"]
            pBoard["ITaskBoard"]
            pStore["IRunStore"]
            pRun["IAgentRuntime"]
            pScm["ISourceControl"]
            pHost["ICodeHost"]
            pShell["IShell"]
            pOp["IOperator"]
        end
    end

    subgraph ADAPT["ADAPTERS · AgentTeam.Adapters"]
        aBoard["JsonFileBoard"]
        aStore["FileRunStore"]
        aRun["HerdrRuntime"]
        aScm["GitSourceControl"]
        aHost["GitHubCli"]
        aShell["BashShell"]
    end

    subgraph WORLD["OUTSIDE WORLD"]
        wTasks[("tasks.json")]
        wRuns[(".team/runs/")]
        wHerdr["herdr"]
        wGit["git"]
        wGh["GitHub via gh"]
        wBash["bash"]
    end

    you --> cli
    cli --> api
    api --> wf
    wf --> ag
    wf -.-> dom
    ag -.-> dom
    wf --> PORTS
    ag --> PORTS
    cop -. implements .- pOp
    pBoard -.- aBoard --> wTasks
    pStore -.- aStore --> wRuns
    pRun -.- aRun --> wHerdr
    pScm -.- aScm --> wGit
    pHost -.- aHost --> wGh
    pShell -.- aShell --> wBash

    classDef fe fill:#fff4e5,stroke:#d9822b,color:#111
    classDef core fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef port fill:#f3e8fd,stroke:#8e44ad,color:#111
    classDef adapter fill:#f1f3f4,stroke:#777,color:#111
    classDef world fill:#ffffff,stroke:#999,color:#111,stroke-dasharray: 4 3
    class you,cli,cop fe
    class api,wf,ag,dom core
    class pBoard,pStore,pRun,pScm,pHost,pShell,pOp port
    class aBoard,aStore,aRun,aScm,aHost,aShell adapter
    class wTasks,wRuns,wHerdr,wGit,wGh,wBash world
```
*Dotted line between a port and a class: that class implements the port.*

**Words used in this document**

| Word | Meaning here |
|---|---|
| **Core** | The inside: our rules. It references no other project, never starts a process and never touches the console. Its only file access is the handoff files an agent reads and writes, and only the Agents module does that (§4, rule 2). |
| **Port** | An interface the core defines for something it needs from outside, e.g. `ITaskBoard`, "a place where tasks live". |
| **Adapter** | A class that implements a port with one technology, e.g. `JsonFileBoard`, "tasks live in tasks.json". |
| **Driving side** | The side that starts an action by calling the core: you, through the CLI. |
| **Driven side** | What the core calls to get work done: the board, herdr, git, gh, bash, and also you when it needs an answer. |
| **Composition root** | The one place that chooses the adapters and plugs them into the core. |

"Hexagonal" is just the traditional name. The shape doesn't matter. What matters is the split between *inside* and *outside*.

---

## 2. Why ports: turning one dependency around

This one move is what makes everything else work. Without a port, the logic depends on the tool. With one, the tool depends on the logic's interface.

```mermaid
flowchart TB
    subgraph Direct["Without a port: the logic depends on herdr"]
        direction LR
        s1["Agent logic"] -->|"creates the herdr client<br/>knows 'idle', 'blocked', tabs"| h1["herdr client<br/>(herdr details)"]
    end
    subgraph Port["With a port: both depend on it"]
        direction LR
        s2["FileHandoffAgents<br/>(logic)"] -->|"calls"| p2{{"IAgentRuntime<br/>(port, owned by Core)"}}
        h2["HerdrRuntime<br/>(adapter)"] -->|"implements"| p2
    end
    Direct ~~~ Port
    classDef core fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef port fill:#f3e8fd,stroke:#8e44ad,color:#111
    classDef adapter fill:#f1f3f4,stroke:#777,color:#111
    class s1,s2 core
    class p2 port
    class h1,h2 adapter
```

What turning it around gets us:

1. **Replace.** A `TmuxRuntime` that implements `IAgentRuntime` plugs into the same place. The logic doesn't change.
2. **Fake.** A test hands the logic a `ScriptedRuntime` and checks the whole dev ⇄ QA loop in milliseconds, with no herdr, no agents and no waiting.
3. **Read.** The logic says what it wants in its own words ("send this agent a message and wait until it stops"), not in herdr's words (`agent wait --until idle --until done --timeout 60000`).

---

## 3. The parts: what each one is and why we need it

### 3.0 Overview

| Part | Lives in | In one line | Why we need it |
|---|---|---|---|
| **Frontend** | `Cli/Commands`, `Cli/ConsoleOperator` | How you talk to the system | Change or add UIs without touching the logic |
| **Composition root** | `Cli/Composition.cs` | Builds everything at startup | Only one file knows the concrete classes |
| **API** | `Core/Api` | The list of things the system can do | One way into the core, so the logic doesn't live in commands |
| **Workflow** | `Core/Workflow` | The pipeline itself | This *is* the product, and it must be readable and testable |
| **Agents** | `Core/Agents` | How we talk to one agent | Keeps the file protocol out of the workflow |
| **Domain** | `Core/Domain` | Shared words and pure rules | Rules you can test with no setup |
| **Ports** | `Core/Ports` | What the core needs from outside | The points where a technology can be swapped |
| **Adapters** | `Adapters/<Port>.<Tech>` | One technology each | Can be replaced and faked |

The cards below all use the same layout: **What**, **Why we need it**, **Knows / Doesn't know**, **Shape**. "Shape" is a C# sketch that we refine in Phase 1.

---

### 3.1 Frontend: `AgentTeam.Cli`

**What.** The `team` command. Each command does three things: parse the arguments, call `TeamApi`, print the result and choose the exit code. Next to the commands sits `ConsoleOperator`, which implements the `IOperator` port for a terminal. It prints timestamped progress lines, asks the plan question (`[y/N]`), rings the bell, and runs `NOTIFY_CMD`.

**Why we need it.** If the pipeline itself called `Console.ReadLine()` to ask about the plan, the logic would *be* the terminal UI, and a second UI would mean editing the logic. With a separate frontend, a web page or a herdr sidebar is just another frontend. It calls the same `TeamApi` and implements `IOperator` in its own way: a button instead of `[y/N]`, a toast instead of the bell.

**Where herdr fits.** You still *watch* and *answer* the agents in herdr tabs, and that doesn't change. herdr is your window onto the **agents**. The CLI is your window onto the **orchestrator**. In the code, herdr is something the core drives, so it sits behind a port (§3.8.3).

**Knows:** argument syntax, how output looks, exit codes, the terminal.
**Doesn't know:** herdr, git, tasks.json, the order of the pipeline.

**Shape**
```csharp
interface ICommand { string Name { get; } Task<int> ExecuteAsync(IReadOnlyList<string> args, CancellationToken ct); }

// RunCommand, roughly all of it:
var request = RunRequest.Parse(args);                 // "T1 --yes --all" → (TaskId: "T1", All: true, Approved: true)
var result  = await api.RunAsync(request, ct);
Print(result);
return result.AnyBlockedOrFailed ? ExitCodes.Failure : ExitCodes.Success;
```
**Rule:** a command is parse → call → print, about 20–40 lines. If a command needs an `if` about tasks, that logic belongs in `TeamApi`.

---

### 3.2 Composition root: `Cli/Composition.cs`

**What.** Startup code that runs once per `team` command:
1. Loads the settings: `config.sh`, then your `config.local.sh`, then the environment (§3.8.8).
2. Creates one adapter per port, choosing it by `BOARD` / `RUNTIME` / `CODE_HOST`. Each adapter reads its own keys.
3. Hands the adapters to `TeamApi`.

**Why we need it.** *Something* has to know the concrete classes. If one file does, a swap is a one-line change. Without it, `new HerdrRuntime(...)` spreads to every place that needs an agent. We use no DI container. Plain `new` keeps the tool free of NuGet packages and keeps the wiring visible.

**Knows:** every concrete adapter class and every config key that selects one.
**Doesn't know:** any rules. There are no `if`s about tasks here.

**Shape**
```csharp
public static async Task<(TeamApi Api, ConsoleOperator Human)> BuildAsync(string teamDirectory, CancellationToken ct)
{
    var config   = await ConfigSh.LoadAsync(teamDirectory, ct);   // config.sh, then config.local.sh, then the environment
    var git      = await GitSourceControl.OpenAsync(teamDirectory, config.Get("WORKTREE_ROOT", ""), config.Get("REMOTE", "origin"), ct);
    var team     = Path.Combine(git.RepositoryRoot, git.TeamFolder);   // the main checkout's tool folder, as git sees it
    var settings = config.ToSettings(git.TeamFolder);              // typed, only what the core uses: Project, Roles, Limits, Gates
    var human    = new ConsoleOperator(settings.Gates.NotifyCommand);
    var runs     = new FileRunStore(Path.Combine(team, "runs"), settings.Project.InTeamFolder("runs"));

    ITaskBoard board = config.Get("BOARD", "json") switch
    {
        "json"    => new JsonFileBoard(Path.Combine(teamDir, "tasks.json")),
        var other => throw new TeamException($"unknown BOARD '{other}' in config.sh"),
    };
    IAgentRuntime runtime = config.Get("RUNTIME", "herdr") switch
    {
        "herdr"   => new HerdrRuntime(runs.Root, HerdrOptions.From(config.Get), scope: git.RepositoryRoot),  // see §3.8.3
        var other => throw new TeamException($"unknown RUNTIME '{other}' in config.sh"),
    };
    ICodeHost host = config.Get("CODE_HOST", "github") switch { "github" => new GitHubCli(git.RepositoryRoot), … };

    // ReadTexts: the role files and docs/GUIDELINES.md of this (the main checkout's) tool folder, read once per command.
    return (new TeamApi(settings, ReadTexts(team), board, runs, runtime, git, host, new BashShell(), human), human);
}
```
Composition provides **only the ports**. `TeamApi` builds the core's own objects itself: the stages, `FileHandoffAgents`, `TaskRunner`. So the composition stays short, and the core's inner structure stays private.

**An adapter's settings belong to the adapter.** `HerdrOptions` (`NEEDS_YOU_MAX_MIN`, `START_TIMEOUT_MS`, `BLOCK_POLL_S`) lives in `Adapters/Runtime.Herdr/` and reads its keys from the loaded config, the same way a Jira adapter would read `JIRA_URL`. The core's `Settings` holds only what the core itself uses. Otherwise every new runtime would add its keys to the core. No adapter gets `IOperator`: the herdr adapter tells the core when you're needed, and the core alerts you (§3.8.3).

---

### 3.3 API: `Core/Api/TeamApi`

**What.** The use cases, meaning the full list of things the system can do: **Board, Add, Run, Answer, Clean, Doctor**. They take plain requests in and give plain results back. They never print anything.

**Why we need it.**
- **One way in.** Every frontend calls the same six methods, so no frontend repeats any logic. Otherwise picking the next task, computing ids, the clean steps and the doctor checks end up inside the commands, and every new frontend has to copy them.
- **A home for rules about the *request*,** as opposed to rules about the pipeline:
  - With no ID, take the next todo task by priority.
  - `--all` repeats.
  - Check the tools first, including git's `user.name` and `user.email`: agents commit, and so does every merge (§3.8.4).
  - A task with a PR doesn't run again.
  - `Answer` saves your answer for the agent that asked. It goes to the planner while planning is blocked, or to the one blocked job; with several, you name the job (`s2`, `fix1`). With no open question it refuses. The next `team run T1` hands the answer over (§5.8).
  - Keep `.team/io/`, `.team/runs/`, `.team/tasks.json` and `.team/config.local.sh` out of git. If git tracks one of them anyway, warn with the command that fixes it (§3.8.1).
  - When picking the next task, a task whose run has started isn't `todo`, whatever the board says. It's skipped with a message: "T1 shows todo on the board, but its run is at Building. To start over: team clean T1 --reset" (§5.9).
  - A task that another `team` process is running is skipped (§3.8.2).
  - `--all` never runs the same task twice in one go, so whatever goes wrong, it can't loop forever.
  - `--all` stops when the reason is about the repository rather than the task: failed start checks (main out of date, tests failing on main, §5.3.1), or agents that can't work (§5.5). Every later task would stop the same way.
  - `--all` is for **independent** tasks. Every task starts from the base branch, and T1's PR is still open when T2 starts, so T2 never sees T1's changes (§8, question 7).

**Knows:** the use cases, which workflow to start, and the ports. Simple use cases like Board and Add go straight to `ITaskBoard`.
**Doesn't know:** the console, herdr, any file format.

**Shape**
```csharp
public sealed class TeamApi            // a class, not an interface: there is only one core
{
    public Task<IReadOnlyList<TaskView>> BoardAsync(CancellationToken ct);
    public Task<TaskView>    AddAsync(string title, string? description, CancellationToken ct);
    public Task<RunResult>   RunAsync(RunRequest request, CancellationToken ct);     // TaskId?, All, Approved, SkipBaseline
    public Task<AnswerResult> AnswerAsync(string taskId, string? job, string text, CancellationToken ct);  // job: s2, fix1, or null
    public Task<CleanResult> CleanAsync(string taskId, bool reset, CancellationToken ct);
    public Task<DoctorReport> DoctorAsync(CancellationToken ct);
}
```
The results are data: `TaskView` (id, title, status, PR, subtasks), `RunResult` (one `Outcome` per task that ran), `AnswerResult` (who gets the answer), `CleanResult`, and `DoctorReport` (a list of `ok` / `warn` / `FAIL` lines). The frontend decides how they look.

---

### 3.4 Workflow: `Core/Workflow`

**What.** The pipeline:
- `TaskRunner`
- the stages: `StartChecks`, `PlanningStage`, `ApprovalStep`, `BuildStage`, `DevQaLoop`, `ReviewStage`, `PublishStage`
- the helpers:
  - `TestGate` runs `TEST_CMD` through `IShell`, with `TEST_TIMEOUT_MIN` as the limit. With `SERIAL_TESTS=1`, test runs take turns (§5.5).
  - `Run` is the context of one run: the task, its `RunState` and its log. `RunState` is an immutable record, and the only way to change it is `run.UpdateAsync(s => s with { … })`. That call takes the run's lock, applies the change, saves `state.json` and copies the progress to the board, one change at a time. Parallel Dev ⇄ QA loops finish at the same moment, so without the lock two saves could corrupt the state or crash the run. A failed board write doesn't stop the run (§5.10). `Run` also counts silent turns across all agents (§5.5) and numbers the attempts (§5.9), under the same lock.
  - `RunLog` writes timestamped, tagged lines, one at a time.

**Why we need it.** This is the product: the order of the steps, the loops, the limits, and when to stop and call you. As its own module, it talks only in domain words (plan, verdict, merge) and through ports. That means:
- It reads like `flow/1-pipeline.md`.
- You can test it without herdr, git or agents (§5.14).
- Nothing in it changes when a technology changes.

**Knows:** the order of the stages, the limits (`MAX_QA_ROUNDS`, `MAX_REVIEW_ROUNDS`, `MAX_PARALLEL`), when to alert you, what to save and when.
**Doesn't know:** `.team/io` file names, herdr, git flags, JSON, files of any kind. plan.json is read and written through `IRunFolder` (§3.8.2).

**Each stage's constructor lists exactly what it uses,** instead of taking one shared bag of services:

| Class | Uses |
|---|---|
| `TaskRunner` | the stages below, `IRunStore`, `ITaskBoard` (through `Run`) |
| `StartChecks` | `ISourceControl`, `IShell` (for `SETUP_CMD`), `TestGate`, `IOperator` |
| `PlanningStage` | `IAgentTeam`, `IOperator` |
| `ApprovalStep` | `IOperator`, `IAgentTeam` (closes the planner once you approve) |
| `BuildStage` | `ISourceControl`, `IShell` (for `SETUP_CMD`), `DevQaLoop`, `IAgentTeam` (closes a subtask's agents once it's merged), `IOperator` |
| `DevQaLoop` | `IAgentTeam`, `TestGate`, `IOperator` |
| `ReviewStage` | `IAgentTeam`, `TestGate`, `DevQaLoop`, `IOperator` |
| `PublishStage` | `ISourceControl`, `ICodeHost` |
| `TestGate` | `IShell` |

**Shape** (`TaskRunner`, in full)
```csharp
public async Task<Outcome> RunAsync(TaskItem task, RunOptions options, CancellationToken ct)   // Approved, SkipBaseline
{
    var run = await Run.OpenAsync(task, runs, board, ct);      // RunState from runs/<t>/state.json, or a new one
    if (run.Stage == Stage.Done)       return Outcome.Done($"{task.Id} already has a PR: {run.PullRequest}");
    if (run.Stage == Stage.Publishing) return await publish.RunAsync(run, ct);     // only push + PR are retried

    Outcome o;
    if (run.IsNew && !(o = await start.RunAsync(run, options, ct)).IsDone) return o;   // Blocked: nothing saved, still todo
    if (!(o = await planning.RunAsync(run, ct)).IsDone)                   return o;   // Blocked: planner failed or has questions
    if (!(o = await approval.RunAsync(run, options.Approved, ct)).IsDone) return o;   // Paused: waiting for your OK
    if (!(o = await build.RunAsync(run, ct)).IsDone)                      return o;   // Blocked: a subtask did not pass
    if (!(o = await review.RunAsync(run, ct)).IsDone)                     return o;   // Blocked: not approved in time
    return await publish.RunAsync(run, ct);
}
```
Every stage skips the work that `RunState` already records as finished. That's why running a task again resumes it (§5.9). The start checks run only for a **new** run: a resumed run keeps the base it started from (§5.3.1).

---

### 3.5 Agents: `Core/Agents`

**What.** How we talk to one agent: the **turn protocol**. The workflow sees `IAgentTeam`, which has one method per kind of turn, and each returns a *typed* answer. `FileHandoffAgents` implements it. For each turn it:
1. Writes the assignment file: the role file, the assignment, your answer if you gave one (§5.8), and the guidelines line.
2. Notes the worktree's commit, starts the agent if needed, and sends the one-line prompt through `IAgentRuntime`.
3. When the agent stops, runs the **turn check**, where files and git decide whether the turn is finished.
4. Nudges with the missing sentence, up to `NUDGES` times.
5. Parses the first line (`STATUS:` or `VERDICT:`, markdown decoration allowed).
6. Copies the note or report to the run folder.

**Read-only roles leave no trace.** The planner, QA and the reviewer may not change code. Throwing away only their *uncommitted* changes (`reset --hard HEAD`) isn't enough: a commit would survive, and a reviewer could approve a change it made itself. So the read-only turn check also asks: still on the branch, at the commit noted in step 2? If not, the worktree is put back at that commit and the agent is nudged: "You are read-only: your commit was undone. Write what should change in your report instead." Uncommitted leftovers are thrown away after every read-only turn.

**The developer's check, in full:** the note says `DONE`, the tree is clean, the worktree is still on its branch, there are new commits, a required ref is merged, and none of the new commits touch the tool's own folder (`.team/`, except with `ALLOW_TEAM_EDITS=1`). That last one keeps a developer from "fixing" the tests by setting `TEST_CMD=true` in config.sh. The running orchestrator never reads a worktree's copy (§5.1), but the commit would reach the PR. `ALLOW_TEAM_EDITS=1` is for a repository that develops this tool itself.

**Nothing to change.** A developer may answer `STATUS: NO_CHANGE` with a reason, when the work is already there: an earlier subtask did it, or a review item is already handled. The check then skips "new commits", and the reason goes to whoever checks next: QA tests the subtask as usual, and the next review round reads it. Without this, the only honest answer would be `BLOCKED`, and a rerun would ask the same thing forever; the nudge "no new commits" would also push an agent to make a junk commit. It isn't allowed for a merge fix, which must merge. **Disagreeing** with QA or the reviewer is `BLOCKED` (`roles/dev.md`): you decide those.

**Why we need it.** Without it, the file protocol leaks into every stage: each stage builds file names and compares first lines itself. Here the split is:
- The workflow says **what**: "develop s1, and here is QA's report".
- It gets back a **typed answer**: `Done`, `Blocked(reason)`, `Pass`, `Fail(report)` or `Approve(pr)`.
- File names, `STATUS:` / `VERDICT:` lines, nudge wording and spec wording live only here.

If you later want agents to answer in JSON, or to drive them through an SDK, only this module changes.

**Why it's in the core and not an adapter.** The protocol is *our policy*: "files and git decide, never the agent's words". It's the same for every runtime. The swappable outside thing sits underneath it: `IAgentRuntime` (herdr). The interface `IAgentTeam` still matters, because workflow tests replace it with a scripted fake (§5.14).

**Knows:** the io file names, the role files, the first-line protocol, the turn checks, the nudges, and how to turn a `Spec` or `Feedback` into markdown. It's the only part of the core that touches files, and only the handoff files under a worktree's `.team/io/` (§4, rule 2).
**Doesn't know:** herdr commands, the pipeline order, limits other than `NUDGES`.

**When an agent needs you,** the runtime says so through the `IWaitWatcher` that this module hands to every call (§3.8.3). This module then alerts you through `IOperator` and writes the line to run.log, so every alert is in the log.

**Shape** (pseudo-C#: `A | B` means "one of these cases", written as a small sealed record hierarchy)
```csharp
interface IAgentTeam
{
    Task<PlanTurn>    PlanAsync(PlanJob job, CancellationToken ct);
    Task<DevTurn>     DevelopAsync(DevJob job, int round, Feedback? feedback, CancellationToken ct);
    Task<QaTurn>      TestAsync(DevJob job, int round, string? noChangeReason, CancellationToken ct);
    Task<ReviewTurn>  ReviewAsync(ReviewJob job, int round, CancellationToken ct);
    Task<ProbeResult> ProbeAsync(RoleSetup setup, int number, string directory, Action started, CancellationToken ct);  // `team doctor`
    Task              ReleaseAsync(IReadOnlyList<string> agents, CancellationToken ct);   // close agents whose work is done
    bool              StatusFieldUnrecognised { get; }                                     // doctor's status-field warning
}

// How the Agents module reports, without calling the workflow: the workflow's RunLog implements it,
// so every nudge and every alert reaches run.log.
interface IAgentLog { void Info(string? tag, string message); Task AlertAsync(string? tag, string message, CancellationToken ct); void Raw(string text); }

// What the workflow hands over: typed. This module turns it into .team/io files.
record DevJob(string Name, string AgentSuffix, IWorktree Worktree, Spec Spec, string DiffBase, string? MustContain,
              string? Answer);   // your answer to this job's last BLOCKED (§5.8); PlanJob has one too
Spec     = SubtaskSpec(PlannedSubtask) | MergeConflictSpec(string subtaskId, string branch)
         | IntegrationTestsFailedSpec(ShellResult tests) | ReviewFixSpec(Report review)
Feedback = TestsFailed(ShellResult tests, int round) | QaReported(Report report)
// A developer's NO_CHANGE reason travels with the job to QA, or to the next review round.
// ShellResult.End can be TimedOut (§3.8.6). This module words that for the developer:
// "the tests did not finish within 20 minutes: look for a hang or an endless loop".

// What comes back: typed. The workflow never reads a first line.
PlanTurn   = Planned(Plan, string json) | Failed(string why) | Silent   // a "BLOCKED:" subtask = questions: the workflow sees Plan.Question
DevTurn    = Done | NoChange(string reason) | Blocked(string reason) | Failed(string why) | Silent
QaTurn     = Pass | Fail(Report report) | Failed(string why) | Silent
ReviewTurn = Approve(string prTitle, string prBody) | Changes(Report report) | Failed(string why) | Silent
// Silent: after every nudge the agent produced nothing at all (no answer file, no commit, no change).
// Usually it can't work: a usage limit or an expired login. The workflow treats it differently (§5.5).
```

---

### 3.6 Domain: `Core/Domain`

**What.** The shared words and the pure rules:
- `TaskItem`, `TaskProgress`, `TaskStatus`
- `Plan`, `PlannedSubtask`, `PlanValidator`
- `RunState` and `Stage`
- `Waves`
- `Names`
- `Outcome`

**Why we need it.**
- **Rules you can test in milliseconds with no setup.** For example: is this plan valid, which subtasks are ready, what status does the board show for this stage, what is the slug of `PROJ-12`.
- **One meaning per word.** "Subtask merged" means the same thing in every module.

These classes carry no JSON attributes and never read files: the tasks.json and state.json formats live in their adapters, and `PlanValidator` checks plan text it is handed.

**Knows:** nothing outside itself. There's no `async` and no I/O in this folder.

**Shape** (examples)
```csharp
IReadOnlyList<string> Waves.Next(IReadOnlyList<SubtaskState> subtasks, int maxParallel); // ready = todo + deps merged
PlanCheck             PlanValidator.Check(string json, int maxSubtasks);                 // a Plan, or the nudge sentence
TaskStatus            RunState.BoardStatus;     // Blocked → blocked; else Planning → planning … Done → pr_open
string                Names.Slug("T1");         // "t1"
string                Names.Developer("t1", "s1");     // "dev-t1-s1" (herdr adds a repo prefix, §3.8.3)
string                Names.SubtaskBranch("t1", "s1"); // "team/t1-s1"
bool                  Names.BelongsToTask("api", "team/api-v2-s1");   // false: only team/api and team/api-s<n>
```
- **`PlanValidator`** checks ids `s1…`, a title, acceptance criteria, at most `MAX_SUBTASKS`, dependencies that name other subtasks, and **no dependency cycles**. Rejecting only a subtask that depends on itself isn't enough: `s2 → s3 → s2` would pass, and the build would stop later with a puzzling "work left, none ready". Instead the planner is nudged: "s2 and s3 depend on each other: s2 → s3 → s2". The same check runs on a plan.json you edited (§5.9).
- **`Names.BelongsToTask`** is the one rule for "is this branch or worktree folder part of task t1?". `team clean` uses it. A prefix match (`team/<slug>-*`) would let cleaning task `api` also delete task `api-v2`'s branches and worktrees (§5.11).
- **`RunState`** is immutable. Only `Run` changes it, one change at a time (§3.4).

---

### 3.7 Ports: `Core/Ports`

**What.** The interfaces for every outside system. They belong to the **core**: the core states what it needs, in its own words, and adapters fit that.

**Why we need them.** They're the reason the modularity works. Two rules keep them useful:
1. **A port is named after its role, not its technology.** `ITaskBoard`, not `IJsonFile`. `IAgentRuntime`, not `IHerdr`.
2. **A port speaks domain types.** It takes and returns `TaskItem` and `TaskProgress`, never JSON nodes or Jira issues. That's why the Jira swap is one new file.

**The two kinds of port.**
- The **driving** port is how the world calls us. That's `TeamApi` (§3.3).
- The **driven** ports are how we call the world. There are seven, listed below.
- `IOperator` is a driven port that the *frontend* implements. To the core, you are an outside system too: one it sometimes has to ask a question.

| Port | The core needs to… | Methods | Adapter today | Possible later |
|---|---|---|---|---|
| `ITaskBoard` | read tasks, show progress to people | 4 | `JsonFileBoard` | Jira, Linear, GitHub Issues |
| `IRunStore` | remember where a run stands, keep reports | 2 (+ `IRunFolder`) | `FileRunStore` | a database (unlikely) |
| `IAgentRuntime` | start an agent, send a message, wait, close it | 5 | `HerdrRuntime` | tmux, headless CLI, cloud |
| `ISourceControl` | isolated workspaces, is the base current, commit checks, merge, push | 7 (+ `IWorktree`) | `GitSourceControl` | (git stays; still faked in tests) |
| `ICodeHost` | open a pull request, or reuse the open one | 2 | `GitHubCli` | GitLab, Bitbucket |
| `IShell` | run your `TEST_CMD` / `SETUP_CMD` within a time limit | 1 | `BashShell` | PowerShell |
| `IOperator` | show progress, alert you, ask you | 3 | `ConsoleOperator` (Cli) | web UI, herdr sidebar |

---

### 3.8 Adapters: one technology each

Every adapter has its own folder, named `Adapters/<Port>.<Technology>/`, and exposes **one public class**. Everything else in the folder is `internal`. Adapters never use each other. They may share small helpers from `Adapters/Shared/`, such as the process runner.

#### 3.8.1 Board, your "DB": `ITaskBoard` → `JsonFileBoard`

**Why a port.** Tasks may live in tasks.json today and in Jira, Linear or GitHub Issues tomorrow. The core needs exactly four things from any of them: list, find, add, save progress.

**The board is not the run's memory.** The core *reads* a task once, at the start of a run. After that it only *writes* to the board: a copy of the progress, made from `RunState`. It never asks the board what to do next. So a slow, remote board with its own status names never sits in the scheduling loop (§9.4).

**tasks.json is your local board, and it isn't committed.** If it were in git, every status change would leave your main checkout with an uncommitted change. If main only accepts changes through PRs, that change could never reach anyone else. It would also give every worktree its own stale copy of the board. So `.team/tasks.json` goes into `.git/info/exclude`, next to `io/` and `runs/`. A missing file is an empty board, and `team add` creates it. If git already tracks the file, `team run` and `team doctor` warn and print the one command that fixes it: `git rm --cached .team/tasks.json`. **A board shared with a team** comes from a shared adapter, such as GitHub Issues or Jira (§5.13). That's what the port is for.

**The adapter hides:**
- the JSON format (snake_case keys, status names)
- keeping fields it doesn't know
- atomic writes, and a lock *across processes* around every read-change-write. Two runs of different tasks in two panes, or `team add` during a run, must not lose each other's updates, so a lock inside one process isn't enough.
- the id rule (`T<highest+1>`) and the default priority

Jira would choose its own keys (`PROJ-123`), so the id rule belongs to the board and not to the core.

```csharp
interface ITaskBoard
{
    Task<IReadOnlyList<TaskItem>> ListAsync(CancellationToken ct);
    Task<TaskItem?> FindAsync(string taskId, CancellationToken ct);
    Task<TaskItem>  AddAsync(NewTask task, CancellationToken ct);                       // the board picks the id
    Task SaveProgressAsync(string taskId, TaskProgress progress, CancellationToken ct); // status, branch, PR, subtasks
}
```

#### 3.8.2 Run store: `IRunStore` → `FileRunStore`

**What.** The orchestrator's private memory of each run: `state.json`, `plan.json`, `reports/`, `logs/` and `run.log` under `.team/runs/<task>/`.

**Why it's separate from the board.** The two have different owners and lifetimes.
- The **board** is the list of work for *people*: your local tasks.json, or your team's Jira.
- The **run store** holds the *orchestrator's* scratch data and history.

Keeping them apart means a Jira board never has to store our internals, and the run's memory is always local and fast.

**One process per task.** `OpenAsync` takes an OS file lock on `runs/<t>/lock` and holds it until the run or the clean ends (the holder's process id is in `lock.pid`: on macOS a process holding `lock` keeps others from even reading it). A second `team run T1` in another pane, or `team clean T1` while T1 runs, gets "T1 is already running in process 4242". The OS releases the lock when the process ends, even in a crash, so there's never a stale lock to delete. The process id in the file is only there for the message.

```csharp
interface IRunStore
{
    Task<IRunFolder> OpenAsync(string slug, CancellationToken ct);   // locks the task; TaskBusyException if another process has it
    Task DeleteAsync(string slug, CancellationToken ct);
}
interface IRunFolder : IAsyncDisposable                            // disposing releases the lock
{
    string Location { get; }                                             // ".team/runs/t1", for messages; nobody opens files by path
    Task<RunState?> LoadStateAsync(CancellationToken ct);                // a newer format → UnknownStateVersionException
    Task SaveStateAsync(RunState state, CancellationToken ct);           // atomic write, with "version": 1
    Task<string?> LoadPlanAsync(CancellationToken ct);                   // plan.json as it is now, with your edits
    Task SavePlanAsync(string json, CancellationToken ct);
    Task SetPlanAsideAsync(string json, CancellationToken ct);           // the planner has questions: plan.blocked.json
    Task SaveReportAsync(string name, string content, CancellationToken ct);
    Task SaveLogAsync(string name, string content, CancellationToken ct); // setup output, agent start output
    Task KeepAttemptAsync(int attempt, CancellationToken ct);            // copy reports/ and logs/ to attempts/<n>/
    void AppendRunLog(string text);                                      // RunLog writes one line at a time
}
```
- **state.json has a version.** A run left by an older build can be read, or upgraded, on purpose. A file from a *newer* version stops the run: "runs/t1/state.json was written by a newer team (format 2): update team, or team clean T1 --reset". It's never misread.
- **Earlier attempts are kept.** Every `team run` of a run that already exists is a new attempt (`RunState.Attempt`). Before it writes anything, `Run` calls `KeepAttemptAsync`, which copies `reports/` and `logs/` to `attempts/<n>/`. Rounds start again at 1 in a new attempt, so without this, `s1-qa-r1.md` from the first attempt would be overwritten. `reports/` keeps flat names and always holds the newest copy: the self-test reads it. (The agent itself loses nothing: it keeps its conversation.)

#### 3.8.3 Agent runtime: `IAgentRuntime` → `HerdrRuntime`

**Why a port.** Where agents physically run is a technology choice: herdr tabs, tmux panes, headless `claude -p` processes, or a cloud sandbox. The turn protocol above it (§3.5) is the same for all of them.

**The adapter hides** everything herdr-specific (`HerdrRuntime`, `HerdrWorkspaces`, `HerdrCli`):
- **Workspaces and tabs.** One workspace per task, recreated if you closed it by hand. One labelled tab per agent.
- **Starting an agent.** The start arguments (`--` only when args are set), and startup screens such as "trust this folder?".
- **Reading herdr's status.** The status words (`idle`, `done`, `working`, `blocked`, `unknown`), and the fallback when herdr's status field can't be read.
- **Its own settings.** `HerdrOptions`: `NEEDS_YOU_MAX_MIN`, `START_TIMEOUT_MS` and `BLOCK_POLL_S`, read from the config by Composition (§3.2). The core's `Settings` has no herdr section.
- **Waiting.** 60-second wait slices. While an agent is blocked (a permission prompt, a startup screen), the adapter calls `watcher.NeedsYouAsync(agent, why)` and pauses the clock, for at most `NEEDS_YOU_MAX_MIN`. The watcher belongs to the core: the Agents module alerts you and writes the line to run.log. So the adapter decides *when* you're needed, the core decides *how* to tell you, and every alert reaches run.log. An adapter holding `IOperator` would have skipped the log. The default 0 means no limit, which suits you being at the screen. For an unattended `--all` run, set it: after the limit the turn ends as `StayedBlocked`, so only that subtask is blocked and the rest go on.
- **Never typing into a busy agent.** `SendAsync` first waits until the agent has settled. After Ctrl+C the agents keep running on purpose, so a resumed run can find one still in the middle of a turn. A second prompt would be queued behind its work.
- **Closing one agent.** `CloseAsync` closes an agent's tab (`herdr tab close`, with the tab id remembered from `tab create`) once its work is merged, so a task doesn't keep a dozen idle agent sessions until `team clean`. It's best effort: a failure is a log line, never an error.
- **Later:** recognise known messages ("usage limit reached", "please log in") for known agent kinds, and return `Unavailable(reason)` for a more precise message. Until then the workflow's silent-turn rule covers it (§5.5).
- **Agent names.** In herdr, agent names are unique per herdr *server*, not per workspace, and must match `[a-z][a-z0-9_-]{0,31}`. Every repository starts at T1, so two repositories would both ask for `dev-t1-s1`. Since an agent with that name already exists, the second run would reuse it: the other project's agent, working in the other repository. So the adapter puts a short repository id in front of every name: the core says `dev-t1-s1`, herdr sees `t3f2a-dev-t1-s1`.
  - The id is `t` plus 4 hex characters of a hash of the repository's path (it gets the path as `scope` when it's built). Two clones of the same repository get different ids.
  - Tab labels, alerts (`NEEDS YOU: qa-t1-s2`) and log lines keep the short name.
  - The longest name today is 30 characters (slugs are cut to 16). If a name would ever pass 32, the adapter shortens it and adds a hash.
  - **Why here and not in the core:** the server-wide namespace and the 32-character limit are facts about herdr. A runtime with names per project wouldn't need any of this, so the core keeps its short names (`Names` in §3.6).

```csharp
interface IAgentRuntime
{
    Task<AgentStart> EnsureStartedAsync(AgentSpec agent, IWaitWatcher watcher, CancellationToken ct);
                                     // name, kind, args, directory, group (= task), group directory (where its window opens)
    Task<TurnEnd> SendAsync(string agent, string message, TimeSpan timeout, IWaitWatcher watcher,
                            CancellationToken ct);                         // waits if busy; returns once it stopped
    Task<bool> CloseAsync(string group, string agent, CancellationToken ct); // its work is merged: free its memory (best effort)
    Task CloseGroupAsync(string group, CancellationToken ct);              // `team clean`
    Task<Health> CheckAsync(bool probe, CancellationToken ct);             // installed? (probe:) answering? + a warning (HERDR_ENV)
}
record AgentStart(StartResult Result, string? Output, string Detail);     // Started | NoWindow | Failed; Output → logs/<agent>.start
enum TurnEnd { Stopped, TimedOut, Gone, StayedBlocked }

interface IWaitWatcher                                                     // implemented by the core (Agents module)
{
    Task NeedsYouAsync(string agent, string why, CancellationToken ct);    // → IOperator.AlertAsync + run.log
    void Answered(string agent, TimeSpan waited);                          // → run.log: "qa-t1-s2 answered after 4 min"
    void StatusUnreadable(string agent, string reply);                     // → run.log once per run, and doctor's warning
}
```

#### 3.8.4 Source control: `ISourceControl` + `IWorktree` → `GitSourceControl`

**Why a port.** The workflow needs a few things:
- a separate workspace for each subtask
- to know whether the work is committed
- to merge it
- to push it

It doesn't need git flags or folder paths. The adapter owns `WORKTREE_ROOT`, branch creation, `merge --no-ff` and aborting a merge, `checkout`, `reset --hard` and `clean -fd`, and `.git/info/exclude`.

**Is the base current?** Tasks start from your local `main`. If you merged T1's PR on GitHub and didn't `git pull`, T2 would be planned and built on code without T1. `CheckBaseAsync` fetches the base branch from `REMOTE` and compares local `main` with `origin/main`. It **never pulls**: the fetch only updates `origin/main`, and pulling would change your own checkout, which may hold work in progress. The adapter answers with a typed `BaseCheck`; the start checks decide what to do with it (§5.3.1).

**Merges say what happened.** A conflict is recognised by git's state (a merge in progress with unmerged files), not by the exit code. Any other failure is `Failed` with git's message. One example is an uncommitted edit in the task worktree, where your herdr shell tab opens. The workflow then blocks the subtask with that message, instead of sending a developer to fix a conflict that doesn't exist. `EnsureWorktreeAsync` also aborts a merge left unfinished by a crash or Ctrl+C, so one interrupted merge can't make every later merge fail.

**Is the developer still on its branch?** `IsOnBranchAsync` is part of the developer's turn check. A developer that made its own branch inside the worktree and committed there would pass every other check. The merge of `team/t1-s1` would then succeed and change nothing.

**Putting a worktree back.** `RestoreAsync(head)` puts the worktree back on its own branch, at that commit, with nothing uncommitted. Resetting to the current commit wouldn't be enough. The Agents module calls it after every read-only turn with the commit it noted before the turn, so a commit made by QA or the reviewer is undone too (§3.5). After a test run it's called with the current commit, which throws away the tests' leftovers.

**Who commits.** Agents commit, and so does every `merge --no-ff` the orchestrator makes. Without a git identity the first merge would fail, after all the agents' work. So `CheckAsync` runs `git var GIT_AUTHOR_IDENT` and `git var GIT_COMMITTER_IDENT`. They fail exactly when a commit would ("Please tell me who you are"), they honour both `user.name`/`user.email` and the `GIT_AUTHOR_*`/`GIT_COMMITTER_*` variables, and they write nothing. A failure is a FAIL with the command that fixes it, in both `team doctor` and the tool check before every run.

**Cleaning by exact name.** `RemoveTaskAsync` removes the worktrees and branches for which `Names.BelongsToTask` is true (§3.6): `team/t1` and `team/t1-s<n>`, never "anything that starts with `team/t1-`".

To be honest: we don't expect to replace git. The port is still worth having. It keeps flags and paths out of the workflow, and workflow tests use a fake instead of building real repositories.

```csharp
interface ISourceControl
{
    string RepositoryRoot { get; }                                       // the main checkout
    Task<bool> HasIdentityAsync(CancellationToken ct);                   // git var GIT_AUTHOR_IDENT and GIT_COMMITTER_IDENT
    Task<bool> HasRemoteAsync(CancellationToken ct);
    Task<string?> CurrentBranchAsync(CancellationToken ct);              // null on a detached HEAD
    Task<BaseCheck> CheckBaseAsync(string baseBranch, CancellationToken ct);  // fetch, then compare with the remote
    Task<IWorktree> EnsureWorktreeAsync(string branch, string startPoint, CancellationToken ct);   // idempotent; SourceControlException
    Task<BranchPlaces> FindBranchAsync(string branch, CancellationToken ct);   // here, on the remote, both, or neither
    Task<PushResult> PushAsync(string branch, CancellationToken ct);
    Task<IReadOnlyList<string>> RemoveTaskAsync(string slug, bool keepIntegrationBranch, CancellationToken ct);  // removed worktrees
    Task<IReadOnlyList<string>> ExcludeFromGitAsync(IEnumerable<string> paths, CancellationToken ct); // returns any git tracks anyway
    Task<Health> CheckAsync(CancellationToken ct);                       // installed?
}
interface IWorktree
{
    string Path { get; }  string Name { get; }  string Branch { get; }  bool Created { get; }   // Name: the folder, t1-s2
    Task<string> HeadAsync(CancellationToken ct);
    Task<bool> IsOnBranchAsync(CancellationToken ct);                    // HEAD still on Branch? (the developer's check)
    Task<IReadOnlyList<string>> UncommittedAsync(CancellationToken ct);
    Task<int>  CommitsSinceAsync(string baseRef, CancellationToken ct);
    Task<IReadOnlyList<string>> ChangedSinceAsync(string baseRef, CancellationToken ct);  // files the new commits touch
    Task<bool> ContainsAsync(string reference, CancellationToken ct);
    Task<Restored> RestoreAsync(string head, CancellationToken ct);      // on Branch, at head, clean; says what it undid
    Task<MergeResult> MergeAsync(string branch, string message, CancellationToken ct);   // aborts itself on a conflict
    Task RemoveAsync(bool deleteBranch, CancellationToken ct);           // after a failed setup or start check, or a merge
}
BaseCheck   = UpToDate | Behind(int commits) | Ahead(int commits) | Diverged(int behind, int ahead)
            | NoRemote | FetchFailed(string why)
MergeResult = Merged | Conflict(IReadOnlyList<string> files) | Failed(string reason)
[Flags] enum BranchPlaces { None = 0, Local = 1, Remote = 2 }
record Restored(int CommitsUndone, int FilesDiscarded, bool LeftOtherBranch);
```

#### 3.8.5 Code host: `ICodeHost` → `GitHubCli`

**Why a port.** Opening a pull request is GitHub-specific. GitLab (`glab`) or Bitbucket work differently. The port is small and stays that way.

**Idempotent, like the other `Ensure` methods.** If GitHub already has an open PR for `team/t1`, the adapter returns it instead of failing with "already exists". That happens when gh created the PR and the run ended before it saved the URL.

```csharp
interface ICodeHost
{
    Task<Health> CheckAsync(bool probe, CancellationToken ct);                 // gh installed? (probe:) logged in?
    Task<PrResult> EnsurePullRequestAsync(PrDraft pr, CancellationToken ct);    // base, head, title, body, draft → url (new or open one)
}
```

#### 3.8.6 Shell: `IShell` → `BashShell`

**Why a port.** `TEST_CMD` and `SETUP_CMD` are your shell lines, and how they run depends on the operating system. The port returns *passed, failed or timed out, plus the output text*, so the workflow never deals with output files. The Agents module saves the output as `<job>-gate-r<n>.log` when it hands it to the developer. In tests, a fake shell is how you say "the tests fail once, then pass".

**Every command has a time limit.** Without one, a `TEST_CMD` that starts a watch mode, or a single hanging test, freezes the whole run with no message. A wrong `TEST_CMD` is the most likely mistake on a first run. The caller passes the limit (`TEST_TIMEOUT_MIN`, default 20, or `SETUP_TIMEOUT_MIN`, default 30), the same way `IAgentRuntime.SendAsync` takes one.

**The adapter hides:**
- running `bash -c` in the given directory
- `CI=true` in the environment: vitest, jest and most other test runners skip watch mode when it's set
- stdin closed, so a command that asks a question gets end-of-input instead of waiting forever
- on the time limit or Ctrl+C: kill the whole process tree, and end the output with "stopped after 20 min (TEST_TIMEOUT_MIN)"

*Limit:* a process that detaches itself (a docker container, a daemon) survives the kill. We accept that and document it.

```csharp
interface IShell { Task<ShellResult> RunAsync(string command, string directory, TimeSpan timeout, CancellationToken ct); }
record ShellResult(ShellEnd End, string Output, TimeSpan Took);
enum ShellEnd { Passed, Failed, TimedOut }
```
For the workflow, a timeout is a failed test run like any other: the round counts, and the output goes to the developer.

#### 3.8.7 Operator: `IOperator` → `ConsoleOperator` (in the Cli)

**Why a port.** You are an outside system too. The core needs three things from you: you see progress, you get alerted, and you approve the plan. The terminal implementation lives with the frontend because the frontend owns the screen.

```csharp
interface IOperator
{
    void Show(LogLine line);                                        // "[10:36:39] [t1/s1] QA PASS (round 1)", "!! NEEDS YOU: …"
    void Warn(string message);                                      // outside any task's log: "team: warning: …" on stderr
    Task AlertAsync(string message, CancellationToken ct);          // the bell and NOTIFY_CMD
    Task<bool> ConfirmPlanAsync(Plan plan, CancellationToken ct);    // no terminal → false (stop for review)
}
```

#### 3.8.8 Config: `ConfigSh` (in `Adapters/Config`)

This isn't a port, because only the composition root uses it. It keeps `config.sh` as plain bash and lets bash evaluate it. It returns **every variable the file sets**, not a fixed list. So a new adapter reads its own keys (`JIRA_URL`) without anyone touching the loader. `ToSettings` maps the keys the core uses to typed settings; each adapter maps its own (`HerdrOptions.From(config)`).

**Three layers, the last one wins:**
1. `config.sh`: the team's settings. It's committed with `.team/`, so everyone who clones the repository gets it.
2. `config.local.sh`: yours. It isn't committed (it goes into `.git/info/exclude`, like tasks.json), and it's optional. Personal settings belong here: `NOTIFY_CMD`, `NEEDS_YOU_MAX_MIN`.
3. The environment: `JIRA_TOKEN=… team run`, or a variable your shell or CI sets.

**Secrets never go in config.sh**, because it's committed. Today no adapter needs one: gh keeps its own login. A future adapter reads its token from `config.local.sh` or the environment. `ConfigSh` notes any key ending in `_TOKEN`, `_SECRET` or `_PASSWORD` that config.sh itself sets, and `team doctor` reports each one as a FAIL. No setting's value is ever written to a log.

---

## 4. Who may talk to whom

**Between projects:** the compiler enforces these.

```mermaid
flowchart BT
    core["AgentTeam.Core<br/>references nothing"]
    adapters["AgentTeam.Adapters"] --> core
    cli["AgentTeam.Cli<br/>(only Composition.cs touches Adapters)"] --> core
    cli --> adapters
    tests["AgentTeam.Tests"] --> core
    tests -.->|"adapter tests only"| adapters
    classDef core fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef adapter fill:#f1f3f4,stroke:#777,color:#111
    classDef fe fill:#fff4e5,stroke:#d9822b,color:#111
    class core core
    class adapters adapter
    class cli,tests fe
```

**Inside the core:** a test enforces these.

```mermaid
flowchart TD
    api["Api"] --> wf["Workflow"]
    wf --> ag["Agents"]
    api --> ports["Ports"]
    wf --> ports
    ag --> ports
    api --> dom["Domain"]
    wf --> dom
    ag --> dom
    ports --> dom
    classDef core fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef port fill:#f3e8fd,stroke:#8e44ad,color:#111
    class api,wf,ag,dom core
    class ports port
```

**Rules**
1. **Core references nothing.** It has no project references, uses no `System.Console`, and never starts a `Process`.
2. **Files: only the Agents module, only the handoff files.** The handoff files *are* the protocol, so `Core/Agents` uses `System.IO` for the files under a worktree's `.team/io/`, and for nothing else (it also checks which `GUIDELINES` files exist in the worktree, to point at them). The role files and GUIDELINES.md come in as text (`TeamTexts`), read by the composition root. Workflow and Api reach every other file through a port: state.json and plan.json through `IRunFolder`, tasks.json through `ITaskBoard`. If worktrees ever live somewhere else (a cloud runtime), this is where a port would go. We don't add it before then.
3. **Domain uses nothing**, not even Ports. It is pure data and rules, with no I/O at all.
4. **Arrows go one way inside the core:** Api → Workflow → Agents. Agents never call Workflow, and Workflow never calls Api.
5. **Adapters reference Core only and never each other.** They may share helpers in `Adapters/Shared/`. No adapter gets `IOperator`.
6. **Only `Composition.cs` names adapter classes.** Every other file in the Cli talks to `TeamApi`.

Rules 1–3 are checked by a small source-scan test that fails the build if they change.

---

## 5. Flows

Each flow shows which part does what. Colours, where used: **orange** = frontend or you, **blue** = core, **purple** = port, **grey** = adapter.

### 5.1 Startup: from `team …` to a command

```mermaid
sequenceDiagram
    autonumber
    actor U as You
    participant B as bin/team
    participant P as Program
    participant C as Composition
    participant Cfg as ConfigSh
    participant Api as TeamApi
    participant Cmd as RunCommand

    U->>B: team run T1 --yes
    B->>B: inside a worktree? switch to the main checkout's .team/bin/team
    B->>B: rebuild only if a source file changed (cache outside the repo)
    B->>P: dotnet team.dll run T1 --yes (TEAM_DIR set)
    P->>C: BuildAsync(teamDir)
    C->>Cfg: load config.sh, then config.local.sh, then the environment
    Cfg-->>C: every variable they set (BOARD=json, RUNTIME=herdr, TEST_CMD=...)
    C->>C: pick one adapter per port
    C->>Api: new TeamApi(settings, board, runs, runtime, git, host, shell, operator)
    C-->>P: TeamApi
    P->>Cmd: ExecuteAsync(T1, --yes)
    Cmd->>Api: RunAsync(RunRequest T1, approved)
    Api-->>Cmd: RunResult
    Cmd-->>U: prints the result and exits 0 or 1
```
- **Always the main checkout.** `.team` is committed, so every worktree has its own copy of the tool. That includes the task worktree, where your herdr shell tab opens. A copy on a branch is older than the real tool, and it would make `team run` create a second worktrees folder. So the launcher finds the main checkout (`git rev-parse --git-common-dir`) and runs that copy, before any C# starts. Outside a repository it just uses its own copy.
- `team help` returns before step 5, so it works outside a repository.
- Ctrl+C cancels the token that runs through every call, and the exit code is 130.

### 5.2 `team add` and `team board`: the shortest path through every layer

```mermaid
sequenceDiagram
    actor U as You
    participant Cli as Command (Cli)
    participant Api as TeamApi (Core)
    participant B as ITaskBoard<br/>= JsonFileBoard
    participant F as tasks.json

    Note over U,F: team add
    U->>Cli: team add "Rate limit the API" "why..."
    Cli->>Api: AddAsync(title, description)
    Api->>B: AddAsync(NewTask)
    B->>F: read, next id T2, priority = count + 1, write atomically
    B-->>Api: TaskItem T2
    Api-->>Cli: TaskView T2
    Cli-->>U: added T2 - edit tasks.json to add acceptance criteria

    Note over U,F: team board
    U->>Cli: team board
    Cli->>Api: BoardAsync()
    Api->>B: ListAsync()
    B->>F: read
    B-->>Api: tasks with their progress
    Api-->>Cli: TaskView list
    Cli-->>U: one line per task, one per subtask
```
- The core sees only `ITaskBoard`. "Next id is T2" is a rule of the **JSON board**. Jira would return `PROJ-124`.

### 5.3 `team run`: the whole run

```mermaid
sequenceDiagram
    autonumber
    participant Cli as RunCommand
    participant Api as TeamApi
    participant R as TaskRunner
    participant S as Run<br/>(state.json + board)
    participant St as StartChecks
    participant Pl as PlanningStage
    participant Ap as ApprovalStep
    participant Bu as BuildStage
    participant Rv as ReviewStage
    participant Pu as PublishStage

    Cli->>Api: RunAsync(T1, approved: false)
    Api->>Api: find T1, check tools and git identity, keep io/, runs/, tasks.json and config.local.sh out of git
    Api->>R: RunAsync(task, options)
    R->>S: lock the task, open the run: no state.json yet, so this is a new run
    R->>St: RunAsync(run, options)
    Note over St: base current? task worktree + SETUP_CMD, then the tests on main (5.3.1)
    St->>S: first save of RunState, Stage = Planning, board: planning
    St-->>R: Done
    R->>Pl: RunAsync(run)
    Pl->>S: Stage = AwaitingApproval, board: planned
    Pl-->>R: Done (plan with s1, s2, s3)
    R->>Ap: RunAsync(run, approved)
    Ap-->>R: Done (you said y)
    R->>Bu: RunAsync(run)
    Note over Bu: waves of Dev ⇄ QA, then merges (5.5 and 5.6)
    Bu-->>R: Done (all subtasks merged)
    R->>Rv: RunAsync(run)
    Note over Rv: tests on the merged branch, reviewer, fixes (5.7)
    Rv-->>R: Done (approved, PR text saved)
    R->>Pu: RunAsync(run)
    Pu->>S: Stage = Done, board: pr_open + url
    Pu-->>R: Done (PR url)
    R-->>Api: Outcome.Done
    Api-->>Cli: RunResult
```
Which ports each stage touches:

| Stage | Agents | Shell | Git | Code host | Operator | Saves |
|---|---|---|---|---|---|---|
| Start checks | | `SETUP_CMD`, `TEST_CMD` once on main | fetch, create the task worktree | | warnings | RunState, only once every check passed; board |
| Planning | planner turn | | (task worktree) | | alert if it has questions | plan.json, Stage, board |
| Approval | | | | | `ConfirmPlanAsync` | Stage, board |
| Build | dev and QA turns | `TEST_CMD`, `SETUP_CMD` | worktrees, merge | | alert on limits | subtask states, board |
| Review | reviewer, dev and QA turns | `TEST_CMD` | | | alert on limits | Stage, PR text, board |
| Publish | | | push | open PR | | Stage, PR url, board |

#### 5.3.1 Start checks: before any agent runs

A new run first makes sure the ground it builds on is sound. Each problem below would otherwise show up much later, and cost much more: a planner turn, then every subtask using all its QA rounds against tests that could never pass.

```mermaid
flowchart TD
    a(["StartChecks.RunAsync(run)<br/>only for a new run"]) --> pick["pick the base branch<br/>BASE_BRANCH, else the current branch"]
    pick -->|"detached HEAD"| stop
    pick --> base["git.CheckBaseAsync(main)<br/>fetch, compare with origin/main"]
    base -->|"Behind or Diverged"| stop
    base -->|"Ahead, NoRemote or FetchFailed:<br/>warn and go on"| free
    base -->|"UpToDate"| free
    free["git.FindBranchAsync(team/t1)"]
    free -->|"only on origin:<br/>left from an earlier run"| stop
    free --> wt
    wt["git.EnsureWorktreeAsync(team/t1 from main)<br/>a leftover one is made again first<br/>then SETUP_CMD (SETUP_TIMEOUT_MIN)"]
    wt -->|"setup failed or timed out"| undo
    wt --> want{"TEST_CMD set, and<br/>no --skip-baseline?"}
    want -->|"no"| ok
    want -->|"yes"| bl["TestGate on team/t1, before any change<br/>(TEST_TIMEOUT_MIN)"]
    bl -->|"passes"| ok(["Done: first save of RunState<br/>Stage = Planning, board: planning"])
    bl -->|"fails or times out"| undo["worktree.RemoveAsync()<br/>and team/t1 too if it has no commits of its own"]
    undo --> stop(["Blocked(reason)<br/>nothing saved: the board still shows todo"])

    classDef wf fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef port fill:#f3e8fd,stroke:#8e44ad,color:#111
    class a,pick,want,ok,stop wf
    class base,free,wt,bl,undo port
```
*Blue = Workflow decides. Purple = a call through a port.*

| Check | Result | What you see |
|---|---|---|
| Base branch | detached HEAD | stop: "the repository is on a detached HEAD; set BASE_BRANCH in .team/config.sh" |
| Base is current | `Behind` or `Diverged` | stop: "main is 3 commits behind origin/main: run git pull, then team run T1 again" |
| | `Ahead` | warning: "main has 2 commits that aren't on origin/main: they will be part of the PR" |
| | `NoRemote` or `FetchFailed` | warning: "could not fetch origin: using local main as it is". Offline work still runs. |
| Task branch | not here, but on origin | stop: "origin already has team/t1 from an earlier run. Close its PR if it has one, then: git push origin --delete team/t1". Otherwise the push would be rejected at the very end, after all the agents' work. |
| Setup | fails or times out | stop: "SETUP_CMD failed in team/t1, see runs/t1/logs/setup-t1.log" |
| Tests on main | fail or time out | stop: "TEST_CMD fails on main before any change: fix TEST_CMD or main, or run with --skip-baseline. See runs/t1/logs/baseline.log" |

- **Only for a new run.** A resumed run keeps the base and the branch it started from. Fetching or rebasing halfway through would change the ground under work that is already merged.
- **A stop leaves nothing behind.** No `RunState` is saved, and the board still shows `todo`. The task worktree is removed, and so is `team/t1` if it has no commits of its own, which is always true at this point because no agent has run. A branch that existed before the run is kept. So after you fix main or `TEST_CMD`, `team run T1` simply starts again from the current main.
- **An interrupted start is redone.** Ctrl+C or a crash *during* `SETUP_CMD` leaves a half-set-up worktree, and taking "the folder exists" as "set up" would skip setup next time. No state.json means the start checks never finished. So a task worktree found at the start of a new run is a leftover: it's removed and made again, and setup runs again. That's safe because no agent has worked in it.
- **`--skip-baseline`** is for a task whose whole point is to fix failing tests on main.
- **The cost** is one extra test run per task, before the planner. It makes the test runs in the Dev ⇄ QA loop meaningful: when they fail, the developer's change caused it.

### 5.4 One agent turn: the heart of the system

```mermaid
sequenceDiagram
    autonumber
    participant W as DevQaLoop<br/>(Workflow)
    participant A as FileHandoffAgents<br/>(Agents)
    participant F as .team/io/<br/>(files in the worktree)
    participant R as IAgentRuntime<br/>= HerdrRuntime
    participant G as the worktree<br/>(git)
    actor Ag as Agent in its herdr tab

    W->>A: DevelopAsync(job s1, round 1, no feedback)
    A->>F: write s1-dev-r1-task.md (role + assignment + your answer, if any + guidelines line)
    A->>G: note HEAD
    A->>R: EnsureStartedAsync(dev-t1-s1, claude, worktree t1-s1)
    A->>R: SendAsync(dev-t1-s1, "Read the file .team/io/s1-dev-r1-task.md and follow it exactly")
    R->>Ag: types the prompt into the tab
    Ag->>G: edits code, runs tests, git commit
    Ag->>F: writes s1-dev-r1.md, first line STATUS: DONE
    R-->>A: TurnEnd.Stopped
    A->>F: read the first line of the note
    A->>G: still on team/t1-s1? tree clean? new commits since team/t1? none under .team/?
    alt everything is there
        A->>A: copy the note to runs/t1/reports/
        A-->>W: DevTurn.Done
    else something is missing, e.g. uncommitted changes
        A->>R: SendAsync(nudge, "You stopped before ... was complete: the working tree has uncommitted changes")
        Note over A,R: check again. After NUDGES tries → DevTurn.Failed(why)
    end
```
- **QA, reviewer and planner** turns work the same way, with a different check: a `VERDICT:` line or a valid plan, *and* still on the branch at the noted HEAD. A commit is undone with `worktree.RestoreAsync(noted HEAD)` and nudged; uncommitted leftovers are always thrown away (§3.5).
- **`STATUS: NO_CHANGE`** with a reason passes the check without new commits, except in a merge fix (§3.5).
- The agent's chat output is never read. Only files and git count.

### 5.5 The Dev ⇄ QA loop

```mermaid
flowchart TD
    start(["DevQaLoop.RunAsync(job)"]) --> dev["run: s1 = dev<br/>agents.DevelopAsync(job, round, feedback)"]
    dev -->|"Blocked or Failed"| stop(["Outcome.Blocked(reason)"])
    dev -->|"Done or NoChange(reason)"| gate["TestGate: shell.RunAsync(TEST_CMD, TEST_TIMEOUT_MIN)"]
    gate --> clean1["worktree.RestoreAsync(HEAD)<br/>(test leftovers)"]
    clean1 --> pass1{"tests pass?"}
    pass1 -->|"failed or timed out"| fb1["feedback = TestsFailed(result)"]
    pass1 -->|"yes"| qa["run: s1 = qa<br/>agents.TestAsync(job, round)"]
    qa -->|"Failed"| stop
    qa -->|"Pass"| ok(["Outcome.Done"])
    qa -->|"Fail(report)"| fb2["feedback = QaFailed(report)"]
    fb1 --> left{"rounds left?<br/>(MAX_QA_ROUNDS)"}
    fb2 --> left
    left -->|"yes: next round"| dev
    left -->|"no"| alert["operator.AlertAsync(did not pass after N rounds)"]
    alert --> stop

    classDef wf fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef ag fill:#e6f4ea,stroke:#2e7d32,color:#111
    classDef port fill:#f3e8fd,stroke:#8e44ad,color:#111
    class start,fb1,fb2,left,pass1,ok,stop wf
    class dev,qa ag
    class gate,clean1,alert port
```
*Blue = Workflow decides. Green = Agents module runs a turn. Purple = a call through a port.*

The same loop runs three kinds of job:

| Job | Name | Worktree | Spec | Diff base | Agents |
|---|---|---|---|---|---|
| Subtask | `s1` | `team/t1-s1` | `Subtask(s1 from plan)` | `team/t1` | `dev-t1-s1`, `qa-t1-s1` |
| Merge fix | `s1m` | `team/t1-s1` | `MergeConflict(s1, team/t1)` | `team/t1` (must contain it) | `dev-t1-s1`, `qa-t1-s1` |
| Review fix | `fix0`, `fix1`… | `team/t1` | `IntegrationTestsFailed` / `ReviewFix(report)` | HEAD before the fix | `dev-t1-fix`, `qa-t1-fix` |

- **`NoChange(reason)`** is checked like `Done`: the tests run, then QA tests the job as usual, with the developer's reason in its assignment. A developer can't skip QA by saying nothing needed to change.
- **A test run that times out** counts as a failed round, and its output goes to the developer. The start checks already proved that `TEST_CMD` finishes on main (§5.3.1), so a hang here most likely comes from the change itself.
- **Test runs one at a time** (`SERIAL_TESTS=1`). `TestGate` holds a lock, so only one of the orchestrator's test runs happens at a time. That helps a test suite that uses fixed ports, one shared database or fixed container names. It covers only the orchestrator's own runs, though: developers and QA also run the tests during their turns, in parallel. For such a suite, set `MAX_PARALLEL=1`.
- **When agents can't work.** An agent that hits a usage limit or an expired login just stops, which looks like an unfinished turn. If a turn produced nothing at all after every nudge (no answer file, no commit, no change), the Agents module returns `Silent` instead of `Failed`. `Run` counts silent turns across all agents, and any turn that produces something resets the count. When two different agents in a row are silent, the run ends as `Failed("agents aren't producing anything: usage limit or login? Check an agent's tab, then run team run T1 again")`:
  - the rest of the wave is cancelled
  - the silent subtasks keep their state, instead of being blocked one after another
  - `--all` stops, because the next task would hit the same wall
  - running again simply continues

### 5.6 Build: waves, merges and conflicts

```mermaid
flowchart TD
    a(["BuildStage.RunAsync(run)"]) --> next["Waves.Next(subtasks, MAX_PARALLEL)<br/>pure function in Domain"]
    next --> left{"what is left?"}
    left -->|"nothing: all merged"| done(["Outcome.Done"])
    left -->|"work left, none ready"| blocked(["alert, then Outcome.Blocked"])
    left -->|"ready: s1 s2"| prep["each: git.EnsureWorktreeAsync(team/t1-s1 from team/t1)<br/>SETUP_CMD unless RunState says s1 is set up"]
    prep --> par
    subgraph par["in parallel, one worktree and one agent pair each"]
        l1["DevQaLoop(s1)"]
        l2["DevQaLoop(s2)"]
    end
    par --> merge["one at a time, in plan order:<br/>integration.MergeAsync(team/t1-s1)"]
    merge -->|"Merged"| save["run: s1 = merged<br/>state.json + board"]
    merge -->|"Failed: not a conflict"| sb
    merge -->|"Conflict (merge aborted)"| fix["DevQaLoop(s1m)<br/>spec = MergeConflict, must contain team/t1"]
    fix -->|"passes"| again["MergeAsync again"]
    again -->|"merged"| save
    again -->|"still fails"| sb["run: s1 = blocked"]
    fix -->|"fails"| sb
    par -->|"a loop failed or threw"| sb
    save --> rel["agents.ReleaseAsync(s1): close dev-t1-s1, qa-t1-s1<br/>worktree.RemoveAsync(deleteBranch: false)"]
    rel --> loop(["↺ back to Waves.Next for the next wave"])
    sb --> loop

    classDef wf fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef dom fill:#fffde7,stroke:#b59f00,color:#111
    classDef port fill:#f3e8fd,stroke:#8e44ad,color:#111
    class a,left,done,blocked,save,sb,l1,l2,fix,loop wf
    class next dom
    class prep,merge,again,rel port
```
- A failed subtask doesn't stop its siblings. Anything that depends on it never becomes ready, so the stage ends with "work left, none ready" and calls you. Step 3 of the self-test checks it ("healthy sibling subtask still merged").
- If `SETUP_CMD` fails or times out, that subtask is blocked and its worktree is removed (`RemoveAsync(deleteBranch: false)`), so the next run sets it up again.
- **Setup counts only once it's recorded.** When `SETUP_CMD` passes, the subtask's entry in `RunState` gets `SetUp = true`. A worktree that exists without it was interrupted during setup (Ctrl+C, a crash): it's removed and made again before setup runs. "The folder exists" is never taken to mean "set up".
- **Parallel loops change `RunState` one at a time**, through `run.UpdateAsync` (§3.4). Two subtasks that finish at the same moment can't corrupt state.json or crash the run.
- **A merge that fails for another reason than a conflict**, such as an uncommitted edit in the task worktree, blocks s1 with git's own message. No developer is sent to fix a conflict that doesn't exist (§3.8.4).
- **An unexpected error inside one subtask's loop**, such as a disk error, blocks only that subtask: `Blocked("unexpected error, see run.log")`, with the stack trace in run.log. Its siblings still finish and merge. Ctrl+C is never caught this way. Waiting for the whole wave together would lose every result in the wave to one exception.
- **Once s1 is merged**, its two agents are closed and its worktree is removed. Its branch stays until `team clean`, and its reports are already in `runs/t1/reports/`. Without this, a task with 5 subtasks would keep about 14 agent sessions and 6 worktrees, each with its own `node_modules`. Merge fixes run *before* the merge, so they still have everything they need.

### 5.7 Review and publish

```mermaid
sequenceDiagram
    autonumber
    participant Rv as ReviewStage
    participant T as TestGate (IShell)
    participant Ag as IAgentTeam
    participant L as DevQaLoop
    participant S as Run (state + board)
    participant Pu as PublishStage
    participant G as ISourceControl (git)
    participant H as ICodeHost (gh)

    Rv->>T: TEST_CMD on team/t1 (all subtasks merged)
    opt tests fail
        Rv->>L: fix job fix0, spec IntegrationTestsFailed(output)
    end
    loop review round 1 .. MAX_REVIEW_ROUNDS
        Rv->>Ag: ReviewAsync(round)
        alt Approve(title, body)
            Ag-->>Rv: Approve
            Rv->>S: save PR text, Stage = Publishing, board: approved
        else Changes(report), rounds left
            Ag-->>Rv: Changes
            Rv->>L: fix job fixN, spec ReviewFix(report)
        else Changes(report), last round
            Ag-->>Rv: Changes
            Rv->>S: blocked, no fix: alert with the reviewer's report
        end
    end

    alt OPEN_PR=0, no remote, or gh missing
        Pu-->>S: skipped with a message (stays Publishing, board: approved, exit 0)
    else
        Pu->>G: PushAsync(team/t1)
        Pu->>H: EnsurePullRequestAsync(base, team/t1, title, body, draft)
        H-->>Pu: https://github.com/.../pull/7 (new, or the one already open)
        Pu->>S: Stage = Done, board: pr_open + url
    end
```
- **The last round's CHANGES isn't fixed in that run.** A fix started after the last review would never be reviewed: a developer-and-QA cycle that nobody checks, with its commit left on the branch. So the last round ends the run as Blocked with the report, and you decide. A rerun starts the review again at round 1 (§5.9). `MAX_REVIEW_ROUNDS` counts reviews, so there is one fix fewer than reviews.
- **A fix answered `NO_CHANGE`:** the next review round's assignment includes the developer's reason, so the reviewer can accept it or insist.
- If push or PR creation fails, the outcome is **Failed**, not Blocked. The stage stays at `Publishing` and the board keeps showing `approved`. `team run T1` then retries only those two steps. The retry is safe even if GitHub did create the PR the first time: an open PR for `team/t1` is reused (§3.8.5).

### 5.8 When the system needs you

```mermaid
sequenceDiagram
    actor U as You
    participant Op as ConsoleOperator<br/>(IOperator, in the Cli)
    participant Ap as ApprovalStep
    participant A as FileHandoffAgents
    participant HR as HerdrRuntime<br/>(IAgentRuntime)
    participant H as herdr
    participant Tab as Agent tab

    Note over U,Tab: A. Approving the plan
    Ap->>Op: ConfirmPlanAsync(plan)
    alt there is a terminal
        Op->>U: prints the plan, then "Start the developers on this plan? [y/N]"
        U-->>Op: y
        Op-->>Ap: true, so the run continues
    else no terminal (script, CI)
        Op-->>Ap: false, so the run is Paused and the board shows planned
    end

    Note over U,Tab: B. An agent stops at a permission prompt
    A->>HR: SendAsync(dev-t1-s1, ..., watcher)
    HR->>H: agent wait dev-t1-s1 (idle, done, blocked)
    H-->>HR: blocked
    HR->>A: watcher.NeedsYouAsync(dev-t1-s1, permission prompt)
    A->>Op: AlertAsync, and the same line in run.log
    Op->>U: !! NEEDS YOU, terminal bell, NOTIFY_CMD
    U->>Tab: answers the prompt in that tab
    HR->>H: keeps waiting (blocked time does not count)
    H-->>HR: idle
    HR->>A: watcher.Answered(dev-t1-s1, 4 min)
    HR-->>A: TurnEnd.Stopped
```
- Both cases reach you through **the same port**. A web frontend would show a button and send a browser notification, and the core wouldn't change.
- The herdr adapter decides *when* you're needed, but the core does the alerting, so every alert is in run.log (§3.8.3).
- **Your edits to the plan are checked.** After you answer `y`, and whenever a run continues from `AwaitingApproval`, the plan is read again through `IRunFolder` and checked with the same `PlanValidator` as the planner's. A broken edit (bad JSON, an unknown dependency, a cycle) ends the run as Blocked with the validator's message. Your file is left as it is, and the planner isn't called, so your work isn't overwritten. Fix it and run again.

**C. Answering a question.** The planner can stop with questions, and a developer with `STATUS: BLOCKED`. Answering in the agent's tab doesn't work reliably. The next run hands the agent a fresh assignment that doesn't mention your answer, and the planner (after approval) or a merged subtask's agents may already be closed, along with their conversation. So the answer goes through the orchestrator:

```mermaid
sequenceDiagram
    actor U as You
    participant Cli as AnswerCommand
    participant Api as TeamApi
    participant S as Run (state.json)
    participant A as FileHandoffAgents

    Note over U,A: the run ended Blocked: plan-t1 has questions (runs/t1/plan.blocked.json).<br/>Answer with team answer T1, then team run T1
    U->>Cli: team answer T1 "Use Redis. Keep the old endpoint."
    Cli->>Api: AnswerAsync(T1, job: none, text)
    Api->>S: lock the task, save the answer for the open question (the planner)
    Api-->>Cli: AnswerResult: the planner gets it on the next run
    U->>Cli: team run T1
    Note over S,A: the planner's next assignment includes<br/>"Your questions were answered: Use Redis. Keep the old endpoint."
```
- **Who gets it.** The planner, while planning is blocked. Otherwise the one blocked job. With several blocked jobs you name one: `team answer T1 s2 "…"`. With no open question the command refuses and says so.
- **It's recorded.** The answer is saved in `RunState`, written to run.log and copied to `reports/`. It reaches the agent even if its session was closed, because it's in the assignment, not in a chat.
- Every blocked message that asks you something ends with the exact `team answer` line.
- **How long it waits for you.** With `NEEDS_YOU_MAX_MIN` set, an unanswered prompt ends the turn after that many minutes (`TurnEnd.StayedBlocked`), and only that subtask is blocked. The default 0 waits as long as it takes. If you answer later, the next run finds that agent busy or done, and waits for it before sending anything (§3.8.3).

### 5.9 Resume: where a run continues

`RunState.Stage` is the single answer to "where does a resumed run continue?". No marker files, and no guessing from which files exist (§9.4).

```mermaid
stateDiagram-v2
    direction LR
    [*] --> Planning : team run, start checks pass
    Planning --> AwaitingApproval : valid plan
    AwaitingApproval --> Building : you approve
    Building --> Reviewing : every subtask merged
    Reviewing --> Publishing : reviewer approves
    Publishing --> Done : PR opened
    Done --> [*]
```

**Blocked is a flag, not a stage.** The run stays at the stage where it stopped, and the board shows `blocked`. Running `team run T1 --yes` clears the flag and continues from that stage.

| `RunState.Stage` | The board shows | `team run T1 --yes` will… |
|---|---|---|
| *(no state.json yet)* | `todo` | run the start checks (§5.3.1), then plan |
| Planning | `todo` → `planning` | reuse a valid plan.json, or ask the planner |
| AwaitingApproval | `planned` | read plan.json again (your edits count), check it, and start building; a broken edit stops the run (§5.8) |
| Building | `in_progress` | keep merged subtasks and retry the rest |
| Reviewing | `review` | rerun tests on the merged branch, then review from round 1 |
| Publishing | `approved` | push and open the PR only |
| Done | `pr_open` | print "already has a PR" and exit 0 |
| *(any)* + blocked flag | `blocked` | clear the flag and continue at that stage |

**Resuming safely**
- **One process per task.** The run holds the task's lock from start to end (§3.8.2), so two panes can't resume the same task at once.
- **Busy agents.** Ctrl+C leaves agents running. A resumed run never types into an agent that's still working: `SendAsync` waits until it settles (§3.8.3).
- **QA leftovers.** If a subtask was in its QA step when the run stopped, its worktree may hold files that QA changed. They are discarded before the next dev turn, so they can't end up in the developer's commit. A developer's own unfinished work is never discarded. A *commit* QA made just before a crash stays, because the noted HEAD was lost with the process; it's merged with the subtask, and the reviewer, who reads the whole branch, sees it.
- **A new attempt.** Each `team run` of an existing run adds one to `RunState.Attempt` and first copies `reports/` and `logs/` to `attempts/<n>/` (§3.8.2), so nothing from the earlier attempt is overwritten.
- **A newer state.json** (a format version this build doesn't know) stops the run instead of being misread (§3.8.2).
- **The board disagrees with `RunState`.** `RunState` decides; the board is a copy. Say someone sets T1 back to `todo` by hand, or in Jira, while its run is done.
  - Picking the next task skips T1 and says why, and `--all` never runs one task twice (§3.3). So `--all` can't loop on it forever.
  - An explicit `team run T1` follows `RunState`, writes the board copy again, and says so: "T1 showed todo on the board; set back to pr_open. To start over: team clean T1 --reset".

### 5.10 Where data is written during a run

Each fact has one owner. The board only ever receives a *copy* of the progress.

```mermaid
flowchart LR
    wf["Workflow stages"] -->|"run.UpdateAsync()<br/>one change at a time"| rs["RunState<br/>source of truth"]
    rs -->|"IRunStore"| sj[("runs/t1/state.json")]
    rs -->|"copy: ToProgress()<br/>ITaskBoard.SaveProgressAsync"| tj[("tasks.json<br/>status, branch, PR, subtasks")]
    ag["Agents module"] -->|"assignments in<br/>notes and reports out"| io[(".team/io/<br/>in each worktree")]
    ag -->|"copy of every note and report"| rep[("runs/t1/reports/")]
    wf --> log["RunLog"]
    ag --> log
    log -->|"IRunFolder"| rl[("runs/t1/run.log")]
    log -->|"IOperator.Show"| screen["your terminal"]

    classDef core fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef world fill:#ffffff,stroke:#999,color:#111,stroke-dasharray: 4 3
    classDef fe fill:#fff4e5,stroke:#d9822b,color:#111
    class wf,rs,ag,log core
    class sj,tj,io,rep,rl world
    class screen fe
```

| Fact | Owner (the only place it's stored) |
|---|---|
| Which tasks exist: text, acceptance, priority | `ITaskBoard` (tasks.json: local, not committed) |
| Status, branch, PR and subtasks *as shown to people* | `ITaskBoard`, as a copy of `RunState` |
| Where a run stands: stage, approval, base branch, subtask states (and whether each is set up), blocked reason, your answers, PR text, attempt | `RunState` (`runs/<t>/state.json`, with a format version) |
| The plan | `runs/<t>/plan.json`, which you may edit at the approval stop; it's checked again before it's used |
| Agent notes and reports | `runs/<t>/reports/` (newest), earlier attempts in `runs/<t>/attempts/<n>/` |
| herdr workspace ids | the herdr adapter's own files (`runs/<t>/panes/`) |
| Settings | `config.sh` (the team's, committed), then `config.local.sh` (yours, not committed: secrets and personal settings), then the environment |

**A failed board write doesn't stop the run.** It's retried a few times, then becomes a warning. Every save writes the whole progress, so the next save repairs a missed one. That matters when the board is remote and times out. A failed write of `state.json` does stop the run, because that file is the truth, not a copy.

### 5.11 `team clean`

```mermaid
sequenceDiagram
    actor U as You
    participant Cli as CleanCommand
    participant Api as TeamApi
    participant R as IAgentRuntime (herdr)
    participant G as ISourceControl (git)
    participant S as IRunStore
    participant B as ITaskBoard

    U->>Cli: team clean T1 (optionally --reset)
    Cli->>Api: CleanAsync(T1, reset)
    Api->>S: OpenAsync(t1) takes the task's lock, or stops: "T1 is running"
    Api->>R: CloseGroupAsync(t1), closes the task's workspace
    Api->>G: RemoveTaskAsync(t1, keepIntegrationBranch = not reset)
    Note right of G: worktrees removed and pruned<br/>team/t1-s‹n› branches deleted (exact names)
    opt --reset
        Api->>G: FindBranchAsync(team/t1)
        Note right of G: still on origin? warn, with<br/>git push origin --delete team/t1
        Api->>S: DeleteAsync(t1)
        Api->>B: SaveProgressAsync(T1, todo, no subtasks, no branch, no PR)
    end
    Api-->>Cli: CleanResult (what was removed)
    Cli-->>U: prints it
```
- **Exact names only.** Deleting every branch matching `team/<slug>-*` with `branch -D`, and force-removing every worktree folder matching `<slug>-*`, would let `team clean api` also delete task `api-v2`'s integration branch `team/api-v2`, with all its merged work. So only `team/<slug>` and `team/<slug>-s<n>`, and the folders with the same names, belong to a task (`Names.BelongsToTask`, §3.6).

### 5.12 `team doctor`

```mermaid
sequenceDiagram
    participant Api as TeamApi.DoctorAsync
    participant G as ISourceControl
    participant H as ICodeHost
    participant R as IAgentRuntime
    participant A as IAgentTeam

    Api->>G: CheckAsync - git installed? remote set? user.name and user.email?
    Api->>G: CheckBaseAsync - is main behind origin/main?
    Api->>H: CheckAsync - gh installed? logged in?
    Api->>R: CheckAsync - herdr installed? answering?
    loop each distinct (kind, args) among the four roles
        Api->>A: ProbeAsync(role setup)
        A->>R: EnsureStarted, then SendAsync(create .team/io/doctor-1.txt containing OK)
        A-->>Api: ok, or why not
    end
    Api->>Api: add a warning if TEST_CMD is empty
    Api->>Api: FAIL if config.sh sets a key ending in _TOKEN, _SECRET or _PASSWORD
    Api->>G: ExcludeFromGitAsync(io/, runs/, tasks.json, config.local.sh)
    G-->>Api: tracked anyway? warn: git rm --cached .team/tasks.json
    Api-->>Api: DoctorReport (ok / warn / FAIL lines)
```
- The probe goes through the **real** turn protocol and the real runtime. That's what makes doctor a meaningful check.
- Doctor doesn't run `TEST_CMD`. The start checks of every new run do, on the main you are actually building on (§5.3.1).

### 5.13 Swapping the DB: tasks.json → Jira

```mermaid
flowchart TB
    subgraph TODAY["Today: BOARD=json"]
        direction LR
        c1["Composition"] -->|"creates"| j1["JsonFileBoard"]
        core1["Core"] -->|"ITaskBoard"| j1
        j1 --> f1[("tasks.json")]
    end
    subgraph LATER["Later: BOARD=jira"]
        direction LR
        c2["Composition<br/>+1 line"] -->|"creates"| j2["JiraBoard<br/>new folder"]
        core2["Core<br/>unchanged"] -->|"ITaskBoard"| j2
        j2 -->|"REST API"| f2[("Jira project")]
    end
    TODAY ~~~ LATER
    classDef core fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef adapter fill:#f1f3f4,stroke:#777,color:#111
    classDef fe fill:#fff4e5,stroke:#d9822b,color:#111
    class core1,core2 core
    class j1,j2 adapter
    class c1,c2 fe
```

What `JiraBoard` would have to do. This is the whole job:

| `ITaskBoard` method | Jira |
|---|---|
| `ListAsync` | JQL search in `JIRA_PROJECT` |
| `FindAsync("PROJ-12")` | GET the issue; map summary, description and the acceptance field |
| `AddAsync` | create an issue; Jira's key (`PROJ-13`) becomes the task id |
| `SaveProgressAsync` | transition the issue only when its status changes, by a status map; set the PR link; keep the subtasks in **one** comment that it edits, not a new comment per save |

**Files touched:** `Adapters/Board.Jira/` (new), one `case` in `Composition.cs`, three lines in `config.sh`, and `JIRA_TOKEN` in your `config.local.sh` or the environment, never in config.sh (§3.8.8). **Not touched:** Core, the commands, the other adapters, *as long as one person runs the team on that board*.

**What the Jira adapter must handle.** These aren't needed for tasks.json, so they're work for that adapter, not built yet:
- **Comments.** `SaveProgressAsync` runs after every change that matters, which is dozens of times per task. A new comment each time would bury the issue.
- **Transitions.** Jira workflows only allow some moves (often not Done → In Progress), and each move has an id. The adapter moves only when the status changes, and a move Jira refuses is a failed board write: a warning, and the run goes on (§5.10).
- **Claiming a task.** With a shared board, two people can start the same issue. Our task lock is a file on one machine (§3.8.2), so it can't stop that. The fix is `ITaskBoard.TryClaimAsync(taskId)`: Jira assigns the issue, or refuses if someone else has it. This is the one **core** change a shared board needs, so it's added with the first shared adapter, not now.
- **Behaving like the fake.** The workflow tests use `InMemoryBoard`. A contract test (§5.14) proves that `JiraBoard` behaves the same way.

### 5.14 Testing: the same core with fakes

The core only sees ports, so tests can plug in fakes.

```mermaid
flowchart TB
    subgraph PROD["In production"]
        direction TB
        core1["Core"] --- b1["JsonFileBoard"]
        core1 --- r1["FileHandoffAgents + HerdrRuntime"]
        core1 --- g1["GitSourceControl"]
        core1 --- s1["BashShell"]
    end
    subgraph TEST["In a workflow test"]
        direction TB
        core2["the same Core"] --- b2["InMemoryBoard"]
        core2 --- r2["ScriptedAgents<br/>QA fails once, then passes"]
        core2 --- g2["FakeSourceControl<br/>s2 conflicts on merge"]
        core2 --- s2["FakeShell<br/>tests fail in round 1"]
    end
    PROD ~~~ TEST
    classDef core fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef adapter fill:#f1f3f4,stroke:#777,color:#111
    classDef fake fill:#e6f4ea,stroke:#2e7d32,color:#111
    class core1,core2 core
    class b1,r1,g1,s1 adapter
    class b2,r2,g2,s2 fake
```

| Level | What | Fakes | Speed |
|---|---|---|---|
| Domain | plan rules, waves, stage → board status, names | none needed | microseconds |
| Workflow | loops, limits, resume, merge conflicts, alerts | `IAgentTeam`, `ISourceControl`, `IShell`, `ITaskBoard`, `IRunStore`, `IOperator` | milliseconds |
| Agents | assignment files, checks, nudges, first-line parsing | `IAgentRuntime` (scripted), temp worktree | ~100 ms |
| Adapters | the real JSON file, real git in a temp repo, herdr and gh via fake-bin | none (real tools) | seconds |
| Contracts | each fake behaves like its real adapter | the fake *and* the real adapter, same tests | seconds |
| End to end | `tests/selftest/selftest.sh`, 64 checks | fake herdr + fake gh | ~1 minute |

**Contract tests keep the fakes honest.** A workflow test is only as good as its fakes. If `FakeSourceControl` merges in a way real git doesn't, the workflow tests pass and the real run fails. So each port has one abstract test class, and it runs twice: once against the fake, once against the real adapter. The ports: `ITaskBoard` (`InMemoryBoard`, `JsonFileBoard`), `IRunStore`, `ISourceControl` (the fake, git in a temp repo), and `IShell` (`FakeShell`, `BashShell`). A new adapter, such as `JiraBoard`, gets the same tests for free.

---

## 6. Code layout

```
agent-team-csharp/                    this folder = exactly what a user copies into a repo as .team/
├── .gitignore                        anchored to .team/: local files, build output, editor files; keeps bin/team
├── bin/team                          launcher: builds AgentTeam.Cli when a source file changes;
│                                     always runs the main checkout's copy (§5.1)
├── config.sh                         the team's settings, committed: project, roles, limits, gates,
│                                     BOARD=json, RUNTIME=herdr, CODE_HOST=github, and a herdr section
│                                     (NEEDS_YOU_MAX_MIN=0, START_TIMEOUT_MS, BLOCK_POLL_S). No secrets.
├── config.local.sh                   optional, yours, not committed: secrets and personal settings (§3.8.8)
├── tasks.json                        your local board (SPEC §6.2); not committed, made by `team add`
├── roles/                            planner.md · dev.md · qa.md · reviewer.md (§3.5)
├── AGENTS.md                         how to work on the tool: where things are, build and test, rules
├── docs/                             GUIDELINES.md (the rules template) · README.md (for users) ·
│                                     HOW-TO-USE.md (the one-page command guide) · SPEC.md ·
│                                     ARCHITECTURE.md · flow/*.md (the user-facing diagrams)
├── src/
│   ├── AgentTeam.Core/               references nothing
│   │   ├── Api/        TeamApi.cs · Requests.cs (RunRequest, RunResult, AnswerResult, CleanResult, DoctorReport) · Cleaner.cs · Doctor.cs
│   │   ├── Domain/     TaskItem.cs · Plan.cs · PlanValidator.cs · RunState.cs · Waves.cs · Names.cs · Outcome.cs
│   │   │               FirstLine.cs (the first-line protocol, pure)
│   │   ├── Agents/     IAgentTeam.cs (+ IAgentLog) · Jobs.cs (Spec, Feedback, turns) · FileHandoffAgents.cs · TurnChecks.cs
│   │   │               Handoff.cs (io file names, spec wording)
│   │   ├── Workflow/   TaskRunner.cs · Run.cs (+ RunOptions, JobResult) · StartChecks.cs · PlanningStage.cs · ApprovalStep.cs
│   │   │               BuildStage.cs · DevQaLoop.cs · ReviewStage.cs · PublishStage.cs · TestGate.cs (+ WorktreeSetup) · RunLog.cs
│   │   ├── Ports/      ITaskBoard.cs · IRunStore.cs · IAgentRuntime.cs (+ IWaitWatcher, Health) · ISourceControl.cs
│   │   │               ICodeHost.cs · IShell.cs · IOperator.cs
│   │   ├── Settings.cs typed settings the core uses: Project, Roles, Limits, Gates (no adapter's keys); TeamTexts
│   │   └── TeamException.cs
│   ├── AgentTeam.Adapters/           references Core only; adapters never use each other
│   │   ├── Shared/                ProcessRunner.cs (internal helper for the CLI-based adapters)
│   │   ├── Board.JsonFile/        JsonFileBoard.cs
│   │   ├── RunStore.Files/        FileRunStore.cs
│   │   ├── Runtime.Herdr/         HerdrRuntime.cs · HerdrOptions.cs · HerdrWorkspaces.cs · HerdrCli.cs
│   │   ├── SourceControl.Git/     GitSourceControl.cs · GitWorktree.cs · Git.cs
│   │   ├── CodeHost.GitHub/       GitHubCli.cs
│   │   ├── Shell/                 BashShell.cs
│   │   └── Config/                ConfigSh.cs
│   └── AgentTeam.Cli/                references Core + Adapters
│       ├── Program.cs             args → command → exit code; Ctrl+C
│       ├── Composition.cs         the ONLY file that names adapter classes
│       ├── Commands/              Commands.cs: Board · Add · Run · Answer · Clean · Doctor, and the help text
│       └── ConsoleOperator.cs     IOperator for a terminal
└── tests/
    ├── AgentTeam.Tests/              Domain/ · Workflow/ · Agents/ · Adapters/ · Contracts/ · Architecture/ · Fakes/
    └── selftest/                     selftest.sh + fake-bin/{herdr,gh}: the whole pipeline, end to end
```

---

## 7. Errors and outcomes

**Four outcomes.** Every stage returns one of these instead of a `bool`. Each carries its reason, so the last line of a run can say *why* it stopped.

| Outcome | Meaning | Board | Exit code |
|---|---|---|---|
| `Done` | finished, or publishing skipped with a reason | `pr_open` / `approved` | 0 |
| `Paused(reason)` | stopped on purpose to wait for you (plan review) | `planned` | 0 |
| `Blocked(reason)` | can't continue until you fix or clarify something | `blocked` | 1 |
| `Failed(reason)` | an outside step failed; running again retries it (push, PR, agents that can't work) | unchanged | 1 |

One exception: a stop in the start checks is `Blocked`, but the board stays `todo`, because nothing about the task has started yet (§5.3.1).

**Exceptions** are only for things that aren't workflow results:
- `TeamException` is an expected failure: bad input, a missing tool, an unreadable file. It prints `ERROR: …` and exits 1.
- `OperationCanceledException` means Ctrl+C. It exits 130, and the agents keep running.
- `TaskBusy` means another process is running that task (§3.8.2). `--all` skips the task; anything else prints the message and exits 1.
- Anything else is a bug. Inside one subtask's loop it blocks only that subtask, with the stack trace in run.log (§5.6). Anywhere else it ends the run with a stack trace.

**Adapters never log.** They return what went wrong (for example `PushResult.Detail` holds git's stderr), and the core writes it to run.log. So no adapter depends on the log. That includes the herdr adapter's "needs you" moments: it reports them through the core's `IWaitWatcher` (§3.8.3).

**Errors defined out of existence:**
- `EnsureWorktree`, `EnsureStarted`, `CloseGroup` and `Delete` are idempotent. Calling one twice is fine.
- A merge aborts itself on a conflict, so the integration branch is never left half-merged. A merge left unfinished by a crash is aborted when the worktree is opened.
- Two processes can't run one task. The lock is an OS file lock, which goes away with its process, so there's never a stale lock to delete.
- Opening a PR that's already open returns that PR (§3.8.5).
- A failed board write is repaired by the next save (§5.10).
- A missing answer file means "not written yet". It's a nudge, not an error.
- Watch mode, the most common way a `TEST_CMD` hangs, doesn't start: commands run with `CI=true` and no stdin. Anything else that hangs is stopped at its time limit (§3.8.6).
- Agent names can't collide between repositories: the herdr adapter adds a repository id (§3.8.3).
- A failed setup or start check leaves nothing half-done behind, so running again just works (§5.3.1). An *interrupted* setup is redone too, because setup counts only once `RunState` records it (§5.6).
- A read-only role can't change the branch: anything it commits is undone, and it's nudged (§3.5).
- A plan with a dependency cycle never reaches the build: the planner is nudged, or your edit is refused (§3.6, §5.8).
- Parallel loops can't corrupt `RunState`: every change goes through `run.UpdateAsync`, one at a time (§3.4).
- `team clean` can't touch another task: it matches exact names (§5.11).
- A state.json from a newer version is refused, never misread (§3.8.2).

---

## 8. Design decisions

These shape the code inside the parts. All were decided on 2026-12-02. [SPEC.md §19](SPEC.md#19-decisions-already-taken) lists them, and every other decision, with its reason. The rejected alternatives are named here so they aren't reopened without a new reason.

1. **Typed `Spec` and `Feedback`** (§3.5). **Decided:** yes. The workflow says *what* (a merge conflict on s1), and the Agents module owns the wording and file names. *Rejected:* the workflow writes the spec markdown itself. That's less code, but it leaks the protocol again.
2. **One method per turn in `IAgentTeam`, or one generic `RunTurnAsync<T>(TurnSpec<T>)`?** **Decided:** one method per turn. It's obvious and type-safe, and there are only four.
3. **When `RunState` is saved.** **Decided:** after every change that matters (a subtask's status, the stage, the PR text), through `run.UpdateAsync()`, which also makes parallel changes take turns (§3.4). Resume is then exact. *Rejected:* saving only between stages, which means fewer writes but redoing more after a crash.
4. **The size of `TeamApi`.** **Decided:** one class with six methods. Run, Clean and Doctor hand off to `TaskRunner`, `Cleaner` and `Doctor` inside the core. *Rejected:* one class per use case.
5. **`ProcessRunner` sharing.** **Decided:** `Adapters/Shared/`, internal, used by the git, gh, herdr and bash adapters. That's the one exception to "adapters never touch each other", and it's a helper, not an adapter.
6. **Who raises the NEEDS YOU alert?** **Decided:** the adapter decides *when*, and the core alerts. `SendAsync` gets an `IWaitWatcher` from the Agents module and calls `NeedsYouAsync`; the Agents module alerts through `IOperator` and writes run.log (§3.8.3). Waiting rules are herdr-specific, so they stay in the adapter, and the port stays at 5 methods. *Rejected:* giving the adapter `IOperator`, which skipped run.log and broke "adapters never log"; and returning `Blocked` plus a separate wait method, which moves herdr's waiting rules into the core.
7. **`--all` with tasks that build on each other.** Every task starts from main, and T1's PR is still open when T2 starts, so T2 never sees T1. Fetching doesn't help, because T1 isn't merged yet. **Decided:** `--all` is for independent tasks only, and the README and `team help` say so. *Later:* a `depends_on` field on the board, and `--all` skips a task until the tasks it depends on are merged. *Rejected:* building T2 on top of `team/t1` (stacked PRs), which is harder to review and to merge in the right order.
8. **The form of the agent-name prefix** (§3.8.3). **Decided:** `t` plus 4 hex characters of a hash of the repository path, in front of the name: `t3f2a-dev-t1-s1`. The adapter never has to take the names apart, and the longest name stays at 30 characters. *Rejected:* the repository's folder name (`api-dev-t1-s1`). It's easier to read in `herdr agent list`, but two clones of one repository would collide, and long folder names would have to be cut.

---

## 9. Why this shape

This section records why the tool is Ports & Adapters and not something else, so a later change doesn't reopen a settled question by accident. If a new need breaks one of these reasons, change the design here first, then the code.

### 9.1 The starting idea, and two corrections

The first sketch was **frontend → API → logic → DB**: keep the UI, the entry point, the logic and the storage apart. Two facts about this system adjust it.

- **The DB isn't the only outside system.** The logic also drives herdr, git, gh and the shell, and each of them can be replaced just like the board (herdr → tmux, gh → GitLab). So each one gets a port, not only the storage.
- **herdr is a resource, not the frontend.** You watch and answer the agents in herdr, so it feels like the UI. But the logic *calls* herdr (start an agent, send a prompt, wait), so herdr sits next to the board as the **agent runtime**. The frontend is the `team` CLI. A herdr sidebar that shows the board could later be a *second* frontend.

### 9.2 The options compared

| Option | Shape | Verdict |
|---|---|---|
| A. Layered (N-tier) | CLI → API → Logic → DB, with herdr, git and gh at the bottom as "infrastructure" | **No.** The logic imports the storage layer's types, so swapping tasks.json → Jira changes logic files too. "Infrastructure" becomes a junk drawer, and herdr has no natural place. Adding interfaces to fix that turns it into B. |
| **B. Ports & Adapters** ★ | The core owns small interfaces (ports); one adapter per technology implements each | **Chosen, in one process.** Every outside system can be replaced or faked, the core is unit-tested in milliseconds, and it still runs as one simple process. The cost is about 8 interfaces to design well; keep them few and coarse so they don't turn shallow. |
| C. Client–server | CLI or web UI → HTTP → team server → adapters | **Not now.** It gives several frontends at once and runs that outlive the terminal. It also brings process lifecycle, ports, auth and IPC errors, and Ctrl+C would behave differently. That's too much for a tool one person uses for one task at a time. With B, a server is just another frontend calling `TeamApi`. |
| D. Event-driven state machine | event → reducer(state) → commands → adapters → events | **Take half.** Keep one saved `RunState` with an explicit `Stage`, so resume has one answer (§5.9). Drop the rest: the flow would stop reading from top to bottom, it needs many small event and command types, and it's harder to debug than plain async code. |
| E. Workflow engine | pipeline.yaml → engine → stage plugins | **No.** Nobody needs that generality yet. The YAML turns into a programming language, and errors and resume become generic and opaque. The role files already give users the customisation they need; stages stay in code. |

| | A | **B** | C | D | E |
|---|---|---|---|---|---|
| Swap tasks.json → Jira | changes logic too | **1 new adapter** | 1 new adapter | 1 new adapter | 1 new plugin |
| Swap herdr → tmux | no clear home | **1 new adapter** | 1 new adapter | 1 new adapter | depends |
| Add a web UI later | rework | **new frontend** | built in | new frontend | rework |
| Flow reads from top to bottom | yes | **yes** | yes | no | no |
| Unit-test the logic without herdr or git | hard | **easy (fakes)** | easy | easy | medium |
| Moving parts | low | **low–medium** | high | medium–high | high |

### 9.3 The principles behind it

From *A Philosophy of Software Design* (Ousterhout): working code isn't enough, so spend a little more on structure now and every later change is cheap.

1. **Deep modules.** Few modules, each a small interface that hides a lot. A port has 2–6 methods. herdr's status quirks, git's flags, the tasks.json format and the handoff file names each live in exactly one module.
2. **Information hiding.** If two modules have to agree on a detail (a file name, a status word), that detail has leaked. Move it into one of them.
3. **Dependencies point inward.** The core references nothing. Adapters reference the core. Only the composition root knows the concrete classes.
4. **One fact, one owner.** Each piece of state is stored in exactly one place (§5.10).
5. **Each layer has its own words.** The workflow talks about tasks, plans and verdicts. The Agents module talks about assignments and turns. Adapters talk about processes, files and JSON. No method just forwards a call to the layer below.
6. **Define errors out of existence.** Idempotent operations (`EnsureWorktree`, `EnsureStarted`, `Close`) instead of check, then act, then handle the race. Stages return an `Outcome` that carries a reason, not a `bool`.
7. **Obvious code.** `TaskRunner` fits on one screen and follows the order of the pipeline diagram.

### 9.4 The problems this structure prevents

A tool like this works even when it's built as one tangle. Its problems are about which module knows what, and each one below is the reason for a part of this design.

| The tempting shortcut | Effect | The answer here |
|---|---|---|
| Every stage takes one bag of 7–10 services. | Every stage depends on everything, and a constructor doesn't show its real inputs. | Each class's constructor lists what it uses (§3.4). |
| The pipeline reads stdin and writes stdout itself. | A second frontend means editing the core. | `IOperator`; the core never uses `Console` (§4). |
| herdr objects are created wherever they're needed, and herdr's status words sit in the turn logic. | Swapping herdr touches the agents, the pipeline and the CLI. | `IAgentRuntime`, one adapter (§3.8.3). |
| Callers change the tasks.json objects directly, and JSON attributes sit on the domain classes. | Moving to Jira breaks every file that touches a task. | `ITaskBoard` speaks domain types; the format lives in one adapter (§3.8.1). |
| Scheduling reads subtask states back from tasks.json. | A remote board sits in the scheduler's hot path. | `RunState` is the truth; the board is a copy (§3.4). |
| Resume state is spread over many places: board statuses, marker files, which files exist. | No single answer to "where does a resumed run continue?" | `RunState.Stage` (§5.9). |
| Stages build handoff file names and compare first lines themselves. | Changing the handoff format touches every stage. | `IAgentTeam` with typed answers; handoff files only in `Core/Agents` (§3.5). |
| Outcomes are `bool`, and the reason exists only as a log line. | The final message can't say why a task was blocked, and tests can only grep the log. | `Outcome` with a reason (§7). |
| The commands hold logic: picking the next task, ids, all of clean and doctor. | Any other frontend has to copy it. | `TeamApi` holds every use case (§3.3). |

### 9.5 Modularity check: what a change touches

| Change | Files added | Files changed | Not touched |
|---|---|---|---|
| tasks.json → Jira, for one user | `Adapters/Board.Jira/JiraBoard.cs` | `Composition.cs` (+1 case), `config.sh` (`BOARD=jira`, its URL and project); the token goes in `config.local.sh` or the environment | Core, Cli commands, other adapters. A board shared by several people also needs `ITaskBoard.TryClaimAsync`, one core change (§5.13). |
| herdr → tmux or a headless CLI | `Adapters/Runtime.Tmux/…` | `Composition.cs`, `config.sh` | the same |
| gh → GitLab | `Adapters/CodeHost.GitLab/…` | `Composition.cs`, `config.sh` | the same |
| A web dashboard | `AgentTeam.Web/` (calls `TeamApi`, implements `IOperator`) | none | Core, adapters |
| A new handoff format (for example JSON) | none | `Core/Agents/` only | Workflow, adapters, Cli |

If a future change needs more than its row in this table, the design has a leak. Then we fix the design, not just the code.
