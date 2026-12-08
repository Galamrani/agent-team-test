# How to use Agent Team

You write a task. A team of AI agents (a planner, developers, testers and a reviewer) plans it, builds it, tests it and
reviews it, then opens a pull request. You approve the plan and merge the PR. `main` is never touched.

## Before you start

- **herdr** is running, and you run every `team` command **from a herdr pane at your repository root**.
- **git** has your name and email (`git config --global user.name` / `user.email`).
- **.NET SDK 8** or newer.
- **gh**, logged in with `gh auth login`. This is optional: without it, no PR is opened.

## Set up (once per repository)

```bash
cd your-repo
mkdir .team && git -C /path/to/agent-team archive HEAD | tar -x -C .team   # copy the tool in as .team/
```

1. Edit `.team/config.sh`: set `TEST_CMD` (e.g. `npm test`) and `SETUP_CMD` (e.g. `npm ci`), and pick the agent for each role.
2. Replace the examples in `.team/docs/GUIDELINES.md` with your project's real rules. The reviewer enforces them.
3. Commit `.team/`.
4. Run `.team/bin/team doctor`. It should end with `doctor: all good`.

The first command builds the program, which takes a few seconds. Later commands start instantly.

## Commands

Every command is `.team/bin/team …`. Tip: `alias team=.team/bin/team`.

| Command | What it does |
|---|---|
| `team help` | Lists the commands. |
| `team doctor` | Checks herdr, git and gh, then starts each agent once with a tiny test job. Run it first. |
| `team add "title" ["description"]` | Adds a task to the board as `todo`. Tasks get the ids `T1`, `T2`, and so on. |
| `team board` | Shows every task and its subtasks, their status and the PR link. `team` and `team status` do the same. |
| `team run` | Runs the next `todo` task. It stops after planning to show you the plan. |
| `team run T2` | Runs task `T2`. If `T2` stopped earlier, it continues from where it stopped. |
| `team run T2 --yes` | Runs `T2` without stopping for plan approval. Use it to continue after you've looked at the plan. `-y` works too. |
| `team run --all` | Runs every `todo` task, one after another. Only for tasks that don't depend on each other. |
| `team run … --skip-baseline` | Skips the check that `TEST_CMD` passes on the base branch before the task starts. |
| `team answer T2 "text"` | Answers a question from the planner or from a blocked job. Then run `team run T2`. |
| `team answer T2 s1 "text"` | The same, for one job (`s1`, `fix1`, `plan`, …) when several are blocked. |
| `team clean T2` | Closes the task's herdr workspace and removes its worktrees. It keeps the branch `team/t2` and the reports. |
| `team clean T2 --reset` | Also deletes `team/t2` and the run folder, and sets the task back to `todo`, so you can start over. |

## A task from start to finish

1. **Add it:** `team add "Add a /health endpoint" "Why, and any pointers"`.
2. **Say what "done" means.** Open `.team/tasks.json` and fill in the task's `acceptance` list, e.g.
   `["GET /health returns 200", "Covered by a test"]`. QA tests against these criteria.
3. **Run it:** `team run T1`. The planner splits the task into subtasks and you're asked
   `Start the developers on this plan? [y/N]`. Type `y`.
   If you answer no, the run pauses. You can edit `.team/runs/t1/plan.json` if you like, then run `team run T1 --yes`.
4. **Watch it.** herdr gets a workspace called `team t1`, with one tab per agent. Developers and testers work on
   subtasks in parallel, then the reviewer checks the whole change.
5. **Merge it.** When the reviewer approves, the PR link is printed and appears on `team board`. Review and merge it on
   GitHub.
6. **Clean up:** `team clean T1`.

## When it needs you

- **`!! NEEDS YOU:` and a bell:** an agent is waiting at a prompt, such as a permission request. Open its tab in herdr
  and answer it there.
- **The task is blocked with a question:** the message ends with the exact `team answer …` command to run. Run it,
  then `team run T1`.
- **The run stopped** (Ctrl+C, blocked, failed): fix the problem, then run the same `team run T1` again. It continues
  where it stopped.
- **You want to start over:** `team clean T1 --reset`.

## Task statuses on the board

| Status | Meaning |
|---|---|
| `todo` | Not started. |
| `planning` | The planner is writing the plan. |
| `planned` | The plan is waiting for your OK. |
| `in_progress` | Developers and testers are working. |
| `review` | The reviewer is checking the whole change. |
| `approved` | The reviewer approved, but no PR is open yet. Either there's no remote or gh, `OPEN_PR=0`, or the push failed. Run it again to retry the push. |
| `pr_open` | Done. The PR is waiting for you to merge it. |
| `blocked` | It needs you. Read the message, fix or answer, then `team run` it again. |

## Where things are

| Path | What it holds |
|---|---|
| `.team/tasks.json` | Your board. It's local and never committed. |
| `.team/config.sh` | The team's settings (committed). Every key is explained in its comments. |
| `.team/config.local.sh` | Your personal settings and secrets, e.g. `NOTIFY_CMD`. Not committed. |
| `.team/runs/t1/` | One task's run: `run.log`, `plan.json` and `reports/`. |
| `../<repo>-worktrees/` | A worktree per task and per subtask. |

## Settings you will likely change

All of these are in `.team/config.sh`.

| Setting | What it does |
|---|---|
| `TEST_CMD` | Your test command. The tool runs it itself and doesn't trust an agent's claim that tests pass. |
| `SETUP_CMD` | Runs once in every new worktree, e.g. `npm ci`. |
| `PLANNER_KIND`, `DEV_KIND`, `QA_KIND`, `REVIEWER_KIND` | Which agent plays each role: `claude`, `codex`, … |
| `MAX_PARALLEL` | How many subtasks are built at the same time. Default `2`. |
| `APPROVE_PLAN` | `0` never stops for plan approval. |
| `OPEN_PR`, `PR_DRAFT` | `OPEN_PR=0` doesn't open a PR. `PR_DRAFT=1` opens it as a draft. |
| `NOTIFY_CMD` | A command to call when you're needed. Put it in `config.local.sh`. |

## Working on the tool itself

Run these from the tool's own repository:

```bash
dotnet build src/AgentTeam.Cli       # build (warnings are errors)
dotnet test tests/AgentTeam.Tests    # unit, workflow, adapter and architecture tests
tests/selftest/selftest.sh           # the whole pipeline against a fake herdr and gh (about a minute)
```

The rules for changing the tool are in [AGENTS.md](../AGENTS.md).
