# Agent Team

`team` runs a small team of AI coding agents (a planner, developers, testers and a reviewer) on a task board, inside
[herdr](https://herdr.dev). You write tasks and approve plans; the team plans, builds, tests and reviews each one and
opens a pull request for you to merge.

The repository is the tool. Copy it into a repository as `.team/` (see [Install](#what-the-user-needs-and-how-they-install-it)).

- **How to use it:** [HOW-TO-USE.md](HOW-TO-USE.md) (every command, in one page). In a terminal: `.team/bin/team help`.
- **How a run flows:** [flow/](flow/) ([pipeline](flow/1-pipeline.md), [dev ⇄ QA loop](flow/2-dev-qa-loop.md), [one turn](flow/3-one-turn.md)).
- **How it's built:** [ARCHITECTURE.md](ARCHITECTURE.md) (structure) and [SPEC.md](SPEC.md) (every behaviour, file format and message).

## What Agent Team does

Agent Team is a command-line tool, `team`, that runs a small team of AI coding agents on a task board, inside **herdr** (a terminal multiplexer for coding agents). One person writes tasks; the team plans, builds, tests and reviews each one; the person approves the plan and merges the resulting pull request.

```
tasks.json ─► PLANNER ─► you approve ─► ┌─ DEV ⇄ QA ─┐ (one pair per subtask,   ─► REVIEWER ─► PR
  (board)      plan.json                 └─ DEV ⇄ QA ─┘  each in its own worktree)     ⇅
                                              merge into team/<task>                DEV ⇄ QA (fixes)
```

For each task:
1. **Start checks.** The tool makes sure the base branch is current and its tests pass, before any agent works.
2. **Plan.** A planner agent splits the task into 1–5 subtasks with acceptance criteria and dependencies, and writes `plan.json`.
3. **Approve.** The tool shows you the plan and waits for your OK (unless told not to).
4. **Build.** Subtasks that don't depend on each other run **in parallel**, each in its own git worktree, each with its own developer agent and tester agent. A developer builds and commits; the tool runs the project's tests itself; an independent QA agent checks every acceptance criterion and hunts for bugs. A failed test run or a QA failure goes back to the developer, up to a limit.
5. **Merge.** Passed subtasks are merged into the task's branch `team/<task>`. A merge conflict goes back to that subtask's developer, then through QA again.
6. **Review.** The tests run on the merged branch. A reviewer agent checks the whole change against the project's guidelines. Requested changes go to a fix developer, then QA, then back to review.
7. **Publish.** The tool pushes `team/<task>` and opens a pull request with the reviewer's text.

`main` is never touched. Everything lands on `team/<task>` and reaches `main` only through the PR you merge.

**What makes it trustworthy:**
- **Files and git decide, never the agent's words.** A turn is finished only when the expected file exists with the right first line, and git shows the expected state (committed, on the right branch, new commits). An agent that stops early is **nudged** with one sentence saying what's missing.
- **The tool runs the tests itself.** It never trusts an agent's claim that tests pass.
- **Read-only roles leave no trace.** Whatever the planner, QA or the reviewer changes (files or commits) is undone.
- **Everything resumes.** Running the same task again continues where it stopped.
- **It calls you when it needs you:** a permission prompt in an agent's tab, a plan to approve, a task that can't go on. A `!! NEEDS YOU` line, the terminal bell, and an optional notify command.

**Where you watch it.** Each task gets one herdr workspace, `team <task>`. Every agent runs in its own tab there, labelled with its name (`plan-t1`, `dev-t1-s1`, `qa-t1-s1`, `rev-t1`, …) and opened in that agent's worktree. You can watch any agent and answer it in its tab. The `team` command itself runs in a herdr pane at the repository root and prints timestamped progress.

**How it's built.** A C# program with a **Ports & Adapters** structure ([ARCHITECTURE.md](ARCHITECTURE.md)): the pipeline logic knows nothing about the terminal, herdr, git or GitHub, so each of them can be replaced or faked. An end-to-end self-test runs the whole pipeline against a fake herdr and a fake gh.

## Words used

| Word | Meaning |
|---|---|
| **Task** | One item on the board, e.g. `T1: Add rate limiting`. Has a title, description, acceptance criteria, priority, status. |
| **Board** | Where tasks live. Today `.team/tasks.json` (local, not committed). Later possibly Jira or GitHub Issues. Shows a *copy* of each run's progress. |
| **Slug** | The task id made safe for names: `T1` → `t1`, `PROJ-12` → `proj-12`. Used in branches, folders and agent names. |
| **Run** | Everything the tool does for one task, possibly across several `team run` commands. Its memory is `RunState`, saved as `.team/runs/<slug>/state.json`. |
| **Attempt** | One `team run` of a run. A resumed run is a new attempt. |
| **Stage** | Where a run stands: `Planning → AwaitingApproval → Building → Reviewing → Publishing → Done`. *Blocked* is a flag on the current stage, not a stage. |
| **Subtask** | One piece of the plan: `s1`, `s2`, … Built on branch `team/<slug>-<sid>` in its own worktree. |
| **Integration branch** | `team/<slug>`: the task's branch. Subtasks merge into it; review fixes are made on it; it becomes the PR. Its worktree is the **task worktree**. |
| **Job** | One unit of developer ⇄ QA work: a subtask (`s1`), a merge fix (`s1m`), or a review fix (`fix0`, `fix1`, …). |
| **Turn** | One assignment given to one agent, until it answers (or gives up). Has nudges. |
| **Round** | One developer turn + test run + QA turn inside a job. Limited by `MAX_QA_ROUNDS`. Review rounds are limited by `MAX_REVIEW_ROUNDS`. |
| **Wave** | The subtasks that run in parallel: those whose dependencies are merged, up to `MAX_PARALLEL`. |
| **Nudge** | A follow-up prompt to an agent that stopped early: "You stopped before … was complete: <what's missing>. Finish it now." |
| **Handoff files** | The files under `.team/io/` in a worktree: assignments the tool writes, answers the agents write. Never committed. |
| **Role** | Planner, Developer, QA, Reviewer. Each has a role file in `.team/roles/` and is played by an agent *kind* (claude, codex, …). |
| **Outcome** | How a run ends: `Done`, `Paused`, `Blocked` or `Failed`. |

## What the user needs, and how they install it

**On the machine:** herdr (running), git, the .NET SDK 8 or newer, and optionally `gh` logged in (`gh auth login`) for pull requests.

**Install, once per repository:**
1. Copy the tool's folder into the repository root as `.team/`. (This repository's root *is* that folder.)
2. Edit `.team/config.sh`: set `TEST_CMD` and `SETUP_CMD` for the project, and choose which agent plays each role (the comments in `config.sh` explain every key). Secrets and personal settings (such as `NOTIFY_CMD`) go in `.team/config.local.sh` or the environment instead: both override config.sh, and neither is committed.
3. Replace the examples in `.team/docs/GUIDELINES.md` with the project's real rules. The reviewer enforces them.
4. Commit `.team/` (the tool, config, roles, guidelines). Don't commit `tasks.json`, `config.local.sh`, `io/` or `runs/`; the tool keeps them out of git itself.
5. From a herdr pane at the repository root: `.team/bin/team doctor`. It starts each configured agent, gives it a one-line file assignment and checks the answer, so flag or login problems show up in a minute.

The first `team` command builds the C# program (a few seconds) into a cache folder outside the repository; later commands start in well under a second. Editing any source file triggers a rebuild on the next command.

**Typical use:**
```
.team/bin/team add "Add rate limiting to the API" "Why, and any pointers"
.team/bin/team run            # next todo task; stops to show you the plan
.team/bin/team run T2 --yes   # a specific task, no plan approval stop
.team/bin/team run --all      # every todo task, one after another (independent tasks only)
.team/bin/team board          # where everything stands
.team/bin/team answer T2 "Use Redis; keep the old endpoint"   # answer a question, then team run T2
.team/bin/team clean T2       # close its workspace, remove its worktrees
.team/bin/team doctor         # check herdr, git and your agents
```
Acceptance criteria are written into `tasks.json` for each task by hand. They are what the planner splits up and what QA tests against.

### A task on the board

`tasks.json` is your local board. `team add` creates it; add acceptance criteria by hand:

```json
{
  "tasks": [
    {
      "id": "T1",
      "title": "Example: add a /health endpoint",
      "description": "Replace this with a real task. Say what you want and why; point at files or docs if you know them.",
      "acceptance": [
        "GET /health returns 200 with {\"status\":\"ok\"}",
        "Covered by an automated test"
      ],
      "priority": 1,
      "status": "todo",
      "subtasks": [],
      "branch": null,
      "pr": null
    }
  ]
}
```

---

## Working on the tool itself

Build, test and documentation rules are in [AGENTS.md](../AGENTS.md) at the root.
