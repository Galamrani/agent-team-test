# Team configuration. Plain bash, read by .team/bin/team.
# This file is committed: it holds the team's settings. Put secrets and personal settings in
# .team/config.local.sh (not committed) or in environment variables; both override this file.

# --- Where things live ----------------------------------------------------------
BOARD="json"            # tasks: json = .team/tasks.json (your local board, not committed)
RUNTIME="herdr"         # where the agents run
CODE_HOST="github"      # where pull requests are opened (gh)

# --- Project -------------------------------------------------------------------
BASE_BRANCH=""          # branch PRs target. Empty = the branch checked out when you start a run.
SETUP_CMD="dotnet restore" # run once in every new worktree
SETUP_TIMEOUT_MIN=30    # SETUP_CMD is stopped after this many minutes
TEST_CMD="dotnet build --no-restore" # build gate for this minimal web app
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
PLANNER_KIND="codex";   PLANNER_ARGS="--model gpt-6-luna --reasoning-effort low"
DEV_KIND="codex";       DEV_ARGS="--model gpt-6-luna --reasoning-effort low"
QA_KIND="codex";        QA_ARGS="--model gpt-6-luna --reasoning-effort low"
REVIEWER_KIND="codex";  REVIEWER_ARGS="--model gpt-6-luna --reasoning-effort low"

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
