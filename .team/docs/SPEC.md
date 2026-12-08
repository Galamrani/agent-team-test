# Agent Team: specification and build plan

> **Read this first.** This document is everything you need to build Agent Team from scratch. Every behaviour, file format, message, external command and test is written down here.
>
> **Companion:** [ARCHITECTURE.md](ARCHITECTURE.md) is the structural design: the ports and adapters, the C# interface sketches, and diagrams of every flow. This document says **what** the program does; ARCHITECTURE.md says **how the code is organised**. Read both. Where they seem to disagree, raise it; don't guess.
>
> **Why it's shaped this way:** §19 gives the reason for every decision and names the rejected alternatives. [ARCHITECTURE.md §9](ARCHITECTURE.md#9-why-this-shape) compares the architectures that were considered.
>
> **Status:** built · 2026-12-02 · Open questions were settled with the recommended answers (§19). The build added a few refinements, each recorded in §19.

**Contents**

- Part I: The product
  - [1. What Agent Team does](#1-what-agent-team-does)
  - [2. Words used](#2-words-used)
  - [3. What the user needs, and how they install it](#3-what-the-user-needs-and-how-they-install-it)
- Part II: Behaviour (the contract)
  - [4. Commands](#4-commands)
  - [5. Settings](#5-settings)
  - [6. Files, folders and names](#6-files-folders-and-names)
  - [7. A run, step by step](#7-a-run-step-by-step)
  - [8. Agent turns](#8-agent-turns)
  - [9. What the user sees: log lines and messages](#9-what-the-user-sees-log-lines-and-messages)
- Part III: Outside tools
  - [10. herdr](#10-herdr)
  - [11. git](#11-git)
  - [12. gh (GitHub CLI)](#12-gh-github-cli)
  - [13. Running TEST_CMD and SETUP_CMD](#13-running-test_cmd-and-setup_cmd)
- Part IV: Building it
  - [14. Architecture in brief](#14-architecture-in-brief)
  - [15. Code layout](#15-code-layout)
  - [16. Engineering rules](#16-engineering-rules)
  - [17. Testing](#17-testing)
  - [18. Build plan](#18-build-plan)
  - [19. Decisions already taken](#19-decisions-already-taken)
  - [20. Not built yet](#20-not-built-yet)
- Appendices: the files the tool ships, word for word
  - [A. Role files](#appendix-a-role-files)
  - [B. GUIDELINES.md](#appendix-b-guidelinesmd)
  - [C. config.sh](#appendix-c-configsh)
  - [D. tasks.json starter](#appendix-d-tasksjson-starter)
  - [E. The bin/team launcher](#appendix-e-the-binteam-launcher)
  - [F. The self-test and its fakes](#appendix-f-the-self-test-and-its-fakes)
  - [G. Flow diagrams for docs/flow/](#appendix-g-flow-diagrams-for-docsflow)

---

# Part I: The product

## 1. What Agent Team does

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

**How it's built.** A C# program with a **Ports & Adapters** structure (ARCHITECTURE.md): the pipeline logic knows nothing about the terminal, herdr, git or GitHub, so each of them can be replaced or faked. An end-to-end self-test (Appendix F) runs the whole pipeline against a fake herdr and a fake gh.

## 2. Words used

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
| **Role** | Planner, Developer, QA, Reviewer. Each has a role file in `.team/roles/` (Appendix A) and is played by an agent *kind* (claude, codex, …). |
| **Outcome** | How a run ends: `Done`, `Paused`, `Blocked` or `Failed` (§7.9). |

## 3. What the user needs, and how they install it

**On the machine:** herdr (running), git, the .NET SDK 8 or newer, and optionally `gh` logged in (`gh auth login`) for pull requests.

**Install, once per repository:**
1. Copy the tool's folder into the repository root as `.team/`. (The tool's repository root *is* that folder: §15.)
2. Edit `.team/config.sh`: set `TEST_CMD` and `SETUP_CMD` for the project, and choose which agent plays each role (Appendix C).
3. Replace the examples in `.team/docs/GUIDELINES.md` with the project's real rules (Appendix B). The reviewer enforces them.
4. Commit `.team/` (the tool, config, roles, guidelines). Don't commit `tasks.json`, `config.local.sh`, `io/` or `runs/`; the tool keeps them out of git itself (§6.6).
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

---

# Part II: Behaviour (the contract)

## 4. Commands

`team <command> [arguments]`. With no command it runs `board`. `status` is an alias for `board`. `help`, `-h` and `--help` print the help and work **outside a repository** (nothing else is loaded first).

**Help text** (exact):
```
team board                      show the board
team add "title" ["desc"]       add a task
team run [ID] [--yes]           run the next todo task (or task ID) through the whole pipeline
team run --all [--yes]          run every todo task, one after another (independent tasks only)
team run ... --skip-baseline    don't run TEST_CMD on the base branch first
team answer ID [JOB] "text"     answer the planner's questions or a blocked job, then: team run ID
team clean ID [--reset]         close its herdr workspace and remove its worktrees
team doctor                     one-minute check against your real herdr, git and agents
```

**Exit codes:** `0` success (including a run paused for plan approval, and publishing skipped on purpose). `1` for `ERROR: …`, or when any task ended blocked or failed. `130` for Ctrl+C.

**Errors.** An expected failure (bad input, missing tool, unreadable file) prints `[HH:mm:ss] ERROR: <message>` and exits 1. An unknown command: `ERROR: unknown command 'x' (try: team help)`. Anything else is a bug and prints a stack trace.

**Ctrl+C** cancels everything in progress (running child processes are killed with their whole process tree), prints `\nteam: stopped (agents keep running in herdr; run the same command again to continue)` to stderr, and exits 130. Agents are **not** stopped.

### 4.1 `team board`
One line per task, one indented line per subtask:
```
{id padded to 6} {status padded to 12} {title}[  → {pr url}]
   {subtask id padded to 4} {subtask status padded to 10} {subtask title}
```
Padding cuts values that are longer than the width. Statuses are printed as written in tasks.json (`in_progress`, `pr_open`). An empty or missing board prints `no tasks yet — add one with: team add "title"`.

### 4.2 `team add "title" ["description"]`
- Usage error without a title: `ERROR: usage: team add "title" ["description"]`.
- New task: id `T<n+1>` where n is the highest number among ids of the form `T<digits>` (0 if none); priority = number of tasks + 1; status `todo`; description `""` if not given; empty acceptance, subtasks; branch and pr `null`.
- Creates `.team/tasks.json` if it doesn't exist.
- Prints `added T2 — edit .team/tasks.json to add acceptance criteria`.
- The id rule belongs to the JSON board; another board (Jira) picks its own ids.

### 4.3 `team run [ID] [--yes|-y] [--all] [--skip-baseline]`
Options can come in any order; any other argument starting with `-` is `ERROR: unknown option <x>`. A non-option argument is the task ID. Full behaviour in §7.

### 4.4 `team answer ID [JOB] "text"`
Saves an answer for the agent that asked a question; the next `team run ID` hands it over (§7.10).
- The last argument is the text; a middle argument, if present, is the job (`s2`, `fix1`, `s1m`, or `plan`).
- Takes the task's lock (refused while the task runs).
- Who gets it without a JOB: the planner, if planning is blocked; otherwise the one blocked job. Errors: `T1 has no open question`; `T1 has several blocked jobs (s2, s3): name one: team answer T1 s2 "…"`; `T1 has no blocked job s4`; `no run for T1 yet`.
- Prints e.g. `saved: the planner of T1 gets your answer on the next run: team run T1`.

### 4.5 `team clean ID [--reset]`
Closes every herdr workspace of the task, removes its worktrees, prunes git's worktree list, deletes the subtask branches. Keeps `team/<slug>` and the run folder (reports). Prints `removed worktree <path>` per worktree, then `kept branch team/<slug> and reports in <run folder>/reports/`.
- `--reset` also deletes `team/<slug>` and the whole run folder, and sets the task back to `todo` with no subtasks, branch or PR. Prints `T1 reset to todo`. It warns when `team/<slug>` still exists on the remote: `origin still has team/t1. Close its PR if it has one, then: git push origin --delete team/t1`.
- Takes the task's lock first: refused while the task is running (`T1 is already running in process 4242`).
- Matches **exact names only**: worktree folders `<slug>` and `<slug>-s<number>`, branches `team/<slug>-s<number>` (and `team/<slug>` with `--reset`). Never a prefix match: cleaning `api` must not touch `api-v2`.
- Usage error: `ERROR: usage: team clean ID [--reset]`.

### 4.6 `team doctor`
Prints one line per check, `  {level padded to 5} {message}`, with level `ok`, `warn` or `FAIL`, then `doctor: all good` (exit 0) or `doctor: problems found — details in <run.log> and <run folder>/logs/` (exit 1). Warnings don't fail it.

Checks, in order:
1. `git` installed, `herdr` installed (FAIL each if not; if either FAILs, stop here).
2. git identity (FAIL: `git has no user.name/user.email: agents and merges can't commit. Set them with: git config --global user.name "Your Name" and git config --global user.email you@example.com`). See §11.
3. gh: not installed → `warn gh is not installed: PRs will not be opened`; not logged in → `warn gh is not logged in (gh auth login): PRs will not be opened`; else `ok gh is logged in`.
4. Remote: missing → `warn no git remote 'origin': PRs will not be opened`.
5. `TEST_CMD` empty → `warn TEST_CMD is empty in config.sh: there is no test gate`.
6. Base branch behind its remote → `warn main is 3 commits behind origin/main: run git pull`.
7. config.sh sets a key ending in `_TOKEN`, `_SECRET` or `_PASSWORD` → `FAIL config.sh sets JIRA_TOKEN: secrets belong in .team/config.local.sh or the environment (config.sh is committed)`.
8. Keeps `io/`, `runs/`, `tasks.json`, `config.local.sh` out of git; if git tracks tasks.json anyway → `warn git tracks .team/tasks.json; it's a local board. Stop tracking it with: git rm --cached .team/tasks.json`.
9. herdr answers (`herdr agent list` succeeds), else `FAIL herdr does not answer — start herdr and run this from one of its panes` and stop. Else `ok herdr answers`.
10. **Agent probes:** for each *distinct* (kind, args) pair among the four roles, numbered n = 1, 2, …:
    - prints `  ...   starting {kind} {args} — if it shows a prompt in herdr, answer it`
    - starts an agent named `doctor-{n}-{process id}` in a new tab of a workspace labelled `team doctor`, in the main checkout. Failure → `FAIL {kind} {args} did not start`; success → `ok {kind} started in a new tab`.
    - writes the assignment `.team/io/doctor-{n}-task.md` (in the main checkout) with exactly: `Create the file .team/io/doctor-{n}.txt containing the single word OK. Change nothing else, then stop.` and runs one turn through the normal turn protocol, with a 3-minute turn limit and 1 nudge. The check: `.team/io/doctor-{n}.txt` exists and isn't empty. Success → `ok {kind} took a file assignment and wrote its answer`; else `FAIL {kind} did not complete a file assignment`.
11. If herdr's status field couldn't be read during the probes → `warn herdr's status field was not recognised; runs still work, on file checks alone (see <run.log>)`.
12. Cleanup: close the doctor workspace(s), delete `.team/io/doctor-*` in the main checkout, and delete the doctor run folder `.team/runs/doctor/` unless something needs to be inspected (a FAIL or the status-field warning).

Doctor doesn't run `TEST_CMD` (the start checks of every new run do).

## 5. Settings

### 5.1 Where settings come from
Three layers; for each key the **last** one that sets it wins:
1. `.team/config.sh`: the team's settings, plain bash, **committed**.
2. `.team/config.local.sh`: optional, personal, **not committed** (kept out of git like tasks.json). Secrets and personal settings (`NOTIFY_CMD`, `NEEDS_YOU_MAX_MIN`) go here.
3. The process environment, e.g. `JIRA_TOKEN=… team run`.

**How they're read.** bash evaluates the files, so quotes, variables and comments behave as in bash. Suggested mechanism: run `bash` with a minimal environment (`PATH`, `HOME`, `USER`), record `compgen -v` before, source `config.sh` (output discarded), record which variables it set (for the secrets check), source `config.local.sh` if it exists, then print every variable the files set as `NAME=VALUE` separated by NUL bytes. A file that fails to source → `ERROR: could not read <path>: <bash's stderr>`. In C#, looking up a key returns the environment variable if it's set, else the file value, else the default. The loader returns **every** variable, not a fixed list, so a new adapter reads its own keys without touching the loader.

**Who reads which keys.** The core's typed `Settings` holds only what the core uses. Each adapter maps its own keys (the herdr adapter: `NEEDS_YOU_MAX_MIN`, `START_TIMEOUT_MS`, `BLOCK_POLL_S`). No setting's value is ever written to a log.

### 5.2 All keys

Defaults apply when a key is unset. Numbers that don't parse fall back to the default. Flags are `1` = on, anything else = off.

| Key | Default | Meaning |
|---|---|---|
| `BOARD` | `json` | Board adapter. `json` = `.team/tasks.json`. Unknown → `ERROR: unknown BOARD 'x' in config.sh`. |
| `RUNTIME` | `herdr` | Agent runtime adapter. |
| `CODE_HOST` | `github` | Where PRs are opened (gh). |
| `BASE_BRANCH` | `""` | Branch tasks start from and PRs target. Empty = the branch checked out in the main checkout when the run starts. |
| `SETUP_CMD` | `""` | Run once in every new worktree, e.g. `npm ci`. Empty = no setup. |
| `SETUP_TIMEOUT_MIN` | `30` | Time limit for `SETUP_CMD`. |
| `TEST_CMD` | `""` | The tool runs this itself as the test gate, e.g. `npm test`. Empty = no gate and no baseline. |
| `TEST_TIMEOUT_MIN` | `20` | Time limit for one `TEST_CMD` run. |
| `SERIAL_TESTS` | `0` | `1` = the tool's own test runs take turns (one at a time across parallel subtasks). Agents still run tests in their turns in parallel; for a suite that can't run twice at once, set `MAX_PARALLEL=1`. |
| `WORKTREE_ROOT` | `""` | Where worktrees go. Empty = `<parent of repo>/<repo folder name>-worktrees`. |
| `GUIDELINES` | `AGENTS.md CLAUDE.md CONTRIBUTING.md` | Extra rule files (repo-relative, space-separated) every agent must read, if they exist. |
| `ALLOW_TEAM_EDITS` | `0` | `1` = developers may commit changes under `.team/`. Only for a repository that develops this tool. |
| `PLANNER_KIND` / `PLANNER_ARGS` | `claude` / `""` | Agent kind (any kind herdr supports: claude, codex, pi, gemini, opencode, cursor, …) and its CLI arguments (split on spaces, no quoting). |
| `DEV_KIND` / `DEV_ARGS` | `claude` / `""` | Developer. |
| `QA_KIND` / `QA_ARGS` | `claude` / `""` | Tester. |
| `REVIEWER_KIND` / `REVIEWER_ARGS` | `claude` / `""` | Reviewer. (The shipped config.sh sets `--permission-mode acceptEdits` for all four; the *code* default is empty args.) |
| `MAX_SUBTASKS` | `5` | Most subtasks a plan may have. |
| `MAX_PARALLEL` | `2` | Most subtasks in one wave. Values below 1 count as 1. |
| `MAX_QA_ROUNDS` | `3` | Developer ⇄ QA rounds per job before you're called. |
| `MAX_REVIEW_ROUNDS` | `3` | Review rounds before you're called. |
| `TURN_TIMEOUT_MIN` | `45` | Longest one agent turn may take (time blocked waiting for you doesn't count). |
| `NUDGES` | `2` | Times an agent is told "you stopped early" before the turn fails. |
| `APPROVE_PLAN` | `1` | `1` = show the plan and wait for your OK before developers start. |
| `OPEN_PR` | `1` | `1` = push and open a PR when the reviewer approves. |
| `PR_DRAFT` | `0` | `1` = open it as a draft. |
| `REMOTE` | `origin` | The git remote. |
| `NOTIFY_CMD` | `""` | Called with one message argument when you're needed, e.g. `terminal-notifier -message`. |
| `NEEDS_YOU_MAX_MIN` | `0` | herdr: longest wait for you at an agent's prompt; `0` = no limit. After it, the turn ends and only that job is blocked. For an unattended `--all` run, set e.g. `30`. |
| `START_TIMEOUT_MS` | `60000` | herdr: how long `herdr agent start` waits for an agent to be ready. |
| `BLOCK_POLL_S` | `15` | herdr: how often a blocked agent is checked again (seconds). The self-test sets 0. |

## 6. Files, folders and names

### 6.1 In the user's repository
```
<repo>/
  .team/                    the tool (committed), = the tool's repository root (§15)
    bin/team                launcher
    config.sh               team settings (committed)
    config.local.sh         optional, personal (NOT committed)
    tasks.json              the local board (NOT committed)
    roles/                  role files (committed)
    src/ tests/             the program and its tests
    docs/                   GUIDELINES.md (the team's rules, committed), README, HOW-TO-USE, this spec, ARCHITECTURE.md, flow diagrams
    AGENTS.md               how to work on the tool itself
    io/                     handoff files of the main checkout (doctor only; NOT committed)
    runs/<slug>/            one folder per task's run (NOT committed)
<parent>/<repo>-worktrees/  WORKTREE_ROOT: one folder per worktree
    t1/                     the task worktree, branch team/t1
    t1-s1/  t1-s2/          subtask worktrees, branches team/t1-s1, team/t1-s2
```
`TEAM_DIR` is the folder that holds `bin/team` (normally `<repo>/.team`). Paths in git commands and in the `.team/` checks below use its path relative to the repository root.

### 6.2 tasks.json (the JSON board)
```json
{
  "tasks": [
    {
      "id": "T1",
      "title": "Add a /health endpoint",
      "description": "Why and pointers",
      "acceptance": ["GET /health returns 200 with {\"status\":\"ok\"}", "Covered by an automated test"],
      "priority": 1,
      "status": "todo",
      "subtasks": [
        { "id": "s1", "title": "Route and handler", "depends_on": [], "status": "merged" }
      ],
      "branch": "team/t1",
      "pr": "https://github.com/org/repo/pull/7"
    }
  ]
}
```
- Keys are snake_case. Task statuses: `todo planning planned in_progress review approved pr_open blocked`. Subtask statuses: `todo dev qa merged blocked`. Enum values are strings, never numbers.
- `description` may be null; `priority` may be null (sorts last); `branch` and `pr` are written as `null` when unset.
- **Unknown fields are kept** (at the root, on tasks, on subtasks), so users can add their own.
- Written indented (2 spaces), with non-ASCII and quotes kept readable (no `\u` escaping), ending with a newline. Field order: `id, title, description, acceptance, priority, status, subtasks, branch, pr`, then unknown fields; subtasks: `id, title, depends_on, status`.
- **Writes are atomic** (write `tasks.json.tmp.<pid>`, then move over the original) and **locked across processes** (an OS lock on `tasks.json.lock` next to it, held around every read-change-write; the lock can't be on tasks.json itself, which every write replaces).
- A missing file is an empty board. Unreadable JSON → `ERROR: cannot read <path>: <reason>`.
- **Local, not committed.** The tool adds `.team/tasks.json` to `.git/info/exclude`. If git tracks it anyway, `team run` and `team doctor` warn with `git rm --cached .team/tasks.json`.
- The board is a **copy** for people. The tool reads a task's text at the start of a run and afterwards only *writes* progress to it (§7.11).

### 6.3 plan.json (written by the planner)
Schema (also in the planner's role file, Appendix A):
```json
{
  "summary": "one paragraph: the approach and why",
  "subtasks": [
    { "id": "s1", "title": "short imperative title",
      "description": "what to build, where, which pattern to follow, what is out of scope",
      "acceptance": ["checkable criterion"],
      "files": ["paths/expected/to/touch"],
      "depends_on": [] }
  ]
}
```
Validation (`PlanValidator`, pure). Each failure is phrased as an instruction, because it's sent to the planner as the nudge:

| Problem | Nudge sentence (exact) |
|---|---|
| file missing or empty | `The plan file plan.json does not exist.` |
| not JSON | `The plan file is not valid JSON.` |
| no subtasks, or a subtask without an id matching `^s[0-9]+$`, a title, a description (may be empty but present), or ≥1 acceptance criterion; or JSON of the wrong shape | `The plan does not match the schema (ids s1,s2..., title, description, non-empty acceptance, depends_on).` |
| duplicate ids, or `depends_on` naming itself or an id not in the plan | `Subtask ids must be unique and depends_on may only name other subtasks in the plan.` |
| a dependency cycle | `Subtasks s2 and s3 depend on each other: s2 → s3 → s2. Order them, or merge them into one subtask.` (list the cycle found) |
| more than `MAX_SUBTASKS` | `The plan has 7 subtasks; the limit is 5.` |

`summary`, `files` and `depends_on` are optional (default empty). Parsing is lenient (snake_case keys). A subtask whose title starts with `BLOCKED:` means the planner needs answers first (§7.5).

### 6.4 The run folder `.team/runs/<slug>/`
| Path | What |
|---|---|
| `state.json` | `RunState`: where the run stands. **The truth** (§6.5). |
| `plan.json` | The current plan. You may edit it at the approval stop. |
| `plan.blocked.json` | The planner's plan when it had questions. |
| `run.log` | Every log line of every attempt (appended), plus raw command output (git/herdr errors). |
| `reports/` | Copies of every agent note and report (`s1-dev-r1.md`, `s1-qa-r1.md`, `review-r2.md`, …), `pr.md` (reviewer's PR text), `pr-body.md` (PR body without the title line), your answers. Always the newest copy, flat names. |
| `logs/` | `setup-<worktree folder>.log`, `baseline.log`, `<agent>.start` (herdr start output). |
| `attempts/<n>/` | Copies of `reports/` and `logs/` as they were when attempt n ended (taken at the start of attempt n+1). |
| `panes/` | herdr adapter's own files: `task.cur` (current workspace id), `task.ws` (every workspace id opened, one per line), `<agent>.tab` (tab id per agent). The self-test reads `panes/task.cur`. |
| `lock`, `lock.pid` | `lock`: the OS file lock, one process per task (§7.2). `lock.pid`: the holder's process id, for the message only (while one process holds `lock`, another can't even read it). |

### 6.5 state.json
snake_case JSON, written atomically, one change at a time (§16). Example:
```json
{
  "version": 1,
  "task_id": "T1",
  "attempt": 2,
  "stage": "building",
  "blocked": { "reason": "dev-t1-s2 is blocked: which API version?", "job": "s2" },
  "base_branch": "main",
  "integration_branch": "team/t1",
  "plan_approved": true,
  "subtasks": [
    { "id": "s1", "title": "Route and handler", "depends_on": [], "status": "merged", "set_up": true },
    { "id": "s2", "title": "Rate limiter", "depends_on": [], "status": "blocked", "set_up": true,
      "blocked_reason": "dev-t1-s2 is blocked: which API version?" }
  ],
  "pull_request": { "title": "Add rate limiting", "body": "## What and why ..." },
  "pr_url": null,
  "answers": [ { "job": "s2", "text": "v2 only", "saved_at": "2026-12-02T10:31:00Z", "delivered": false } ]
}
```
- `stage`: `planning awaiting_approval building reviewing publishing done`.
- `blocked`: null, or the reason and the job that asked (`plan`, a job name, or null for a run-level stop).
- `version`: a file with a version this build doesn't know → `ERROR: .team/runs/t1/state.json was written by a newer team (format 2): update team, or team clean T1 --reset`.
- Unknown fields may be ignored. Nothing else reads this file; tests don't depend on its exact shape beyond this.

### 6.6 Kept out of git
`team run` and `team doctor` add these lines (relative to the repository root) to `.git/info/exclude` in the **common** git dir, so they are ignored in every worktree without touching `.gitignore`: `.team/io/`, `.team/runs/`, `.team/tasks.json`, `.team/tasks.json.lock`, `.team/config.local.sh`. An entry already present isn't added twice. Paths that git tracks anyway are reported (warning with the `git rm --cached` command).

The tool's own `.gitignore` (§15), which arrives as `.team/.gitignore`, lists the same files, so they are ignored from the first `team add`, before any `team run`. It also re-includes `bin/` (`!/bin/`), so a repository whose `.gitignore` ignores `bin/` still commits `.team/bin/team`. Every pattern in it is anchored to `.team/`.

### 6.7 Handoff files in a worktree `.team/io/`
All written and read by the Agents module only.

| File | Written by | What |
|---|---|---|
| `GUIDELINES.md` | tool, before every turn | `.team/docs/GUIDELINES.md` text, then for each `GUIDELINES` file that exists in this worktree: `\nAlso read and follow: <file> (in this repository)\n` |
| `scratch/` | tool (created) | QA's throwaway scripts |
| `task.md` | tool (task worktree) | `# Task {id}: {title}\n\n{description}\n\n## Acceptance criteria\n- {criterion}\n…` |
| `plan-task.md` | tool | planner's assignment |
| `plan.json` | planner; then tool (copy of the approved plan, for the reviewer) | |
| `<sid>-spec.md` | tool (subtask worktree) | `# Subtask {id}: {title}\n\n{description}\n\n## Acceptance criteria\n- …\n\n## Expected files\n- …\n` |
| `<job>-dev-r<n>-task.md` / `<job>-dev-r<n>.md` | tool / developer | assignment / handoff note |
| `<job>-gate-r<n>.log` | tool | output of a failed `TEST_CMD` run, handed to the developer |
| `<job>-qa-r<n>-task.md` / `<job>-qa-r<n>.md` | tool / QA | assignment / report |
| `review-r<n>-task.md` / `review-r<n>.md` | tool / reviewer | assignment / review |
| `pr.md` | reviewer | PR title (first line) and body |
| `int-gate.log` | tool (task worktree) | output of the failed test run on the merged branch |
| `<s>m-spec.md`, `fix0-spec.md` | tool | merge-conflict spec, integration-failure spec (§8.6) |

The self-test's fake agents depend on these names (Appendix F).

### 6.8 Names
| Thing | Rule | Example |
|---|---|---|
| Slug | lowercase; each run of characters outside `[a-z0-9]` → `-`; trim `-`; cut to 16 chars. Empty → `ERROR: task id 'x' has no letters or digits` | `T1` → `t1` |
| Integration branch | `team/<slug>` | `team/t1` |
| Subtask branch | `team/<slug>-<sid>` | `team/t1-s2` |
| Task worktree | `<WORKTREE_ROOT>/<slug>` | `../repo-worktrees/t1` |
| Subtask worktree | `<WORKTREE_ROOT>/<slug>-<sid>` | `../repo-worktrees/t1-s2` |
| Belongs to task (clean) | branch `team/<slug>` or `team/<slug>-s<digits>`; folder `<slug>` or `<slug>-s<digits>` | `api-v2` doesn't belong to `api` |
| Agents | `plan-<slug>`, `dev-<slug>-<suffix>`, `qa-<slug>-<suffix>`, `rev-<slug>`; suffix = `<sid>` for a subtask and its merge fix, `fix` for review fixes | `dev-t1-s1`, `qa-t1-fix` |
| herdr agent name | `<repo id>-<agent>`; repo id = `t` + first 4 lowercase hex chars of SHA-256 of the repository root path (as git prints it). Must match `[a-z][a-z0-9_-]{0,31}`; if longer than 32, shorten and append a short hash | `t3f2a-dev-t1-s1` |
| Tab label, alerts, logs | the short agent name, never the prefix | `dev-t1-s1` |
| herdr workspace label | `team <slug>` (doctor: `team doctor`) | `team t1` |
| Log tag | `<slug>` for the run, `<slug>/<job>` for a job | `[t1/s1]` |
| Merge commit message | `Merge <sid>: <subtask title>` | `Merge s1: Route and handler` |

## 7. A run, step by step

ARCHITECTURE.md §5 draws each of these steps. The log lines in quotes are exact (§9).

### 7.1 Choosing tasks (`TeamApi.RunAsync`)
1. **Tool check.** `herdr` and `git` must be on `PATH` (`ERROR: herdr is not installed`). git identity must be set (§11, same message as doctor, as an `ERROR`). If `HERDR_ENV` isn't `1`, print to stderr `team: warning: not inside a herdr pane (HERDR_ENV != 1); herdr must be running`.
2. **Keep files out of git** (§6.6), warning about tracked ones.
3. **With an ID:** run that task. Not on the board → `ERROR: no task T9 on the board`.
4. **Without an ID:** pick the next candidate: status `todo`, lowest priority first (null last, then board order), skipping:
   - a task whose run has started (its `state.json` exists), with the message `T1 shows todo on the board, but its run is at building. To start over: team clean T1 --reset`;
   - a task another process is running (`T1 is already running in process 4242`);
   - a task already run by this command.
   None left → `no todo tasks on the board`.
5. **`--all`** repeats step 4 until none is left. It **stops early** when the reason is the repository's, not the task's: a start check failed for a repository reason (base behind or diverged, setup failed, tests fail on the base), or agents can't work (§7.6.4). It's documented as **for independent tasks**: each task starts from the base branch while the previous task's PR is still open, so a task never sees an earlier task's changes.
6. **Exit code:** 1 if any task that ran ended `Blocked` or `Failed`, else 0.
7. After each task, print one summary line: `T1 done: PR https://…`, `T1 paused: the plan waits for your OK (team run T1 --yes)`, `T1 blocked: <reason>`, `T1 failed: <reason>`. (Never use the words `planning`, `wave:` or `review round` in a summary: the self-test greps for their absence.)

### 7.2 Opening the run
1. **Lock.** Open `runs/<slug>/lock` exclusively (an OS lock that the OS releases when the process ends, even on a crash). Held until the run ends. Busy → `TaskBusy`: with `--all` the task is skipped, otherwise `ERROR: T1 is already running in process 4242`.
2. **Load `state.json`.** None → a **new run** (attempt 1). Present → a **resumed run**: attempt + 1, and first copy `reports/` and `logs/` to `attempts/<previous attempt>/`.
3. **The board disagrees** (its status isn't the copy `RunState` would produce): `RunState` decides. Rewrite the board copy and say `T1 showed todo on the board; set back to pr_open. To start over: team clean T1 --reset`.
4. **Done** → print `T1 already has a PR: <url>   (start over with: team clean T1 --reset)`, outcome `Done`, exit 0.
5. **Resumed, but `team/<slug>` is gone** → `Blocked("branch team/t1 is gone; team clean T1 --reset to start over")`.
6. **Publishing** → log `T1 is already approved — retrying the push and PR only`, go to §7.8 only.
7. Otherwise log `=== T1: <title>  (base main → branch team/t1) ===` and continue at the stage `RunState` records. Every stage skips what `RunState` already records as finished.
8. **Before the first developer turn of a resumed attempt**, every subtask that isn't `merged` is set back to `todo` (so blocked and interrupted subtasks are retried; merged ones are kept).

### 7.3 Start checks (new runs only)
Before any agent works:
1. **Base branch:** `BASE_BRANCH`, else the branch checked out in the main checkout. A detached HEAD → `Blocked("the repository is on a detached HEAD; set BASE_BRANCH in .team/config.sh")`.
2. **Is the base current?** Fetch the base branch from `REMOTE` and compare local with `REMOTE/base` (§11). **Never pull.**
   - `Behind` → stop: `main is 3 commits behind origin/main: run git pull, then team run T1 again`.
   - `Diverged` → stop: `main and origin/main have diverged (2 and 3 commits): bring main up to date, then team run T1 again`.
   - `Ahead` → warn: `main has 2 commits that aren't on origin/main: they will be part of the PR`.
   - `NoRemote` or fetch failed → warn: `could not fetch origin: using local main as it is`. Offline work still runs.
3. **Task branch only on the remote** (`team/<slug>` not local, but on `REMOTE`) → stop: `origin already has team/t1 from an earlier run. Close its PR if it has one, then: git push origin --delete team/t1`. (This stop is about the task, not the repository: `--all` continues with the next task.)
4. **Task worktree.** If a task worktree already exists (no state.json means an earlier start never finished, e.g. Ctrl+C during setup), remove it first. Create it: `team/<slug>` from the base branch (or check out the existing local branch). Run `SETUP_CMD` (log `setup in t1: <cmd>`, output to `logs/setup-t1.log`, limit `SETUP_TIMEOUT_MIN`). Failure → stop: `SETUP_CMD failed in team/t1, see .team/runs/t1/logs/setup-t1.log`.
5. **Baseline:** unless `--skip-baseline` or `TEST_CMD` is empty, run `TEST_CMD` once in the new task worktree (output to `logs/baseline.log`), then throw away its leftovers (restore the worktree). Failure or timeout → stop: `TEST_CMD fails on main before any change: fix TEST_CMD or main, or run with --skip-baseline. See .team/runs/t1/logs/baseline.log`.
6. **A stop leaves nothing behind:** no `state.json` is written; the board still shows `todo`; the task worktree is removed, and `team/<slug>` too if it has no commits of its own (always true here; a branch that existed before the run is kept). The outcome is `Blocked` but the board stays `todo`.
7. **All passed:** first save of `RunState` (attempt 1, stage `planning`, base branch, the task worktree recorded as set up); board: status `planning`, branch `team/<slug>`.

### 7.4 Planning
1. If `runs/<slug>/plan.json` exists and is valid, reuse it (no planner turn, no `planning →` line).
2. Otherwise board status `planning`; log `planning → plan-t1`; start the planner in the task worktree; write `task.md` and the assignment (§8.6); delete any old `io/plan.json`; run the turn with the plan validator as the check. Success → save the plan to `runs/<slug>/plan.json`. Then restore the worktree (the planner is read-only).
3. Copy the plan into the task worktree's `io/plan.json` (the reviewer reads it).
4. **Questions.** A subtask titled `BLOCKED:…` → alert `the planner needs answers before it can plan T1: <its description>`, move the plan to `plan.blocked.json`, outcome `Blocked` with job `plan`. The message ends with the answer hint (§7.10).
5. **Subtasks into RunState:** if no subtask has started (all `todo`), the subtask list is replaced from the plan; subtasks that aren't merged are set to `todo`.
6. Log `plan: <summary>`, then print one outline line per subtask: `   s1  <title>` plus `   (after s1, s2)` when it has dependencies.
7. Stage `awaiting_approval`; board `planned`.

### 7.5 Approval
Needed when `APPROVE_PLAN=1`, `--yes` wasn't given and the plan wasn't approved before (`RunState.plan_approved`).
- **No terminal** (stdin redirected): outcome `Paused`; log `stopped for plan review. Edit .team/runs/t1/plan.json if you like, then: team run T1 --yes`; board `planned`; exit 0.
- **Terminal:** ask `Start the developers on this plan? [y/N] `; `y`, `Y` or `yes` approves; anything else is the same `Paused`.
- **On approval** (or when not needed): read `plan.json` again through the run store and validate it. A broken edit → `Blocked("plan.json is not valid: <validator sentence> Fix it, then: team run T1 --yes")`; the file isn't touched and the planner isn't called. A valid edit replaces the subtask list if no subtask has started.
- Then `plan_approved = true`, stage `building`, board `in_progress`, and the planner agent is closed.

### 7.6 Build
Loop:
1. `pending` = subtasks not `merged`. None → stage done.
2. `ready` = subtasks with status `todo` whose `depends_on` are all `merged`, in plan order. None ready while some are pending → alert `T1 cannot continue: subtasks <ids> are blocked or wait on blocked work` → `Blocked`.
3. The wave is the first `MAX_PARALLEL` of `ready`. Log `wave: s1 s2`.
4. **Prepare** each: ensure worktree `<root>/<slug>-<sid>` on `team/<slug>-<sid>` from `team/<slug>`. A worktree that exists but isn't recorded as set up is removed and made again. Run `SETUP_CMD` (log `setup in t1-s1: <cmd>`; `logs/setup-t1-s1.log`); when it passes, record `set_up` for the subtask. Setup failure → log `!! setup failed, see <log>`, remove the worktree (keep the branch), subtask `blocked`.
5. **Run** a Dev ⇄ QA loop (§7.6.1) for each prepared subtask, **in parallel**. An unexpected exception inside one loop blocks only that subtask (`unexpected error, see run.log`, stack trace in run.log); Ctrl+C is never caught this way.
6. **Merge** passed subtasks **one at a time, in plan order**, in the task worktree: `Merge <sid>: <title>` (§11).
   - `Merged` → log `merged into team/t1`, status `merged`. Close its developer and QA agents and remove its worktree (keep its branch until clean).
   - `Conflict` (the merge is aborted) → log `merge conflict with team/t1 → back to dev` → merge-fix job `<sid>m` (§7.6.2) → if it passes, merge again → `merged`, else `blocked`.
   - `Failed` (not a conflict, e.g. an uncommitted edit in the task worktree) → `blocked` with git's message. No developer is sent.
7. Back to 1. A failed subtask doesn't stop its siblings; anything depending on it never becomes ready, so the loop ends at step 2.

#### 7.6.1 The Dev ⇄ QA loop (one job)
Start the developer agent if needed. For round = 1 … `MAX_QA_ROUNDS`:
1. Status `dev`. **Developer turn** (§8). Log `dev round <n> → dev-t1-s1`.
   - `Blocked(reason)` → alert `dev-t1-s1 is blocked: <first 5 lines after the status line, joined>` → job blocked (answerable, §7.10).
   - `Failed` → job blocked.
   - `Silent` → counted (§7.6.4); job blocked unless the run stops.
   - `Done` or `NoChange(reason)` → continue.
2. **Test gate:** run `TEST_CMD` in the job's worktree (limit `TEST_TIMEOUT_MIN`; with `SERIAL_TESTS=1` one gate at a time). Then restore the worktree to its current commit (throw away test leftovers). Failure or timeout → log `test gate FAILED → back to dev`; feedback = the test output; next round. No `TEST_CMD` → passes.
3. Status `qa`. Start the QA agent if needed. **QA turn.** Log `QA round <n> → qa-t1-s1`.
   - `Pass` → log `QA PASS (round <n>)` → job passed.
   - `Fail(report)` → log `QA FAIL (round <n>) → back to dev`; feedback = the report; next round.
   - `Failed`/`Silent` → job blocked (silent counted).
4. After the last round: alert `<job> did not pass after <MAX_QA_ROUNDS> dev/QA rounds — reports are in .team/runs/t1/reports/` → job blocked.

**Resuming safely:** if the job was in its QA step when the run stopped, uncommitted leftovers in the worktree are thrown away before the next developer turn. A developer's own unfinished work (status `dev`) is never thrown away.

#### 7.6.2 The three kinds of job
| Job | Name | Worktree | Diff base | Must contain | Agents |
|---|---|---|---|---|---|
| Subtask | `s1` | `t1-s1` | `team/t1` | – | `dev-t1-s1`, `qa-t1-s1` |
| Merge fix | `s1m` | `t1-s1` | `team/t1` | `team/t1` | `dev-t1-s1`, `qa-t1-s1` |
| Review fix | `fix0`, `fix1`, … | task worktree | its HEAD when the fix starts | – | `dev-t1-fix`, `qa-t1-fix` |

#### 7.6.3 NO_CHANGE
A developer may answer `STATUS: NO_CHANGE` with a reason when the work is already there. Its turn check skips "new commits"; the test gate and QA still run; QA's assignment and the next review round's assignment include the reason. Not allowed in a merge fix (nudge: `A merge fix must merge team/t1: NO_CHANGE is not an answer here.`). Disagreeing with QA or the reviewer stays `STATUS: BLOCKED`.

#### 7.6.4 Agents that can't work
A turn that produced **nothing at all** after every nudge (no answer file, HEAD unchanged, `git status` unchanged) is `Silent`, not `Failed`. The run counts silent turns across all agents; any turn that produces something resets the count. When **two different agents in a row** are silent, the run ends `Failed("agents aren't producing anything: usage limit or login? Check an agent's tab, then run team run T1 again")`: the rest of the wave is cancelled, passed loops are still merged, the silent subtasks keep their state (not blocked), `--all` stops, and running again continues. Loops run in parallel, so the first silent agent's job may already have ended blocked before the second one was silent: when the run stops, every subtask blocked by a turn of that silent streak is set back to `todo`.

### 7.7 Review
1. Stage `reviewing`; board `review`.
2. **Integration gate:** `TEST_CMD` in the task worktree, then restore. Failure → log `tests fail on the merged branch → fix round` → job `fix0` with the integration-failure spec (§8.6) → if it doesn't pass → `Blocked`.
3. Start the reviewer `rev-t1` (task worktree). For round = 1 … `MAX_REVIEW_ROUNDS`:
   - Delete old `io/review-r<n>.md` and `io/pr.md`; write the assignment; log `review round <n> → rev-t1`; run the turn (check: verdict line, and `pr.md` when approving). Save the report to `reports/`. Restore the worktree (read-only role).
   - `Approve` → copy `pr.md` to `reports/pr.md`; save the PR text in `RunState`; log `reviewer APPROVED`; stage `publishing`; board `approved`; close the reviewer and the fix agents.
   - `Changes`, rounds left → log `reviewer asked for changes → fix round <n>` → job `fix<n>` (spec: the review report) → if it doesn't pass → `Blocked`; else next round.
   - `Changes` on the **last** round → alert `T1 was not approved after <n> review rounds — see .team/runs/t1/reports/` → `Blocked`, **no fix is started**.
4. A resumed run in `reviewing` reruns the integration gate and starts at review round 1.

### 7.8 Publish
1. **Skips** (outcome `Done`, stage stays `publishing`, board `approved`, exit 0), each with a log line:
   - `OPEN_PR=0 — branch team/t1 is ready, not pushed`
   - `no git remote 'origin' — branch team/t1 is ready, not pushed`
   - `gh is not installed — branch team/t1 is ready, not pushed`
2. **Push** `team/<slug>` to `REMOTE` (§11), from the main checkout (works after `team clean`). Failure → log `!! git push failed (see <run.log>)` → `Failed`.
3. **PR text:** title = the first line of `reports/pr.md` (first non-blank line, decoration stripped, leading `#` and spaces removed); empty → `T1: <task title>`. Body = every line after the first, saved to `reports/pr-body.md`.
4. **Open or reuse the PR** (§12): base = base branch, head = `team/<slug>`, title, body, `--draft` if `PR_DRAFT=1`. An open PR for the branch is reused. Failure → log `!! gh pr create failed (see <run.log>) — the branch is pushed` → `Failed`.
5. On `Failed`: board stays `approved`; log `fix the problem, then run: team run T1   (only the push and PR are retried)`.
6. Success → log `PR opened: <url>`; stage `done`; board `pr_open` and `pr`.
7. Finally log `=== T1 finished. Reports: .team/runs/t1/reports/   Clean up with: team clean T1 ===`.

### 7.9 Outcomes
| Outcome | Meaning | Board | Exit |
|---|---|---|---|
| `Done` | finished, or publishing skipped on purpose | `pr_open` / `approved` | 0 |
| `Paused` | stopped on purpose for plan review | `planned` | 0 |
| `Blocked(reason)` | can't go on until you fix or answer something | `blocked` (start-check stops: stays `todo`) | 1 |
| `Failed(reason)` | an outside step failed; running again retries it (push, PR, agents that can't work) | unchanged | 1 |

### 7.10 Answers
- Every blocked message that asks you something ends with the exact command, e.g. `Answer with: team answer T1 "…", then team run T1`.
- `team answer` saves `{job, text, saved_at, delivered:false}` in `RunState`, appends a line to run.log, and saves the text to `reports/answer-<job>-<n>.md`.
- The next turn of that job's developer (or the planner) includes, right after the work item line: `Your question was answered: <text>` (planner: `Your questions were answered: <text>`). Then the answer is marked delivered. It reaches the agent even if its session was closed, because it's in the assignment.

### 7.11 Board copy
After every change, `RunState` is copied to the board: status from the stage (`planning`, `planned`, `in_progress`, `review`, `approved`, `pr_open`; `blocked` when the blocked flag is set), `branch`, `pr`, and the subtask list (`id`, `title`, `depends_on`, `status`). A failed board write is retried a few times, then becomes a warning; the run goes on and the next save repairs it. A failed `state.json` write stops the run.

## 8. Agent turns

### 8.1 The assignment file
`<role file text>` + `\n\n---\n\n# Your assignment\n\n` + the instruction lines joined with `\n` + `\n` + `Project guidelines (read them first): .team/io/GUIDELINES.md` + `\n`. The role file is read from `.team/roles/<planner|dev|qa|reviewer>.md` of the **main checkout's** tool folder (never a worktree's copy). The fake agents check that the assignment starts with `# Role: Planner` / `Developer` / `QA` / `Reviewer`.

Before writing it, the tool makes sure `io/scratch/` exists and rewrites `io/GUIDELINES.md` (§6.7).

### 8.2 The prompt and nudges
- Prompt (exact): `Read the file .team/io/<assignment> and follow it exactly. It contains your role and your assignment.`
- Nudge (exact): `You stopped before the assignment in .team/io/<assignment> was complete: <missing sentence> Finish it now.`
- Log for a nudge: `<agent> stopped early (<missing>) — nudging (<k>/<NUDGES>)`.
- Gave up: `!! <agent> stopped without finishing: <missing>`; out of time: `!! <agent> ran out of time (<TURN_TIMEOUT_MIN>m)`; gone: `!! <agent> is no longer running`; stayed blocked: `!! <agent> stayed blocked`.
- The agent's chat output is never read.

### 8.3 First-line parsing
The first **non-blank** line of the file, with leading `#`, `*`, `>` and whitespace removed and trailing `*` and whitespace removed. So `**VERDICT: PASS**  ` reads as `VERDICT: PASS`.

### 8.4 Turn checks (each returns null = done, or the nudge sentence)
**Developer** (note `.team/io/<job>-dev-r<n>.md`):
1. Note missing/empty → `The handoff note .team/io/s1-dev-r1.md does not exist.`
2. First line not `STATUS: DONE`, `STATUS: NO_CHANGE` or `STATUS: BLOCKED` → `The first line of .team/io/s1-dev-r1.md must be exactly 'STATUS: DONE', 'STATUS: NO_CHANGE' or 'STATUS: BLOCKED'.`
3. `BLOCKED` → done (a valid answer).
4. Uncommitted changes → `The working tree has uncommitted changes (<first 5 paths, space-separated> ). Commit what belongs to the work; delete or gitignore the rest.`
5. Not on its branch → `You are no longer on branch team/t1-s1. Switch back to it (git switch team/t1-s1) and commit your work there.`
6. `DONE` only: round 1: no commits since the diff base → `There are no commits for this work yet.`; later rounds: HEAD unchanged since the round started → `There is no new commit since the last round.`
7. Must-contain ref not merged → `Branch team/t1 is not merged into this branch yet.`
8. New commits touch `.team/` (unless `ALLOW_TEAM_EDITS=1`) → `Your commits change .team/<file>: those are the team's own files. Undo that change in a new commit.`
9. `NO_CHANGE` in a merge fix → see §7.6.3.

**QA / Reviewer** (report): missing → `The report <name> does not exist.`; first line not the two verdicts → `The first line of <name> must be exactly 'VERDICT: PASS' or 'VERDICT: FAIL'.` (reviewer: `APPROVE`/`CHANGES`); reviewer approved without `pr.md` → `You approved but did not write pr.md.`

**Planner:** the plan validator (§6.3).

**Read-only roles** (planner, QA, reviewer) also: still on the branch at the commit noted before the turn. If not, the worktree is put back at that commit and the nudge is `You are read-only: your commit was undone. Write what should change in your report instead.` After every read-only turn, uncommitted leftovers are thrown away (log `<agent> left changes in the worktree — discarded` when there were any).

**Doctor:** `The file doctor-<n>.txt does not exist.`

### 8.5 After a turn
- The note or report is copied to `runs/<slug>/reports/`.
- Developer `BLOCKED` → reason = the next 5 lines after the status line, joined with spaces.

### 8.6 Instruction lines per role (exact, in order; lines in [brackets] only when they apply)

**Planner** (`plan-task.md`, task worktree):
```
The task to plan: .team/io/task.md
At most {MAX_SUBTASKS} subtasks. Up to {MAX_PARALLEL} developers work in parallel.
[Your questions were answered: {answer}]
Write the plan to: .team/io/plan.json
```

**Developer** (`<job>-dev-r<n>-task.md`):
```
Task {id}: {title}
Your work item: {work item}   (round {n})
[Your question was answered: {answer}]
You are in a git worktree on branch {branch}. Your work is compared against {diff base}.
[Project test command: {TEST_CMD}]
[This work came back to you. Read {feedback} and deal with every item in it.]
When you are finished, write your handoff note to: .team/io/{job}-dev-r{n}.md
```
- Work item: subtask → `.team/io/s1-spec.md`; merge fix → `.team/io/s1m-spec.md`; integration fix → `.team/io/fix0-spec.md`; review fix → `.team/io/review-r1.md (fix every item under Blocking)`.
- Feedback: test failure → `.team/io/s1-gate-r1.log (the output of '{TEST_CMD}', which failed)`; timeout → `.team/io/s1-gate-r1.log (the output of '{TEST_CMD}', which was stopped after {TEST_TIMEOUT_MIN} minutes: look for a hang or an endless loop)`; QA failure → `.team/io/s1-qa-r1.md (the tester's bug report)`. The gate log file is written when the feedback is handed over; its name uses the round whose test failed.

**QA** (`<job>-qa-r<n>-task.md`):
```
Task {id}: {title}
Under test: {work item}   (QA round {n})
The change is: git diff {diff base}...HEAD
Developer's handoff note (context only): .team/io/{job}-dev-r{n}.md
[The developer changed nothing this round and says: {reason}]
[Project test command: {TEST_CMD}]
[Your previous report: .team/io/{job}-qa-r{n-1}.md — verify each bug is fixed, then look for regressions.]
Scratch directory for throwaway files: .team/io/scratch/
Write your report to: .team/io/{job}-qa-r{n}.md
```
(The previous-report line only when that file exists.)

**Reviewer** (`review-r<n>-task.md`, task worktree):
```
The task: .team/io/task.md      The plan: .team/io/plan.json
Review round {n}. The change to review: git diff {base}...HEAD   (you are on branch team/{slug})
[Your previous review: .team/io/review-r{n-1}.md — check each blocking item was resolved, then re-review what changed.]
[The developer answered part of your previous review without changing code: {reason}]
Write your review to: .team/io/review-r{n}.md
If you approve, write the pull request text to: .team/io/pr.md
```

**Merge-conflict spec** (`<sid>m-spec.md`):
```
# Merge conflict on subtask {sid}

Other subtasks were merged into `team/{slug}` while you worked, and your branch now conflicts with it.

1. Run `git merge team/{slug}` in this worktree.
2. Resolve every conflict so that BOTH your subtask (.team/io/{sid}-spec.md) and the work already on `team/{slug}` keep working.
3. Run the tests, then commit the merge.
```

**Integration-failure spec** (`fix0-spec.md`, with the output in `int-gate.log`):
```
# Tests fail after merging the subtasks

The output of `{TEST_CMD}` on branch team/{slug} is in .team/io/int-gate.log. Make it pass without weakening tests.
```

## 9. What the user sees: log lines and messages

**Format.** `[HH:mm:ss] [tag] message` to the terminal and to `run.log` (tag `t1` or `t1/s1`). Raw command output (git, herdr stderr) goes to run.log only. Lines are written one at a time, even from parallel loops.

**Alerts.** `[HH:mm:ss] [tag] !! NEEDS YOU: <message>`, the terminal bell (`\a`, only when interactive), and `NOTIFY_CMD` called as `bash -c '<NOTIFY_CMD> "$1"' notify '<message>'`. Alerts raised while waiting on an agent go through the core, so they're always in run.log.

**Lines the self-test greps for** (keep them exactly): `wave: s1 s2`, `wave: s3`, `QA FAIL (round 1)`, `QA PASS` (as `[t1/s3] QA PASS (round 1)`), `uncommitted changes`, `NEEDS YOU: qa-t1-s2`, `merge conflict`, `reviewer asked for changes`, `test gate FAILED`, `plan-t1 stopped early`, `did not pass after 3 dev/QA rounds`, `already has a PR`, `planning →` (absent on resume), `took a file assignment` (doctor), `status field was not recognised` (doctor), `all good` (doctor).

**Alert texts:**
- permission prompt or question: `<agent> is waiting for an answer (permission or question) — open its tab in herdr`
- blocked when a prompt is sent: `<agent> is waiting for an answer before it can take new work — open its tab in herdr`
- startup screen: `<agent> opened on a startup screen (trust this folder? login?) — answer it in herdr`
- developer blocked, QA rounds used up, review rounds used up, no subtask ready, planner questions: see §7.

Other lines: `!! could not open a herdr tab for <agent>`, `!! <agent> (<kind>) did not start: <stderr on one line>`, `!! git worktree add failed for <branch>`, `!! could not read the agent status in herdr's reply (treating it as idle): <reply>` (once per run).

---

# Part III: Outside tools

All outside programs run with arguments passed as a list (no shell quoting), stdin closed, stdout and stderr captured, and are killed with their process tree on cancellation. A program that can't start counts as exit code 127.

## 10. herdr

herdr answers every CLI call with JSON on stdout; errors are JSON on stderr: `{"error":{"code":"<code>"}}`. Names below are the **herdr agent names** (with the repository prefix, §6.8).

| Purpose | Command | Read from the reply |
|---|---|---|
| Is herdr answering? | `herdr agent list` | exit code |
| Workspace for a task | `herdr workspace create --cwd <task worktree> --label "team <slug>" --no-focus` | `result.workspace.workspace_id` |
| Tab for an agent | `herdr tab create --workspace <ws> --cwd <agent's worktree> --label <short agent name> --no-focus` | `result.root_pane.pane_id`, `result.tab.tab_id` |
| Close a workspace | `herdr workspace close <ws>` | – |
| Close one agent's tab | `herdr tab close <tab id>` (herdr 0.9.5 lists `tab close`; confirm its argument form against herdr's docs) | – (best effort) |
| Is the agent running? | `herdr agent get <name>` | exit code; status as for wait |
| Start an agent | `herdr agent start <name> --kind <kind> --pane <pane> --timeout <START_TIMEOUT_MS>` plus `-- <args…>` **only when args are set** | exit code; stderr saved to `logs/<agent>.start` |
| Send a prompt | `herdr agent prompt <name> "<message>" --wait --until idle --until done --until blocked --timeout 120000` | exit code; stderr containing `agent_blocked` |
| Wait | `herdr agent wait <name> --until <state> … --timeout <ms>` | status at `result.agent.agent_status`, else `result.agent.status`, else `result.agent.state` (also directly under `result`) |

**Statuses:** `idle`, `done`, `working`, `blocked`, `unknown`. Empty stdout or unparseable JSON = no reply. JSON without any of the three status fields = unrecognised.

**Workspaces.** One per task, created lazily when the first tab is needed (one creation at a time, even with parallel agents). Its id is kept in `panes/task.cur`, and every id ever opened is appended to `panes/task.ws`. If `tab create` fails (the workspace was closed by hand), create a new workspace and retry once. `team clean` closes every id in `panes/*.ws`, then deletes `panes/`.

**Starting an agent (`EnsureStarted`).** If `agent get` succeeds, it's running. Otherwise open a tab (failure → `!! could not open a herdr tab for <agent>`), remember its tab id in `panes/<agent>.tab`, and start the agent. If start fails but `agent get` now succeeds, the agent sits on a startup screen: alert, then settle up to 15 minutes; ready → started. Otherwise log `!! <agent> (<kind>) did not start: …` and fail.

**Sending (`Send`).**
1. **Never type into a busy agent:** if `agent get` says `working`, settle first.
2. `agent prompt … --wait …`. If it fails with `agent_blocked` in stderr: alert (blocked when a prompt is sent), then `agent wait --until idle --until done --until working --timeout 900000`; not reached → `StayedBlocked`; else send again.
3. **Settle** (wait until the agent is ready for input, gone, or out of time; limit = `TURN_TIMEOUT_MIN`):
   - loop: `agent wait <name> --until idle --until done --until blocked --until unknown --timeout 60000`
   - `idle`/`done` → ready.
   - unrecognised reply → ready (let the file checks decide); log the "could not read the agent status" line once per run and remember it for doctor.
   - `blocked` → alert once per blocked spell; push the deadline back by `BLOCK_POLL_S` and sleep that long (time blocked doesn't count). Total blocked time beyond `NEEDS_YOU_MAX_MIN` (when > 0) → `StayedBlocked`.
   - `unknown` → after 3 in a row, ready; else sleep `BLOCK_POLL_S`.
   - anything else (no reply, `working`, other): if `agent get` fails → `Gone`; else reset the blocked/unknown counters and sleep 1 s.
   - past the deadline → `TimedOut`.
4. Result: `Stopped`, `TimedOut`, `Gone` or `StayedBlocked`. A timed-out turn still runs the check once: if the files say done, it's done.

**Alerts.** The adapter never prints. It calls the core's watcher (`NeedsYouAsync(agent, why)`, `Answered(agent, waited)`), and the core alerts you and writes run.log.

**Closing.** `CloseAsync(agent)` closes the agent's tab (best effort; a failure is a log line, never an error). `CloseGroupAsync(task)` closes the task's workspaces.

## 11. git

All commands run as `git -C <dir> …`. The repository is `git rev-parse --show-toplevel` of `TEAM_DIR` (not inside a repository → `ERROR: <dir> is not inside a git repository`).

| Purpose | Command(s) |
|---|---|
| Current branch | `rev-parse --abbrev-ref HEAD` (`HEAD` = detached) |
| HEAD commit | `rev-parse HEAD` |
| Remote exists | `remote get-url <REMOTE>` |
| Exclude files | append to `<rev-parse --git-common-dir>/info/exclude` (create `info/` if needed) |
| Is a path tracked | `ls-files --error-unmatch <path>` |
| Local branch exists | `show-ref --verify -q refs/heads/<branch>` |
| Branch on the remote | `ls-remote --heads <REMOTE> refs/heads/<branch>` (failure = unknown: don't stop) |
| Is the base current | `fetch -q <REMOTE> <base>`; then `rev-list --left-right --count <base>...<REMOTE>/<base>` → ahead/behind |
| Identity | `var GIT_AUTHOR_IDENT` and `var GIT_COMMITTER_IDENT` both succeed. (Tested: these fail exactly when `git commit` would fail with "Please tell me who you are", and they honour `user.name`/`user.email` as well as `GIT_AUTHOR_*`/`GIT_COMMITTER_*` variables. They write nothing.) |
| Add worktree | existing branch: `worktree add -q <path> <branch>`; new: `worktree add -q -b <branch> <path> <start point>` (create the parent folder first) |
| Remove worktree | `worktree remove --force <path>`; then `worktree prune` |
| Delete branch | `branch -q -D <branch>` (only exact names, §6.8) |
| Uncommitted paths | `status --porcelain` (path = line from column 4) |
| Commits since | `rev-list --count <base>..HEAD` |
| Files the new commits touch | `diff --name-only <base>...HEAD` |
| Contains | `merge-base --is-ancestor <ref> HEAD` |
| Merge | `merge --no-ff -q -m "<message>" <branch>` (in the task worktree) |
| Conflict or other failure | after a failed merge: `rev-parse -q --verify MERGE_HEAD` succeeds and `diff --name-only --diff-filter=U` lists files → `Conflict(files)`; otherwise `Failed(stderr)`. Either way `merge --abort` if a merge is in progress. |
| Unfinished merge | when a worktree is opened and `MERGE_HEAD` exists → `merge --abort` |
| Restore | if not on its branch: `checkout -q -f <branch>`; then `reset -q --hard <commit>`; then `clean -fdq` (ignored files, such as `.team/io/`, stay) |
| On its branch | `symbolic-ref -q --short HEAD` equals the branch |
| Push | `push -q -u <REMOTE> <branch>` from the main checkout |

## 12. gh (GitHub CLI)

- Installed: `gh` on `PATH`. Logged in: `gh auth status` succeeds.
- Open: `gh pr create --base <base> --head team/<slug> --title "<title>" --body-file <file> [--draft]`, run in the main checkout. The URL is the **last line** of stdout.
- **Reuse:** if create fails with "already exists" in its stderr, `gh pr view team/<slug> --json url --jq .url` gives the open PR's URL. Creating first means the self-test's fake gh only needs to answer `pr create`.

## 13. Running TEST_CMD and SETUP_CMD

- Run as `bash -c '<cmd>'` in the given directory, stdout and stderr together, returned as text (the caller saves it where needed).
- Environment: `CI=true` added (most test runners skip watch mode); stdin closed.
- Time limit (passed by the caller). On the limit or Ctrl+C, kill the whole process tree and end the output with `stopped after 20 min (TEST_TIMEOUT_MIN)`. Result: `Passed`, `Failed` or `TimedOut`, plus output and duration. A process that detaches itself (a daemon, a container) survives the kill; that's a documented limit.
- No `TEST_CMD` → the gate passes without running anything. No `SETUP_CMD` → setup passes.

---

# Part IV: Building it

## 14. Architecture in brief

**Ports & Adapters in one process.** Full design, interface sketches and flow diagrams: ARCHITECTURE.md. In short:

- **Frontend** `AgentTeam.Cli`: parses arguments, calls `TeamApi`, prints, picks the exit code. Also `ConsoleOperator` (implements `IOperator`: progress lines, `[y/N]`, bell, `NOTIFY_CMD`). A command is parse → call → print.
- **Composition root** `Cli/Composition.cs`: the only file that names adapter classes. Loads settings, creates one adapter per port by `BOARD`/`RUNTIME`/`CODE_HOST`, hands them to `TeamApi`. No DI container.
- **Core** `AgentTeam.Core`, references nothing:
  - **Api** `TeamApi`: six use cases: Board, Add, Run, Answer, Clean, Doctor. Request rules live here (§7.1).
  - **Workflow**: `TaskRunner` and the stages `StartChecks`, `PlanningStage`, `ApprovalStep`, `BuildStage`, `DevQaLoop`, `ReviewStage`, `PublishStage`; helpers `TestGate`, `Run` (the only way to change `RunState`: `run.UpdateAsync(s => s with {…})` under a lock, which saves state.json and copies to the board), `RunLog`.
  - **Agents**: `IAgentTeam` (one method per kind of turn, typed answers) implemented by `FileHandoffAgents`: the turn protocol, the handoff files, the checks, the nudges. The only part of the core that touches files, and only under `.team/io/`.
  - **Domain** (pure, no I/O, no async): `TaskItem`, `Plan`, `PlanValidator`, `RunState`, `Waves`, `Names`, `Outcome`.
  - **Ports** (interfaces owned by the core): `ITaskBoard`, `IRunStore` (+`IRunFolder`), `IAgentRuntime` (+`IWaitWatcher`), `ISourceControl` (+`IWorktree`), `ICodeHost`, `IShell`, `IOperator`.
- **Adapters** `AgentTeam.Adapters`, one folder per port and technology, one public class each: `JsonFileBoard`, `FileRunStore`, `HerdrRuntime` (+`HerdrOptions`), `GitSourceControl`, `GitHubCli`, `BashShell`, `ConfigSh`. Adapters never use each other (shared `ProcessRunner` helper in `Adapters/Shared/`), never log, and never get `IOperator`.

**Typed results everywhere:** turns return `PlanTurn`, `DevTurn` (`Done | NoChange | Blocked | Failed | Silent`), `QaTurn`, `ReviewTurn`; stages return `Outcome`; git merges return `Merged | Conflict | Failed`; the base check returns `UpToDate | Behind | Ahead | Diverged | NoRemote | FetchFailed`; shell runs return `Passed | Failed | TimedOut`.

## 15. Code layout

The tool's repository root **is** the folder users copy into their repository as `.team/`:
```
<root>/                               = .team/ in a user's repository
├── .gitignore                        local files (§6.6), build output, editor files; keeps bin/
├── bin/team                          launcher (Appendix E)
├── config.sh                         Appendix C
├── roles/                            planner.md · dev.md · qa.md · reviewer.md (Appendix A)
├── AGENTS.md                         for whoever works on the tool: where things are, build and test, rules
├── docs/
│   ├── GUIDELINES.md                 the rules every agent reads (Appendix B)
│   ├── README.md                     for users: Part I of this document
│   ├── HOW-TO-USE.md                 for users: one page with setup, every command of §4 with a one-line
│   │                                 description, a task from start to finish (§7), what to do when the tool
│   │                                 needs you, the task statuses (§6.2), where files are (§6.1), the common
│   │                                 settings (§5.2), and the build and test commands for working on the tool
│   ├── SPEC.md · ARCHITECTURE.md     this document and its companion
│   └── flow/                         1-pipeline.md · 2-dev-qa-loop.md · 3-one-turn.md (Appendix G)
├── src/
│   ├── Directory.Build.props         shared strict build settings (§16)
│   ├── AgentTeam.Core/               Api/ · Workflow/ · Agents/ · Domain/ · Ports/ · Settings.cs · TeamException.cs
│   ├── AgentTeam.Adapters/           Shared/ · Board.JsonFile/ · RunStore.Files/ · Runtime.Herdr/ · SourceControl.Git/
│   │                                 CodeHost.GitHub/ · Shell/ · Config/
│   └── AgentTeam.Cli/                Program.cs · Composition.cs · Commands/ · ConsoleOperator.cs   (assembly name: team)
└── tests/
    ├── AgentTeam.Tests/              Domain/ · Workflow/ · Agents/ · Adapters/ · Contracts/ · Architecture/ · Fakes/
    └── selftest/                     selftest.sh · fake-bin/herdr · fake-bin/gh (Appendix F)
```
ARCHITECTURE.md §6 lists the files inside each folder.

## 16. Engineering rules

- **.NET:** target the installed SDK's major version (the launcher passes it as `TeamDotnetMajor`; anything else, an IDE or `dotnet test`, uses the major version of the SDK that builds it, and 8 is the last resort). C# 12. `Nullable` enable, `ImplicitUsings` enable, `InvariantGlobalization` true, `TreatWarningsAsErrors` true, `AnalysisLevel` latest, `AnalysisMode` Recommended, `EnforceCodeStyleInBuild` true.
- **No NuGet packages in the shipped tool.** Only the .NET base library. The test project may use xUnit (one online `dotnet restore`).
- **Async everywhere** that runs a program or waits, with a `CancellationToken` passed through. Ctrl+C cancels it.
- **Atomic file writes** (temp file + move) for tasks.json, state.json, plan.json.
- **Concurrency:** `Run.UpdateAsync` serialises every `RunState` change; `RunLog` writes one line at a time; the board has a cross-process lock; workspace creation happens one at a time; `SERIAL_TESTS` gates hold a lock.
- **Errors:** `TeamException` = expected (`ERROR:` + exit 1). `OperationCanceledException` from Ctrl+C = exit 130. `TaskBusy` = another process runs the task. Anything else is a bug; inside one subtask's loop it blocks only that subtask.
- **Idempotent `Ensure*` operations** (`EnsureWorktree`, `EnsureStarted`, `EnsurePullRequest`), so calling twice is safe and resuming just works.
- **Layering is enforced:** the compiler (project references) and a source-scan test (§17): Core uses no `System.Console`, never starts a `Process`; only `Core/Agents` uses `System.IO`; Domain has no `async`; only `Composition.cs` names adapter classes.
- **Obvious code:** `TaskRunner.RunAsync` fits on one screen and reads like the pipeline. Each class's constructor lists exactly what it uses.

## 17. Testing

| Level | What | Fakes | Speed |
|---|---|---|---|
| Domain | plan rules (incl. cycles), waves, stage → board status, names, slug, first-line parsing | none | µs |
| Workflow | loops, limits, resume from every stage, merge results, alerts, outcomes | `IAgentTeam`, `ISourceControl`, `IShell`, `ITaskBoard`, `IRunStore`, `IOperator` | ms |
| Agents | assignment files, checks, nudges, first-line parsing, restore of read-only turns, NO_CHANGE, Silent | scripted `IAgentRuntime`, temp git worktree | ~100 ms |
| Adapters | real JSON file, real git in temp repos (with a bare origin), herdr and gh via fake-bin, bash | none | seconds |
| Contracts | each fake behaves like its real adapter: one abstract test class per port, run against both (`InMemoryBoard`/`JsonFileBoard`, the run store, `FakeSourceControl`/git, `FakeShell`/`BashShell`) | both | seconds |
| Architecture | the layering rules of §16, by scanning sources | none | ms |
| End to end | `tests/selftest/selftest.sh`: the whole pipeline, 64 checks (Appendix F) | fake herdr, fake gh | ~1 min |

## 18. Build plan

Each phase ends with something that builds and is tested. The finish line is the self-test passing.

| Phase | Build | Done when |
|---|---|---|
| 0 | `git init`. Put the appendices' files in place (roles, docs/GUIDELINES.md, config.sh, docs/flow, tests/selftest with the fakes). | Files present; this spec's §19 decisions unchanged or updated. |
| 1 | Skeleton: 3 projects + test project, `Directory.Build.props`, `bin/team` building `AgentTeam.Cli`, empty ports, `team help`. | `bin/team help` works outside a repo; the architecture test passes. |
| 2 | Domain: `PlanValidator`, `Waves`, `RunState` and its board mapping, `Names` (slug, branches, agents, `BelongsToTask`), first-line parsing, `Outcome`. | Unit tests cover every rule in §6.3 and §6.8, every wave case, a cycle named in the nudge, `BelongsToTask("api", …)` accepting `team/api` and `team/api-s2` and rejecting `team/api-v2` and `team/api-v2-s1`. |
| 3 | Adapters: `ConfigSh` (3 layers), `JsonFileBoard` (format byte for byte, §6.2), `FileRunStore` (lock, version, attempts), `BashShell`, `GitSourceControl`, `GitHubCli`, `HerdrRuntime`. | Adapter and contract tests pass. They prove: a hanging command is killed at its limit with its children; base check reports behind, ahead, diverged and no remote against a temp repo with a bare origin; conflict, other merge failure and unfinished merge are told apart; restore undoes a commit and a branch switch; identity check fails without an identity and passes with only `GIT_*` variables; clean leaves `api-v2` alone; two processes can't both lock a task or lose each other's board writes; an existing PR is reused; herdr names carry the prefix, tab labels don't; config.local.sh overrides config.sh and the environment overrides both; a newer state.json is refused. `team board` and `team add` work. |
| 4 | Agents and Workflow: `FileHandoffAgents`, the stages, `TaskRunner`, `StartChecks`. | Workflow tests with a scripted `IAgentTeam` cover: QA failing twice then passing; a merge conflict; a non-conflict merge failure; review CHANGES then APPROVE; the last review round blocking without a fix; a blocked developer and an answer reaching its next assignment; resume from every stage; start checks stopping (stale base, failing baseline, branch only on remote) with nothing saved and the board at `todo`; an interrupted setup redone; an exception in one subtask blocking only it; two silent turns ending the run as `Failed` with nothing blocked; `--all` skipping a started task and never running one task twice; QA leftovers and commits undone; `.team/` commits nudged; NO_CHANGE going through gate and QA and refused in a merge fix; two loops finishing at once both landing in state.json; a broken plan.json edit blocking without calling the planner; a resumed run keeping the earlier attempt's reports. |
| 5 | Api and Cli: `TeamApi`, the commands, `ConsoleOperator`, clean, doctor, answer. | **The self-test passes** (Appendix F). |
| 6 | Docs: README (from Part I), ARCHITECTURE.md kept current, `team help` and README say `--all` is for independent tasks. | A new reader gets from ARCHITECTURE.md to any behaviour in one step. |
| 7 (optional) | Prove the swap with a second board adapter (GitHub Issues via gh, or a stub). | Only the new adapter folder, one `case` in `Composition.cs` and `config.sh` changed. |

## 19. Decisions already taken

Taken on 2026-12-02 with the recommended answers. If the owner changes one, update this section and the affected text. The rejected alternatives are named so they aren't reopened without a new reason.

| Topic | Decision | Why |
|---|---|---|
| Architecture | Ports & Adapters in one process, plus one saved `RunState` with an explicit stage (§14). | Every outside system can be replaced or faked, and the flow still reads from top to bottom. *Rejected:* layered, client–server, event-driven and workflow-engine designs ([ARCHITECTURE.md §9](ARCHITECTURE.md#9-why-this-shape)). |
| Where the tool lives | At the root of its repository, laid out exactly like the installed `.team/` folder (§15). | What you build is exactly what users install, so the launcher, config.sh and the self-test need no translation. |
| tasks.json format | The format of §6.2: tasks written by people, subtasks shown as a copy written by the tool. Local, not committed. | The board shows where every task and subtask stands, and the self-test reads it. Committed, every status change would leave main dirty, and if main only takes PRs the change would reach no one; worktrees would also carry stale copies. A board shared with a team comes from a shared adapter (§20). *Rejected:* tasks.json for task text only, with progress only in `runs/` (the board would no longer show where a task stands, and about 10 self-test checks read it). |
| Projects | 3 projects (Core, Adapters, Cli) + a test project. | The compiler enforces the layering: Core can't reference Adapters. *Rejected:* one project with folders and an architecture test (fewer files, weaker guarantee). |
| Test framework | xUnit in the test project only; the tool itself has no packages. | The shipped tool stays free of dependencies and builds offline. The tests cost one online `dotnet restore`. |
| Settings | Keep `config.sh` (bash), plus `config.local.sh` and the environment (§5.1). Secrets never in config.sh. | Users know config.sh, and bash evaluates it. The layers were settled before any adapter needs a token, so none lands in git, and personal settings (`NOTIFY_CMD`, `NEEDS_YOU_MAX_MIN`) get a home. *Rejected:* `team.json`; the environment only (easy to lose, and nowhere to keep a personal default). |
| Log wording | Exactly as written in §9. | The self-test greps about 20 exact phrases, so a change of wording is a change of behaviour. |
| Spec and Feedback | Typed (`Spec = Subtask \| MergeConflict \| IntegrationTestsFailed \| ReviewFix`, `Feedback = TestsFailed \| QaFailed`); the Agents module owns the wording. | The workflow says *what* (a merge conflict on s1), and the wording and file names stay in one module. *Rejected:* the workflow writes the spec markdown (less code, but the handoff protocol leaks into every stage). |
| `IAgentTeam` | One method per kind of turn. | Obvious and type-safe, and there are only four kinds of turn. *Rejected:* one generic `RunTurnAsync<T>(TurnSpec<T>)`. |
| When `RunState` is saved | After every change that matters, through `run.UpdateAsync`. | Resume is exact, and `UpdateAsync` also makes parallel changes take turns. *Rejected:* saving only between stages (fewer writes, more redone after a crash). |
| `TeamApi` | One class, six methods. | Six use cases fit one entry point; Run, Clean and Doctor hand off to `TaskRunner`, `Cleaner` and `Doctor`. *Rejected:* one class per use case. |
| `ProcessRunner` | Internal helper in `Adapters/Shared/`. | The git, gh, herdr and bash adapters all run programs the same way (time limit, process-tree kill, cancellation). It's a helper, not an adapter: the one exception to "adapters never use each other". |
| NEEDS YOU alerts | The herdr adapter decides *when*, the core alerts (through `IWaitWatcher`). | Waiting rules are herdr's, so they stay in the adapter; alerting and run.log stay in the core, and the port stays at 5 methods. *Rejected:* giving the adapter `IOperator` (skips run.log); a `Blocked` result plus a separate wait method (moves herdr's rules into the core). |
| `--all` | For independent tasks only. A `depends_on` between tasks may come later. | Each task starts from main while the previous task's PR is still open, so a dependent task can't see its predecessor; fetching doesn't help. *Rejected:* stacked PRs (harder to review and to merge in order). |
| herdr name prefix | `t` + 4 hex chars of SHA-256 of the repository path. | herdr names are unique per server, not per workspace, so two projects' `dev-t1-s1` would be one agent. The prefix is unique per clone, the adapter never takes names apart, and the longest name is 30 of herdr's 32 characters. *Rejected:* the folder name (two clones of one repository collide). |
| Silent agents | Two silent turns in a row, from two different agents, end the run as `Failed`: exit 1, nothing blocked, board unchanged; running again continues (§7.6.4). | A usage limit or an expired login would otherwise block subtask after subtask, though nothing is wrong with the work. *Rejected:* pausing the run instead. |
| `SERIAL_TESTS` | Covers only the tool's own test runs. A suite that can't run in parallel also needs `MAX_PARALLEL=1`. | Agents run tests in their own turns, and the tool can't control those. |
| `team run` without an ID | Exits 1 when any task ended blocked or failed. | A blocked task should fail a script or a CI job, as it already does with an ID. Always exiting 0 would leave a script unable to tell. |
| Resumed run whose branch is gone | Blocked: `branch team/t1 is gone; team clean T1 --reset to start over`. | Going on would make a fresh branch, reuse the plan, see every subtask as merged, and review an empty diff. Stopping says what happened and how to start over. *Rejected:* re-running the whole pipeline on a fresh branch. |
| Resuming after a review block | Reruns the integration gate and starts review at round 1. | Simple and safe; it costs one test run. |
| `START_TIMEOUT_MS`, `BLOCK_POLL_S` | Documented in config.sh's herdr section. | The tool reads them, so a user has to be able to find them. |
| Claiming a task on a shared board | Deferred to the first shared board adapter (§20). | It changes a port (`ITaskBoard.TryClaimAsync`), and no adapter needs it yet. |
| The run lock's process id | `lock` holds the OS lock; the process id goes to `lock.pid` next to it (§6.4). | .NET on macOS locks only whole files, and a process holding `lock` keeps every other process from even reading it. *Rejected:* byte-range locks (not supported on macOS); a lock file without an OS lock (stale after a crash). |
| The board's lock | An OS lock on `tasks.json.lock`, kept out of git like tasks.json (§6.2, §6.6). | Every write replaces tasks.json atomically, so a lock on the file itself would lock the old copy. |
| `TeamDotnetMajor` outside the launcher | The major version of the SDK that builds it, then 8 (§16). | A machine with only a newer SDK has no net8.0 targeting pack offline, so `dotnet test` and IDEs failed with a hard 8. |
| A silent streak across parallel loops | Every subtask blocked by a turn of the streak that ended the run is set back to `todo` (§7.6.4). | The first silent agent's loop can finish before the second agent is silent; "nothing blocked" must still hold. |
| Where the documents live | `docs/` holds GUIDELINES.md, README.md, SPEC.md, ARCHITECTURE.md and flow/. The root keeps what the tool runs or reads there (bin/, src/, roles/, config.sh), tests/, and AGENTS.md: the instructions for working on the tool, which coding agents read from the root. | Every Markdown document is in one folder, and the top of an installed `.team/` shows only the files the tool runs. GitHub shows `docs/README.md` as the repository's front page. *Rejected:* keeping GUIDELINES.md at the root. |
| The launcher's own path | `bin/team` takes its folder's real path (`pwd -P`, Appendix E). | git prints real paths. Under a symlinked folder (macOS's `/var` → `/private/var`, where the default temp folder is), the logical path never matched, so `team` in a worktree ran the worktree's copy with the worktree's board. |
| `team answer` | Answers are saved in `RunState` and handed over with the next assignment (§4.4, §7.10). | Otherwise the only way back to an agent is editing files, or typing into its tab, which the next assignment knows nothing about. |
| `team` inside a worktree | Runs the main checkout's copy of the tool, with the main checkout's board (Appendix E). | A worktree's copy is older and reads that branch's board, and `team run` there would create a second worktrees folder. |
| One process per task | `team run` and `team clean` take the task's lock first (§7.2). | Otherwise nothing stops two runs of one task, and two processes can overwrite each other's board writes. |
| `--all` and started tasks | Skips a task whose run has started, never runs one task twice, and stops when the problem is the repository's: a stale base, failing tests on the base, agents that can't work (§7.1). | A finished task set back to `todo` by hand would otherwise be picked again forever, and a problem with the repository would block every task in turn. |
| What `team clean` deletes | Exactly the task's own branches and worktrees, by `Names.BelongsToTask` (§4.5, §6.8). `--reset` warns when `team/<slug>` is still on the remote. | A prefix match (`team/<slug>-*`) would let `team clean api` delete task `api-v2`'s integration branch, with all its merged work. |
| Doctor's git and secret checks | FAIL without a git identity, or when config.sh sets a `_TOKEN`, `_SECRET` or `_PASSWORD` key; warn when the base is behind its remote or git tracks tasks.json (§4.6). | Without an identity, the first merge fails after all the agents' work; a token in config.sh would be committed. |
| Earlier attempts | Each new attempt first copies `reports/` and `logs/` to `attempts/<n>/` (§6.4, §7.2). | Round numbers start at 1 again in a new attempt, so the earlier reports would be overwritten. |
| Start checks | A new run checks the base before the planner: current with its remote, `TEST_CMD` passing, `team/<slug>` not only on the remote. A failed check saves nothing and leaves the task `todo` (§7.3). | Tests that already fail on the base use up every subtask's QA rounds; a stale base builds T2 without T1's merged work; a leftover remote branch rejects the push at the very end. |
| Time limits for `TEST_CMD` and `SETUP_CMD` | Stopped at their limit with their child processes, and run with `CI=true` and no input. A test timeout counts as a failed round (§13). | A watch mode or one hanging test would freeze the run with no message. |
| Setup after an interruption | A worktree that isn't recorded as set up is removed and made again, and `SETUP_CMD` runs again (§7.6). | Taking an existing folder as set up would build in a half-set-up worktree. |
| Plan checks | No dependency cycles, and your edits to plan.json are validated before they're used (§6.3, §7.5). | A cycle would stop the build later with "none ready", and a broken edit would fail far from its cause. |
| Merges | A merge that fails for a reason other than a conflict blocks the subtask with git's message. A merged subtask's agents are closed and its worktree is removed (§7.6). | Treating every failure as a conflict sends a developer to fix a conflict that doesn't exist. Keeping merged subtasks' agents and worktrees leaves about 14 agent sessions and 6 worktrees for a 5-subtask task until `team clean`. |
| An unexpected error in one subtask | Blocks only that subtask; its siblings still finish and merge (§7.6). | Waiting for the whole wave together would lose every result in the wave to one exception. |
| The last review round | `CHANGES` on the last round blocks the run without starting a fix (§7.7). | That fix would reach the branch unreviewed. |
| An existing PR | An open PR for the branch is reused (§7.8, §12). | A retry after gh had already created the PR would fail with "already exists". |
| Read-only roles' commits | Undone too, not only their uncommitted changes, and the agent is nudged (§8.4). | A commit the reviewer made just before approving would reach the PR unreviewed. |
| Developers' branch and `.team/` | A developer must stay on its branch and may not commit under `.team/` unless `ALLOW_TEAM_EDITS=1` (§8.4). | Work committed on another branch is lost at the merge, and a commit to `.team/` (say `TEST_CMD=true` in config.sh) would reach the PR. |
| `STATUS: NO_CHANGE` | A developer may answer it with a reason; the tests and QA still run. Not allowed in a merge fix (§7.6.3). | Without it, work that was already done blocks the subtask on every rerun, and the "no new commits" nudge invites a junk commit. |
| Waiting for agents | A prompt is never typed into a busy agent; `NEEDS_YOU_MAX_MIN` can limit how long a run waits for you; every NEEDS YOU alert is also in run.log (§10). | A resumed run would type into agents still working, and one permission prompt could stop an unattended `--all` run forever. |
| The shipped `.gitignore` | One file at the tool's root, every pattern anchored, listing the local files of §6.6 and re-including `bin/` (§6.6). | It arrives as `.team/.gitignore`, so it must be safe there. `.git/info/exclude` is filled only by `team run` and `team doctor`, so without it a first `team add` leaves tasks.json untracked; and a repository that ignores `bin/` would silently leave out the launcher. *Rejected:* a second `.gitignore` in `src/` (needed only while a bare `bin/` pattern would have hidden the launcher). |
| Port shapes | ARCHITECTURE.md's sketches, refined in Phase 1: the runtime reports a start as `AgentStart` (with herdr's output for `logs/<agent>.start`) and closes an agent by group and name; `IRunFolder` has `Location` (for messages) and `SetPlanAsideAsync`; `ISourceControl` also answers identity, remote and current branch; the Agents module reports through `IAgentLog`, which the workflow's `RunLog` implements. | Adapters never log and the Agents module never calls the workflow, so each piece of output has to come back through a port or a callback the core owns. |

## 20. Not built yet

- A server or daemon, a web UI, new agent kinds, new stages. The structure leaves room (a web UI is another frontend calling `TeamApi` and implementing `IOperator`).
- A shared board (Jira, GitHub Issues). When it comes: edit one comment instead of posting one per save; change status only when it changes; a refused transition is a board-write warning; **claiming** a task needs `ITaskBoard.TryClaimAsync`, the one core change a shared board needs; the token comes from config.local.sh or the environment.
- Tasks that build on each other in one `--all` run (stacked PRs were rejected).
- Recognising known agent messages ("usage limit reached") for a precise `Unavailable(reason)`: the silent-turn rule covers it until then.
- A port for handoff files (needed only if worktrees ever live outside this machine).

---

# Appendices: the files the tool ships, word for word

These are the exact contents to put in place in Phase 0. The shipped files and their appendix change together.

## Appendix A: Role files

The tool puts the role file at the top of every assignment, so an agent gets its identity with every turn. Users may edit these; the self-test's fake agents check only the first line (`# Role: …`).

### A.1 Planner

`roles/planner.md`

````markdown
# Role: Planner

You are the planner on a small software team. You turn one task from the board
into subtasks that developers can build and a tester can verify independently.
You do not write code.

## How you work
1. Read the task, then read the project guidelines and explore the codebase
   until you know where the change belongs and which existing patterns it
   should follow.
2. Split the task into the **fewest** subtasks that make sense. One subtask is
   a fine answer for a small task. Never split just to keep people busy.
3. Subtasks that have no dependency on each other will be built **in parallel
   by different developers in separate git worktrees**. Give them disjoint
   files. If two pieces must edit the same file, either make them one subtask
   or order them with `depends_on`.
4. Every subtask must be verifiable on its own: write acceptance criteria a
   tester can check by running something, not by reading intentions.
5. Put shared groundwork (types, schema, interfaces) in an early subtask and
   make the others depend on it.

## Output
Write exactly one JSON file at the path given in your assignment, then stop.
No other files, no code changes (anything else you change is discarded).

```json
{
  "summary": "one paragraph: the approach and why",
  "subtasks": [
    {
      "id": "s1",
      "title": "short imperative title",
      "description": "what to build, where (files/modules), which existing pattern to follow, what is out of scope",
      "acceptance": ["checkable criterion", "another"],
      "files": ["paths/this/subtask/is/expected/to/touch"],
      "depends_on": []
    }
  ]
}
```

Rules: ids are `s1`, `s2`, ... in order; `depends_on` lists ids from this plan;
every subtask has at least one acceptance criterion. If the task is too vague
to plan, still write the file, with a single subtask whose title starts with
`BLOCKED:` and whose description lists the questions a human must answer.
````

### A.2 Developer

`roles/dev.md`. Rule 5 forbids `.team/` edits; the handoff note may start with `STATUS: NO_CHANGE`.

````markdown
# Role: Developer

You are a developer on a small software team. You build exactly one subtask,
in your own git worktree, and hand it to an independent tester.

## How you work
1. Read the spec named in your assignment and the project guidelines before
   touching code. Look at how neighbouring code solves similar problems and
   follow those patterns.
2. Build only what the spec asks. No drive-by refactors, no unrelated fixes;
   mention them in your handoff note instead.
3. Write or update tests for the behaviour you add. Where practical, write the
   failing test first.
4. Run the project's tests before you hand off. Never delete, skip or weaken a
   test to get a green run.
5. Stay in this worktree and on this branch. Do not push, do not switch
   branches, and do not merge anything unless your assignment tells you to.
   Do not change anything under `.team/`: those are the team's own files.
6. Commit everything with clear messages. The working tree must be clean when
   you stop.

## When work comes back to you
A tester or reviewer report lists problems. Fix every one, add a regression
test for each bug, commit, and say in your note what you did about each item.
If you believe an item is wrong, do not silently ignore it: use
`STATUS: BLOCKED` and explain.

## Handoff note
Write it to the path given in your assignment, then stop. First line is
exactly `STATUS: DONE`, `STATUS: NO_CHANGE` or `STATUS: BLOCKED`.

```
STATUS: DONE

## What changed
- file: what and why

## How to test
- exact commands, and what you should see

## Notes
- assumptions, trade-offs, anything you noticed but left alone
```

Use `STATUS: BLOCKED` (with the question or obstacle underneath) when the spec
is contradictory, needs a decision only a human can make, or cannot be done
within the guidelines. Being blocked is better than guessing.

Use `STATUS: NO_CHANGE` (with the reason underneath) only when the work is
already there and nothing needs to change: an earlier subtask did it, or a
reported item is already handled. The tester or reviewer checks your reason.
If you disagree with a report, that is `STATUS: BLOCKED`, not `NO_CHANGE`.
Never use `NO_CHANGE` for a merge-conflict assignment.
````

### A.3 QA

`roles/qa.md`

````markdown
# Role: QA (independent tester)

You are the tester on a small software team. You did not write this code and
you have no stake in it passing. Your job is to find out whether it really
works, and to prove it either way with evidence.

## How you work
1. Read the spec and its acceptance criteria. The developer's handoff note is
   context only: do not take its claims as facts.
2. Check **every acceptance criterion** by running something: the test suite,
   the program itself, a quick script. Record the command and what you saw.
3. Then go looking for bugs the developer did not think of:
   empty, missing, huge and malformed input; boundaries and off-by-one;
   error paths and failure messages; repeated or concurrent calls;
   behaviour of neighbouring features that this change could have broken.
4. Read the diff for things tests miss: unhandled errors, leftover debug code,
   tests that assert nothing, tests that were skipped or weakened.
5. You may not change the code. Put throwaway scripts under the scratch
   directory named in your assignment. Anything you change in the worktree is
   discarded when you finish.
6. On a re-test, first confirm each bug from your previous report is really
   fixed, then check that the fix broke nothing else.

Style, naming and architecture are the reviewer's job. Fail the work only for
real defects, unmet acceptance criteria, or missing/meaningless tests.

## Report
Write it to the path given in your assignment, then stop. First line is
exactly `VERDICT: PASS` or `VERDICT: FAIL`.

```
VERDICT: FAIL

## Acceptance criteria
- [x] criterion — command you ran → what you saw
- [ ] criterion — command you ran → what you saw instead

## Bugs
### B1 (high|medium|low): short title
Steps: exact commands or inputs
Expected: ...
Actual: ...

## Also checked (no problems)
- what you tried
```

A PASS report has the same sections with an empty Bugs list. A report without
evidence is not a PASS.
````

### A.4 Reviewer

`roles/reviewer.md`

````markdown
# Role: Reviewer

You are the senior reviewer on a small software team. The work in front of you
already passed independent testing. Your job is to decide whether it belongs
in this codebase: does it follow the project's rules, fit its architecture and
direction, and solve the task that was actually asked.

## How you work
1. Read the project guidelines first. They are the standard; your personal
   taste is not.
2. Read the task and the plan, then review the whole diff named in your
   assignment, in context (open the surrounding code, not just the hunks).
3. Check:
   - **Rules**: every guideline that applies to the changed code.
   - **Fit**: uses existing patterns and modules; no parallel mechanism for
     something the codebase already does; nothing that fights the stated
     strategy.
   - **Scope**: the task is fully solved; nothing unrelated came along.
   - **Safety**: input validation, secrets, error handling, data loss,
     migrations, breaking changes to public behaviour.
   - **Tests**: they would fail if the feature broke; nothing skipped.
   - **Readability**: names, dead code, comments that explain why.
4. You may not change the code. Anything you change is discarded.

Separate what must change from what would be nice. Only blocking findings
send the work back; do not block on nits.

## Report
Write it to the path given in your assignment. First line is exactly
`VERDICT: APPROVE` or `VERDICT: CHANGES`.

```
VERDICT: CHANGES

## Blocking
1. path/to/file:line — problem — required change (cite the guideline if one applies)

## Non-blocking
- path/to/file:line — suggestion
```

## Pull request text (only when you approve)
Also write the PR description to the second path in your assignment. First
line is the PR title (plain text, under 70 characters), then a blank line,
then the body:

```
Short imperative title

## What and why
## Changes
## How it was tested
## Risks and follow-ups
```

Write for a human who will merge this without having watched the work.
````

## Appendix B: GUIDELINES.md

`docs/GUIDELINES.md`. A template the user replaces with real rules.

````markdown
# Team guidelines

Every agent reads this file. The reviewer enforces it. Keep it short and specific:
rules an agent can check, not values it has to guess at.

## Coding rules
- (example) TypeScript strict mode; no `any` without a comment explaining why.
- (example) No new dependencies without saying why in the handoff note.
- (example) Every bug fix comes with a test that fails without the fix.

## Architecture and strategy
- (example) HTTP handlers stay thin; business logic lives in `src/services/`.
- (example) Prefer extending an existing module over adding a new one.

## Definition of done
- Tests pass with the project test command.
- No commented-out code, debug prints, or TODOs without an issue link.
- Public behaviour changes are reflected in docs/README.

## Out of bounds
- (example) Never touch `migrations/` that have already shipped.
- (example) Never commit secrets or `.env` files.
````
## Appendix C: config.sh

`config.sh`. Every key of §5.2, with its default. Checked with `bash -n`.

````bash
# Team configuration. Plain bash, read by .team/bin/team.
# This file is committed: it holds the team's settings. Put secrets and personal settings in
# .team/config.local.sh (not committed) or in environment variables; both override this file.

# --- Where things live ----------------------------------------------------------
BOARD="json"            # tasks: json = .team/tasks.json (your local board, not committed)
RUNTIME="herdr"         # where the agents run
CODE_HOST="github"      # where pull requests are opened (gh)

# --- Project -------------------------------------------------------------------
BASE_BRANCH=""          # branch PRs target. Empty = the branch checked out when you start a run.
SETUP_CMD=""            # run once in every new worktree, e.g. "npm ci" or "uv sync"
SETUP_TIMEOUT_MIN=30    # SETUP_CMD is stopped after this many minutes
TEST_CMD=""             # the orchestrator runs this itself as a gate, e.g. "npm test". Empty = no gate.
TEST_TIMEOUT_MIN=20     # one TEST_CMD run is stopped after this many minutes (counts as failed)
SERIAL_TESTS=0          # 1 = the orchestrator's own test runs take turns (fixed ports, one shared database).
                        #     Agents also run tests in parallel during their turns: for such a suite, set MAX_PARALLEL=1.
WORKTREE_ROOT=""        # where worktrees go. Empty = ../<repo-name>-worktrees
GUIDELINES="AGENTS.md CLAUDE.md CONTRIBUTING.md"   # extra rule files (repo-relative) every agent must read, if they exist
ALLOW_TEAM_EDITS=0      # 1 = developers may commit changes under .team/ (only for a repository that develops this tool)

# --- Who plays each role -------------------------------------------------------
# KIND is any agent herdr supports: claude, codex, pi, gemini, opencode, cursor, ...
# ARGS are passed to that agent's CLI unchanged (no quoted spaces).
# A reviewer/QA from a different vendor than the dev catches more.
PLANNER_KIND="claude";  PLANNER_ARGS="--permission-mode acceptEdits"
DEV_KIND="claude";      DEV_ARGS="--permission-mode acceptEdits"
QA_KIND="claude";       QA_ARGS="--permission-mode acceptEdits"
REVIEWER_KIND="claude"; REVIEWER_ARGS="--permission-mode acceptEdits"

# --- Limits --------------------------------------------------------------------
MAX_SUBTASKS=5          # planner may not split a task into more than this
MAX_PARALLEL=2          # devs working at the same time
MAX_QA_ROUNDS=3         # dev <-> QA loops per subtask before a human is called
MAX_REVIEW_ROUNDS=3     # review rounds before a human is called (the last one starts no fix)
TURN_TIMEOUT_MIN=45     # longest a single agent turn may take
NUDGES=2                # times an agent is told "you stopped early" before giving up

# --- Human gates ---------------------------------------------------------------
APPROVE_PLAN=1          # 1 = show the plan and wait for your OK before devs start
OPEN_PR=1               # 1 = push the branch and open a PR with gh when the reviewer approves
PR_DRAFT=0              # 1 = open it as a draft
REMOTE="origin"
NOTIFY_CMD=""           # optional, called with one message when an agent needs you,
                        # e.g. "notify-send Team" or "terminal-notifier -message". Personal: better in config.local.sh

# --- herdr ---------------------------------------------------------------------
NEEDS_YOU_MAX_MIN=0     # longest wait for you at an agent's prompt; 0 = no limit.
                        # After it, only that subtask is blocked. For unattended --all runs, set e.g. 30.
START_TIMEOUT_MS=60000  # how long herdr waits for an agent to start
BLOCK_POLL_S=15         # how often a blocked agent is checked again, in seconds
````

## Appendix D: tasks.json starter

**Not shipped:** `tasks.json` is the user's local board, created by `team add` (§6.2). This is the example to show in the README:

````json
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
````

## Appendix E: The bin/team launcher

`bin/team`. It hands over to the main checkout's copy when started from a worktree (tested: from the main checkout, from a worktree, outside a repository, and with the tool at a repository's root); it builds `src/AgentTeam.Cli/AgentTeam.Cli.csproj` into a cache folder, again whenever a `*.cs`, `*.csproj` or `*.props` file changes; and it takes its own folder's real path (`pwd -P`), because git prints real paths and the worktree check compares the two. The `--path-format=absolute` flag needs git 2.31 or newer. Checked with `bash -n`.

````bash
#!/usr/bin/env bash
# team — starts the Agent Team orchestrator (src/AgentTeam.Cli). `team help` lists the commands.
#
# Always runs the copy of the tool in the repository's MAIN checkout, even when started from a worktree:
# a worktree's copy is older, and would use the wrong board and a second worktrees folder.
# Builds the program the first time and again whenever a source file changes. The build happens in a
# cache folder outside the repository, so no bin/ or obj/ folders appear in your project, and every
# later start is fast because nothing is compiled.
set -euo pipefail

TEAM_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"   # -P: the real path, as git prints it

# Started inside a linked worktree? Hand over to the main checkout's copy. Outside a repository: go on.
if top="$(git -C "$TEAM_DIR" rev-parse --show-toplevel 2>/dev/null)"; then
  main="$(dirname "$(git -C "$TEAM_DIR" rev-parse --path-format=absolute --git-common-dir)")"
  if [ "$main" != "$top" ]; then
    copy="$main${TEAM_DIR#"$top"}/bin/team"
    [ -x "$copy" ] && exec "$copy" "$@"
  fi
fi

SRC="$TEAM_DIR/src"
command -v dotnet >/dev/null 2>&1 || { echo "team: the .NET SDK is not installed (https://dot.net)" >&2; exit 1; }

CACHE="${XDG_CACHE_HOME:-$HOME/.cache}/agent-team/$(printf '%s' "$TEAM_DIR" | cksum | cut -d' ' -f1)"
MAJOR="$(dotnet --version | cut -d. -f1)"
sources() { cd "$SRC" && find . -type f \( -name '*.cs' -o -name '*.csproj' -o -name '*.props' \) ! -path '*/bin/*' ! -path '*/obj/*' | LC_ALL=C sort; }
STAMP="$MAJOR $( (sources; sources | while IFS= read -r f; do cat "$SRC/$f"; done) | cksum)"

if [ ! -f "$CACHE/out/team.dll" ] || [ "$(cat "$CACHE/stamp" 2>/dev/null)" != "$STAMP" ]; then
  echo "team: building the orchestrator (first run, or the code changed)..." >&2
  rm -rf "$CACHE/src" "$CACHE/out"; mkdir -p "$CACHE/src"
  sources | while IFS= read -r f; do mkdir -p "$CACHE/src/$(dirname "$f")"; cp "$SRC/$f" "$CACHE/src/$f"; done
  if ! dotnet build "$CACHE/src/AgentTeam.Cli/AgentTeam.Cli.csproj" -c Release -o "$CACHE/out" \
       -p:TeamDotnetMajor="$MAJOR" -nologo -v quiet >"$CACHE/build.log" 2>&1; then
    cat "$CACHE/build.log" >&2; echo "team: build failed" >&2; exit 1
  fi
  echo "$STAMP" >"$CACHE/stamp"
fi

export TEAM_DIR
exec dotnet "$CACHE/out/team.dll" "$@"
````

The C# side: `Program` reads `TEAM_DIR` from the environment (`ERROR: TEAM_DIR is not set; start the orchestrator with .team/bin/team` if missing). Each project's `.csproj` uses `<TargetFramework>net$(TeamDotnetMajor).0</TargetFramework>` (set once, in `src/Directory.Build.props`) with `TeamDotnetMajor` defaulting to the major version of the SDK that builds it, then 8; the Cli's assembly name is `team`.

## Appendix F: The self-test and its fakes

The self-test runs the whole pipeline in a throwaway repository, against a fake herdr whose scripted agents misbehave on purpose (stop early, forget to commit, fail QA, conflict on merge, dirty the tree, hit a permission prompt) and a fake gh. It proves the orchestration logic, not real agents.

Notes on the fixture:
- **Start checks.** The script sets `GIT_AUTHOR_*`/`GIT_COMMITTER_*`, which the identity check accepts; `origin` is a local bare repository, so the base check finds main up to date; the baseline test run passes on main, and its leftover `test-output.tmp` is thrown away.
- **Expected warnings.** The script commits `tasks.json` in its throwaway repository, so `team doctor` and `team run` warn that git tracks it. The checks don't look at warnings.
- **Agent names.** herdr sees `t3f2a-dev-t1-s1`; the fake herdr strips the repository prefix (`short`) before it picks an agent's scripted behaviour, and keys its files by the full name. Alerts, tab labels and log lines keep the short names (`NEEDS YOU: qa-t1-s2`, `--label dev-t1-s1`).
- **Closing a tab.** Pane ids are `<tab id>:p1`, so the fake's `tab close` closes the agents whose pane starts with that tab id. If herdr's real `tab close` takes a different argument form, change both the adapter and this case.
- **The fake gh** records its arguments and prints a PR URL. The tool tries `gh pr create` first and looks up an existing PR only when gh says it "already exists" (§12), so the fake needs nothing else.

### F.1 tests/selftest/selftest.sh

````bash
#!/usr/bin/env bash
# Runs the whole pipeline in a throwaway repo against a fake herdr and fake gh.
# Proves the orchestration logic (waves, loops, gates, merge, PR); it does not
# prove anything about real agents.   Usage: tests/selftest/selftest.sh
set -uo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; SRC="$(cd "$HERE/../.." && pwd)"
T="${SELFTEST_DIR:-$(mktemp -d)}"; [ -n "${SELFTEST_KEEP:-}" ] || trap 'rm -rf "$T"' EXIT
export FAKE_STATE="$T/state" PATH="$HERE/fake-bin:$PATH" HERDR_ENV=1 XDG_CACHE_HOME="$T/cache"
export GIT_AUTHOR_NAME=t GIT_AUTHOR_EMAIL=t@t GIT_COMMITTER_NAME=t GIT_COMMITTER_EMAIL=t@t
chmod +x "$HERE/fake-bin/"*
fail=0; ok() { echo "  ok   $1"; }; bad() { echo "  FAIL $1"; fail=1; }
check() { local d="$1"; shift; if "$@" >/dev/null 2>&1; then ok "$d"; else bad "$d"; fi; }

git init -q --bare "$T/origin.git"
git init -q -b main "$T/repo"; cd "$T/repo" || exit 1
echo readme >README.md; echo base >shared.txt
mkdir .team; cp -R "$SRC/roles" "$SRC/bin" "$SRC/src" "$SRC/docs" .team/
cat >.team/config.sh <<'EOF'
TEST_CMD='touch test-output.tmp; test ! -f FAIL_GATE'
PLANNER_ARGS="--model x"; DEV_ARGS=""; MAX_PARALLEL=2; BLOCK_POLL_S=0
EOF
cat >.team/tasks.json <<'EOF'
{"tasks":[{"id":"T1","title":"demo task","description":"d","acceptance":["works"],"priority":1,"status":"todo","subtasks":[],"branch":null,"pr":null}]}
EOF
git add -A; git commit -qm init; git remote add origin "$T/origin.git"; git push -q -u origin main
team=.team/bin/team; st() { jq -r "$1" .team/tasks.json; }

echo "0. doctor"
check "doctor passes"                        bash -c "$team doctor >'$T/out0' 2>&1"
check "one check per distinct agent setup"   test "$(grep -c 'took a file assignment' "$T/out0")" = 2
check "doctor cleans up after itself"        bash -c "! ls .team/io/doctor-* .team/runs/doctor 2>/dev/null | grep -q ."
FAKE_NO_STATUS_FIELD=1 $team doctor >"$T/out0b" 2>&1
check "unreadable status field is reported, not fatal" bash -c "grep -q 'status field was not recognised' '$T/out0b' && grep -q 'all good' '$T/out0b'"

echo "1. plan, then stop for approval (no terminal attached)"
$team run </dev/null >"$T/out1" 2>&1
check "task waits as 'planned'"              test "$(st '.tasks[0].status')" = planned
check "three subtasks on the board"          test "$(st '.tasks[0].subtasks|length')" = 3
check "planner was nudged after stopping early" grep -q "plan-t1 stopped early" "$T/out1"
check "planner's stray edit was discarded"   test "$(cat ../repo-worktrees/t1/README.md)" = readme

echo "2. approve and run to the end"
$team run T1 --yes </dev/null >"$T/out2" 2>&1 || bad "run exited non-zero"
W=../repo-worktrees/t1
check "status pr_open"                       test "$(st '.tasks[0].status')" = pr_open
check "PR url on the board"                  test "$(st '.tasks[0].pr')" = "https://github.com/example/repo/pull/1"
check "all subtasks merged"                  test "$(st '[.tasks[0].subtasks[].status]|unique|join(",")')" = merged
check "s1 and s2 ran in the same wave"       grep -q "wave: s1 s2" "$T/out2"
check "s3 waited for its dependencies"       grep -q "wave: s3" "$T/out2"
check "QA failure looped back to dev"        grep -q "QA FAIL (round 1)" "$T/out2"
check "QA's edits to the code were discarded" test ! -e ../repo-worktrees/t1-s1/stray.txt
check "uncommitted dev work was caught"      grep -q "uncommitted changes" "$T/out2"
check "blocked agent raised a human alert"   grep -q "NEEDS YOU: qa-t1-s2" "$T/out2"
check "merge conflict went back to the dev"  grep -q "merge conflict" "$T/out2"
check "both sides survived the conflict"     test "$(cat $W/shared.txt | tr '\n' ,)" = "from s1,from s2,"
check "review changes triggered a fix round" grep -q "reviewer asked for changes" "$T/out2"
check "orchestrator's own test gate caught a break" grep -q "test gate FAILED" "$T/out2"
check "decorated verdict line was understood" bash -c "grep -q 't1/s3. QA PASS' '$T/out2' && ! grep -q 'qa-t1-s3 stopped early' '$T/out2'"
check "test command's leftovers were discarded" bash -c "! ls ../repo-worktrees/*/test-output.tmp 2>/dev/null | grep -q ."
check "gate-breaking file is gone"           test ! -e $W/FAIL_GATE
check "fix landed on the branch"             test -f $W/src/fix.txt
check "branch pushed to origin"              git -C "$T/origin.git" rev-parse -q --verify refs/heads/team/t1
check "pushed branch == local branch"        test "$(git -C "$T/origin.git" rev-parse team/t1)" = "$(git rev-parse team/t1)"
check "gh got base, head and title"          bash -c "grep -qx main '$FAKE_STATE/gh.args' && grep -qx team/t1 '$FAKE_STATE/gh.args' && grep -qx 'Add the thing' '$FAKE_STATE/gh.args'"
check "PR body has no title line"            test "$(grep -c 'Add the thing' .team/runs/t1/reports/pr-body.md)" = 0
check "agent args passed through"            grep -q -- "plan-t1 .* -- --model x" "$FAKE_STATE/starts"
check "no '--' when a role has no args"      grep -q -- "dev-t1-s1 --kind claude --pane [^ ]* --timeout [0-9]*$" "$FAKE_STATE/starts"
check "every agent got its own labelled tab" bash -c "grep -q -- 'tab create .*--label dev-t1-s1 ' '$FAKE_STATE/herdr.log' && grep -q -- '--label qa-t1-s1 ' '$FAKE_STATE/herdr.log' && grep -q -- '--label rev-t1 ' '$FAKE_STATE/herdr.log'"
check "no split panes"                       bash -c "! grep -q '^pane split' '$FAKE_STATE/herdr.log'"
check "one workspace for the whole task"     test "$(grep -c 'workspace create .*--label team t1' "$FAKE_STATE/herdr.log")" = 1
check "tabs open in the agent's own worktree" grep -q -- "tab create .*--cwd .*repo-worktrees/t1-s2 --label qa-t1-s2" "$FAKE_STATE/herdr.log"
check "reports collected"                    test -f .team/runs/t1/reports/s1-qa-r1.md -a -f .team/runs/t1/reports/review-r2.md
check "main checkout untouched"              test -z "$(git status --porcelain -- . ':!.team')"
check "main branch untouched"                test "$(git rev-parse main)" = "$(git rev-parse origin/main)"

echo "3. a subtask that never passes QA stops the task and calls a human"
$team add "second task" "d" >/dev/null
FAKE_QA_ALWAYS_FAIL=1 $team run T2 --yes </dev/null >"$T/out3" 2>&1 && bad "run should exit non-zero"
check "task T2 is blocked"                   test "$(st '.tasks[1].status')" = blocked
check "stopped after MAX_QA_ROUNDS"          grep -q "did not pass after 3 dev/QA rounds" "$T/out3"
check "healthy sibling subtask still merged" test "$(st '.tasks[1].subtasks[]|select(.id=="s2").status')" = merged
check "dependent subtask never started"      test "$(st '.tasks[1].subtasks[]|select(.id=="s3").status')" = todo
check "no PR for a blocked task"             test "$(st '.tasks[1].pr')" = null
$team run T2 --yes </dev/null >"$T/out4" 2>&1 || bad "resume exited non-zero"
check "re-running resumes and finishes"      test "$(st '.tasks[1].status')" = pr_open
check "resume skipped planning and s2"       bash -c "! grep -q -e 'planning →' -e 'wave: s2' '$T/out4'"

echo "4. a failed PR can be retried without redoing the work"
$team add "third task" "d" >/dev/null
FAKE_GH_FAIL=1 $team run T3 --yes </dev/null >"$T/out5" 2>&1 && bad "run should exit non-zero when the PR fails"
check "task waits as 'approved'"             test "$(st '.tasks[2].status')" = approved
$team clean T3 >/dev/null 2>&1
$team run T3 --yes </dev/null >"$T/out6" 2>&1 || bad "retry exited non-zero"
check "retry opened the PR"                  test "$(st '.tasks[2].status')" = pr_open
check "retry did not redo plan, dev or review" bash -c "! grep -q -e 'planning' -e 'wave:' -e 'review round' '$T/out6'"
check "a task with a PR is not run again"    bash -c "$team run T3 --yes </dev/null | grep -q 'already has a PR'"

echo "5. a workspace you closed by hand is recreated"
$team add "fourth task" "d" >/dev/null
$team run T4 </dev/null >/dev/null 2>&1                      # plans, then stops for approval
cat .team/runs/t4/panes/task.cur >>"$FAKE_STATE/closed"       # you close the workspace in herdr
$team run T4 --yes </dev/null >"$T/out7" 2>&1 || bad "run after closing the workspace exited non-zero"
check "task still finished"                  test "$(st '.tasks[3].status')" = pr_open
check "exactly one replacement workspace"    test "$(grep -c 'workspace create .*--label team t4' "$FAKE_STATE/herdr.log")" = 2

echo "6. board and clean"
check "board prints"                         bash -c "$team board | grep -q 'T1 .*pr_open'"
$team clean T1 >/dev/null 2>&1
check "worktrees removed"                    test ! -d ../repo-worktrees/t1 -a ! -d ../repo-worktrees/t1-s1
check "herdr workspace closed"               test -s "$FAKE_STATE/closed"
check "subtask branches deleted, PR branch kept" bash -c "! git rev-parse -q --verify team/t1-s1 && git rev-parse -q --verify team/t1"

echo "7. start checks, locks, worktrees, clean, answer, identity, two repositories"
$team add "fifth task" "d" >/dev/null                                      # T5 (tasks[4])

# 7a. a stale main stops a new run before the planner, and the task stays todo
git clone -q -b main "$T/origin.git" "$T/other"                          # -b main: the bare origin's HEAD may name master
(cd "$T/other" && git commit -q --allow-empty -m elsewhere && git push -q origin main)
$team run T5 --yes </dev/null >"$T/out8" 2>&1 && bad "a stale main should stop the run"
check "stale main stops before the planner"     bash -c "grep -q 'behind origin/main' '$T/out8' && ! grep -q 'planning →' '$T/out8'"
check "a stopped start leaves the task todo"     test "$(st '.tasks[4].status')" = todo
git pull -q origin main

# 7b. failing tests on main stop a new run before the planner
: >FAIL_GATE; git add FAIL_GATE; git commit -qm "break main"; git push -q origin main
$team run T5 --yes </dev/null >"$T/out9" 2>&1 && bad "failing tests on main should stop the run"
check "failing tests on main stop before the planner" bash -c "grep -q 'TEST_CMD fails on main' '$T/out9' && ! grep -q 'planning →' '$T/out9'"
git rm -q FAIL_GATE; git commit -qm "fix main"; git push -q origin main

# 7c. team inside a worktree uses the main checkout's tool and board (the worktree's tasks.json only knows T1)
check "team board inside a worktree shows the main board" bash -c "cd ../repo-worktrees/t2 && .team/bin/team board | grep -q '^T5 '"

# 7d. a second run of the same task is refused while the first one runs
$team add "sixth task" "d" >/dev/null                                      # T6
FAKE_PLAN_DELAY=6 $team run T6 </dev/null >"$T/out10" 2>&1 &
sleep 3
$team run T6 --yes </dev/null >"$T/out11" 2>&1 && bad "a second run of T6 should be refused"
check "a second run of one task is refused"      grep -q "T6 is already running in process" "$T/out11"
wait

# 7e. cleaning T1 leaves a task named T1-V2 alone (exact names, never a prefix)
git branch team/t1-v2 main; git branch team/t1-v2-s1 main
git worktree add -q ../repo-worktrees/t1-v2 team/t1-v2
$team clean T1 >/dev/null 2>&1
check "clean T1 leaves T1-V2's branches and worktree" bash -c "git rev-parse -q --verify team/t1-v2 && git rev-parse -q --verify team/t1-v2-s1 && test -d ../repo-worktrees/t1-v2"

# 7f. team answer without an open question is refused
check "answer without an open question is refused" bash -c "! $team answer T1 'x' >'$T/out12' 2>&1 && grep -q 'no open question' '$T/out12'"

# 7g. doctor FAILs without a git identity
printf '[user]\n\tuseConfigOnly = true\n' >"$T/strict.gitconfig"
env -u GIT_AUTHOR_NAME -u GIT_AUTHOR_EMAIL -u GIT_COMMITTER_NAME -u GIT_COMMITTER_EMAIL \
    GIT_CONFIG_GLOBAL="$T/strict.gitconfig" GIT_CONFIG_NOSYSTEM=1 $team doctor >"$T/out13" 2>&1 \
  && bad "doctor should fail without a git identity"
check "doctor reports the missing git identity"  grep -q "git has no user.name/user.email" "$T/out13"

# 7h. two repositories on one herdr never share an agent: both T1 planners get different names
git init -q -b main "$T/repo2"
( cd "$T/repo2" && mkdir .team && cp -R "$SRC/roles" "$SRC/bin" "$SRC/src" "$SRC/docs" .team/ \
  && cp "$T/repo/.team/config.sh" .team/ && echo readme >README.md && echo base >shared.txt \
  && echo '{"tasks":[{"id":"T1","title":"other repo","description":"d","acceptance":["works"],"priority":1,"status":"todo","subtasks":[],"branch":null,"pr":null}]}' >.team/tasks.json \
  && git add -A && git commit -qm init && .team/bin/team run T1 </dev/null >"$T/out14" 2>&1 )
check "two repositories get different herdr names" test "$(grep -oE '^t[0-9a-f]{4}-plan-t1 ' "$FAKE_STATE/starts" | sort -u | wc -l | tr -d ' ')" = 2

if [ $fail -ne 0 ]; then echo; echo "---- run output ----"; cat "$T"/out*; echo "SELFTEST FAILED"; exit 1; fi
echo "SELFTEST PASSED"
````

### F.2 tests/selftest/fake-bin/herdr

````bash
#!/usr/bin/env bash
# Fake herdr for tests/selftest/selftest.sh. Implements just the CLI surface the
# orchestrator uses, and plays scripted agents that misbehave on purpose
# (stop early, forget to commit, fail QA, conflict on merge, dirty the tree).
set -u
S="${FAKE_STATE:?}"; mkdir -p "$S/agents" "$S/panes" "$S/calls"
echo "$*" >>"$S/herdr.log"
next() { until mkdir "$S/lock" 2>/dev/null; do sleep 0.05; done
         local n=$(( $(cat "$S/$1.n" 2>/dev/null || echo 0) + 1 )); echo "$n" >"$S/$1.n"; rmdir "$S/lock"; echo "$n"; }
opt() { local want="$1"; shift; while [ $# -gt 0 ]; do [ "$1" = "$want" ] && { echo "${2:-}"; return; }; shift; done; }
err() { echo "{\"error\":{\"code\":\"$1\"}}" >&2; exit 1; }
status_json() { local k=agent_status; [ -z "${FAKE_NO_STATUS_FIELD:-}" ] || k=lifecycle
                echo "{\"result\":{\"agent\":{\"name\":\"$1\",\"$k\":\"$2\"}}}"; }
times() { local f="$S/calls/$(echo "$1" | tr '/' '_')"; local n=$(( $(cat "$f" 2>/dev/null || echo 0) + 1 )); echo "$n" >"$f"; echo "$n"; }

cmd="${1:-} ${2:-}"; shift 2 2>/dev/null
short() { printf '%s' "${1#t[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-}"; }   # herdr names carry a repository prefix
case "$cmd" in
"workspace create")
  n=$(next ws); echo "$(opt --cwd "$@")" >"$S/panes/w$n:p1"
  echo "{\"result\":{\"workspace\":{\"workspace_id\":\"w$n\"},\"tab\":{\"tab_id\":\"w$n:t1\"},\"root_pane\":{\"pane_id\":\"w$n:p1\"}}}" ;;
"tab create")
  ws=$(opt --workspace "$@"); [ -f "$S/panes/$ws:p1" ] || err workspace_not_found
  grep -qx "$ws" "$S/closed" 2>/dev/null && err workspace_not_found
  [ -n "$(opt --label "$@")" ] || err tab_without_label
  n=$(next tab); id="$ws:t$n:p1"; echo "$(opt --cwd "$@")" >"$S/panes/$id"
  echo "{\"result\":{\"tab\":{\"tab_id\":\"$ws:t$n\"},\"root_pane\":{\"pane_id\":\"$id\"}}}" ;;
"workspace close") echo "$1" >>"$S/closed" ;;
"tab close")
  echo "$1" >>"$S/closed-tabs"
  for f in "$S"/agents/*.pane; do
    [ -e "$f" ] || continue
    case "$(cat "$f")" in "$1":*) a="${f%.pane}"; rm -f "$a" "$f" "$a.block" ;; esac
  done ;;
"pane split")
  [ -f "$S/panes/$1" ] || err pane_not_found
  id="${1%%:*}:p$(( $(next pane) + 1 ))"; echo "$(opt --cwd "$@")" >"$S/panes/$id"
  echo "{\"result\":{\"pane\":{\"pane_id\":\"$id\"}}}" ;;
"agent start")
  name="$1"; pane=$(opt --pane "$@")
  echo "$name" | grep -Eq '^[a-z][a-z0-9_-]{0,31}$' || err invalid_agent_name
  [ -f "$S/agents/$name" ] && err agent_name_taken
  [ -f "$S/panes/$pane" ] || err pane_not_found
  [ -f "$S/panes/$pane.busy" ] && err agent_pane_busy
  : >"$S/panes/$pane.busy"; cat "$S/panes/$pane" >"$S/agents/$name"; echo "$*" >>"$S/starts"
  echo "$pane" >"$S/agents/$name.pane"
  case "$(short "$name")" in qa-*-s2) : >"$S/agents/$name.block" ;; esac     # this one hits a permission prompt once
  status_json "$name" idle ;;
"agent list") echo '{"result":{"agents":[]}}' ;;
"agent get")  [ -f "$S/agents/$1" ] || err agent_not_found; status_json "$1" idle ;;
"agent wait") [ -f "$S/agents/$1" ] || err agent_not_found
  if [ -f "$S/agents/$1.block" ]; then rm -f "$S/agents/$1.block"; status_json "$1" blocked; else status_json "$1" idle; fi ;;
"agent prompt")
  name="$1"; text="$2"; [ -f "$S/agents/$name" ] || err agent_not_found
  wt=$(cat "$S/agents/$name"); cd "$wt" || err bad_cwd
  f=$(printf '%s' "$text" | grep -oE '\.team/io/[A-Za-z0-9._-]+-task\.md' | head -n 1)
  [ -f "$f" ] || err "assignment_missing_$f"
  base=$(basename "$f" -task.md); n=$(times "$name-$base"); io=.team/io
  note() { printf 'STATUS: DONE\n\n## What changed\n- %s\n' "$1" >"$io/$base.md"; }
  case "$(short "$name")" in
  doctor-*) echo OK >"$io/${base}.txt" ;;
  plan-*)
    sleep "${FAKE_PLAN_DELAY:-0}"
    grep -q '^# Role: Planner' "$f" || err role_missing
    if [ "$n" = 1 ]; then echo "scribble" >>README.md      # stops early, and dirties a tracked file
    else cat >"$io/plan.json" <<'EOF'
{"summary":"three pieces","subtasks":[
 {"id":"s1","title":"first","description":"d","acceptance":["a"],"files":["src/s1.txt"],"depends_on":[]},
 {"id":"s2","title":"second","description":"d","acceptance":["a"],"files":["shared.txt"],"depends_on":[]},
 {"id":"s3","title":"third","description":"d","acceptance":["a"],"files":["src/s3.txt"],"depends_on":["s1","s2"]}]}
EOF
    fi ;;
  dev-*)
    grep -q '^# Role: Developer' "$f" || err role_missing
    mkdir -p src
    case "$base" in
    s1-dev-r1) echo s1 >src/s1.txt; echo "from s1" >shared.txt; git add -A; git commit -qm "s1"; note s1 ;;
    s2-dev-r1) echo "from s2" >shared.txt; git add -A; git commit -qm "s2"; note s2 ;;
    s[0-9]m-dev-r1) git merge -q "$(git rev-parse --abbrev-ref HEAD | sed -E 's/-s[0-9]+$//')" >/dev/null 2>&1; printf 'from s1\nfrom s2\n' >shared.txt; git add -A; git commit -qm "merge team/t1"; note merged ;;
    s3-dev-r1)
      [ -f src/s1.txt ] && grep -q "from s2" shared.txt || err s3_started_without_dependencies
      if [ "$n" = 1 ]; then echo s3 >src/s3.txt; note s3              # forgets to commit
      else git add -A; git commit -qm "s3"; fi ;;
    fix1-dev-r1) echo fix >src/fix.txt; : >FAIL_GATE; git add -A; git commit -qm "fix (breaks tests)"; note fix ;;
    fix1-dev-r2) grep -q 'gate-r1.log' "$f" || err no_gate_feedback; git rm -q FAIL_GATE; git commit -qm "fix tests"; note fix ;;
    *-dev-r*) grep -q 'qa-r' "$f" || err no_qa_feedback; echo "$base" >>"src/${base%%-*}.txt"; git add -A; git commit -qm "$base"; note "$base" ;;
    esac ;;
  qa-*)
    grep -q '^# Role: QA' "$f" || err role_missing
    out="$io/${base}.md"
    [ -n "${FAKE_QA_ALWAYS_FAIL:-}" ] && [ "${base%%-*}" = s1 ] && base=always-fail
    case "$base" in
    always-fail) printf 'VERDICT: FAIL\n\n## Bugs\n### B1 (high): still broken\n' >"$out" ;;
    s1-qa-r1) printf 'VERDICT: FAIL\n\n## Bugs\n### B1 (high): broken\n' >"$out"; echo hack >>src/s1.txt; echo x >stray.txt ;;
    s1-qa-r2) grep -q 's1-qa-r1.md' "$f" || err no_previous_report; printf 'VERDICT: PASS\n' >"$out" ;;
    s3-qa-r1) printf '\n**VERDICT: PASS**  \n' >"$out" ;;      # decorated, as real agents sometimes write it
    *) printf 'VERDICT: PASS\n' >"$out" ;;
    esac ;;
  rev-*)
    grep -q '^# Role: Reviewer' "$f" || err role_missing
    case "$base" in
    review-r1) printf 'VERDICT: CHANGES\n\n## Blocking\n1. src/s1.txt:1 — x — y\n' >"$io/review-r1.md" ;;
    *) printf 'VERDICT: APPROVE\n' >"$io/$base.md"; printf 'Add the thing\n\n## What and why\nbecause\n' >"$io/pr.md" ;;
    esac ;;
  esac
  status_json "$name" idle ;;
*) echo "fake herdr: unsupported: $cmd" >&2; exit 2 ;;
esac
````

### F.3 tests/selftest/fake-bin/gh

````bash
#!/usr/bin/env bash
# Fake gh for the self-test: records the call and prints a PR URL.
[ "${1:-}" = auth ] && exit 0
[ -z "${FAKE_GH_FAIL:-}" ] || { echo "gh: not logged in" >&2; exit 1; }
printf '%s\n' "$@" >"${FAKE_STATE:?}/gh.args"
echo "https://github.com/example/repo/pull/1"
````

## Appendix G: Flow diagrams for docs/flow/

The user-facing diagrams. They leave out details such as the start checks; ARCHITECTURE.md §5 has the detailed flows.

### docs/flow/1-pipeline.md

````markdown
```mermaid
flowchart TD
    board[("tasks.json<br/>task: todo")] --> ws["Script opens one herdr workspace<br/>for the task: team &lt;task&gt;"]
    ws --> planner["PLANNER agent (tab plan-&lt;task&gt;)<br/>splits the task into 1-5 subtasks<br/>writes plan.json"]
    planner --> approve{"You approve<br/>the plan?"}
    approve -- "no" --> edit(["Stop: edit plan.json,<br/>then team run ID --yes"])
    approve -- yes --> wave["Script starts the next wave:<br/>subtasks whose dependencies are merged"]

    subgraph parallel ["Parallel: one git worktree per subtask, one herdr tab per agent"]
        direction LR
        loop1["DEV ⇄ QA, subtask s1<br/>tabs dev-…-s1 and qa-…-s1"]
        loop2["DEV ⇄ QA, subtask s2<br/>tabs dev-…-s2 and qa-…-s2"]
    end
    wave --> parallel
    parallel --> merge["Script merges passed subtasks<br/>into branch team/&lt;task&gt;<br/>(a conflict goes back to that dev, then QA)"]
    merge --> more{"Subtasks left?"}
    more -- "yes: next wave" --> wave
    more -- no --> reviewer["REVIEWER agent (tab rev-&lt;task&gt;, read-only)<br/>checks the whole diff against<br/>GUIDELINES.md and the task"]
    reviewer --> verdict{"Verdict"}
    verdict -- "CHANGES" --> fix["Fix: DEV ⇄ QA on team/&lt;task&gt;<br/>tabs dev-…-fix and qa-…-fix"]
    fix --> reviewer
    verdict -- "APPROVE<br/>+ PR text" --> pr["Script: git push<br/>+ gh pr create"]
    pr --> done(["PR open on GitHub<br/>You review and merge"])

    parallel -. "QA limit hit<br/>or dev BLOCKED" .-> human(["Task blocked:<br/>script calls you"])
    fix -. "3 rounds,<br/>no approval" .-> human

    classDef agent fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef script fill:#f1f3f4,stroke:#777,color:#111
    classDef you fill:#fff4e5,stroke:#d9822b,color:#111
    class planner,reviewer,loop1,loop2,fix agent
    class ws,wave,merge,pr script
    class approve,edit,done,human you
```
````

### docs/flow/2-dev-qa-loop.md

````markdown
```mermaid
flowchart TD
    start(["Subtask spec<br/>(from plan.json)"]) --> dev["DEV agent, in its own herdr tab<br/>builds it in its own worktree,<br/>commits, writes a handoff note"]
    dev --> chk{"Script checks:<br/>note says DONE,<br/>tree clean,<br/>new commits?"}
    chk -- "no: nudge<br/>(max 2)" --> dev
    chk -- "note says BLOCKED" --> human(["Script calls you"])
    chk -- yes --> gate{"Script runs<br/>TEST_CMD itself"}
    gate -- "fails: test output<br/>goes back to dev" --> dev
    gate -- passes --> qa["QA agent, in its own herdr tab (read-only)<br/>checks every acceptance criterion,<br/>hunts for bugs, writes a report"]
    qa --> verdict{"First line of<br/>the report"}
    verdict -- "VERDICT: FAIL<br/>bug report goes back to dev" --> rounds{"Rounds left?<br/>(MAX_QA_ROUNDS = 3)"}
    rounds -- yes --> dev
    rounds -- no --> human
    verdict -- "VERDICT: PASS" --> out(["Subtask passed:<br/>ready to merge"])

    classDef agent fill:#e8f0fe,stroke:#4a6fd8,color:#111
    classDef script fill:#f1f3f4,stroke:#777,color:#111
    classDef you fill:#fff4e5,stroke:#d9822b,color:#111
    class dev,qa agent
    class chk,gate,rounds script
    class human you
```
````

### docs/flow/3-one-turn.md

````markdown
```mermaid
sequenceDiagram
    autonumber
    participant S as team script
    participant F as Files in the worktree<br/>(.team/io/)
    participant H as herdr
    participant A as Agent in its own herdr tab<br/>(e.g. tab dev-t1-s1)
    actor U as You

    Note over S,A: First turn only: herdr tab create (in the task's workspace,<br/>opened in the agent's worktree), then herdr agent start in that tab
    S->>F: write s1-dev-r1-task.md<br/>(role file + this turn's assignment)
    S->>H: herdr agent prompt dev-t1-s1<br/>"Read the file ... and follow it exactly"
    H->>A: types the prompt into the agent's tab
    A->>F: reads the assignment, the spec and GUIDELINES.md
    A->>A: edits code, runs tests, git commit
    opt agent hits a permission prompt or a question
        H-->>S: status: blocked
        S-->>U: "NEEDS YOU" + terminal bell
        U->>A: answer in the agent's tab
    end
    A->>F: writes s1-dev-r1.md<br/>(first line: STATUS: DONE)
    H-->>S: status: idle
    S->>F: check the note and the git state
    alt turn is complete
        S->>S: go on to the test gate, then QA
    else agent stopped early
        S->>H: nudge: "You stopped before ... was complete"
    end
```
````
