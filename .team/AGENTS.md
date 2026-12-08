# Working on Agent Team

This repository is the `team` tool: users copy it into their repository as `.team/`. These are the instructions for
changing the tool itself. What the tool does for its users is in [docs/README.md](docs/README.md).

## Where things are

- `docs/SPEC.md`: what the program does. It holds every behaviour, file format and exact message, the build plan and
  the decisions with their reasons (§19). It is the source of truth.
- `docs/ARCHITECTURE.md`: how the code is organised. It covers the ports and adapters, the interface sketches, the
  flow diagrams and the files in each folder (§6).
- `docs/README.md` is the users' guide, and `docs/flow/` holds the flow diagrams users see.
- [docs/GUIDELINES.md](docs/GUIDELINES.md): the team's rules. In a user's project, every agent reads it before each
  turn and the reviewer enforces it. Here it is the template users fill in (SPEC Appendix B), so its `(example)` lines
  are not rules for this repository.
- `bin/team`, `config.sh`, `roles/` and `docs/GUIDELINES.md` are files the tool runs or reads. They ship to users as
  they are, and SPEC's appendices hold their exact text.
- `src/` holds three projects: AgentTeam.Core, AgentTeam.Adapters and AgentTeam.Cli (the `team` command).
- `tests/` holds AgentTeam.Tests (xUnit) and `selftest/`, which runs the whole pipeline against a fake herdr and a
  fake gh.

## Build and test

- `dotnet build src/AgentTeam.Cli`: warnings are errors.
- `dotnet test tests/AgentTeam.Tests`: the unit, workflow, agent-protocol, adapter, contract and architecture tests.
  The first run needs one online `dotnet restore` for xUnit; the tool itself has no packages.
- `tests/selftest/selftest.sh`: the whole pipeline end to end, in a throwaway repository, against a fake herdr and a
  fake gh. It takes about a minute. Run it after any change to behaviour.
- `bin/team` builds `src/AgentTeam.Cli` into a cache folder outside the repository, and builds it again whenever a
  source file changes.
- In a repository that develops this tool with itself, set `ALLOW_TEAM_EDITS=1` so developers may commit under `.team/`.

## Rules

- **Every behaviour change goes into docs/SPEC.md**, in the same change:
  - the exact strings and formats;
  - the appendix that holds the file's text;
  - a §19 row with the reason.
- **Keep docs/ARCHITECTURE.md's sketches and file lists the same as the code.**
- **Spell every behaviour out.** The spec says what each behaviour is, never only "as before" or "as the code does",
  so the program can be built from SPEC.md and ARCHITECTURE.md alone.
- **No plan or decision-history file.** Decisions and their reasons go in SPEC §19.
- **The shipped files and their appendix change together.** SPEC's appendices hold the exact text of `roles/`,
  `docs/GUIDELINES.md`, `config.sh`, `bin/team`, `docs/flow/` and `tests/selftest/`.
- **Respect the layering.** `tests/AgentTeam.Tests/Architecture` checks it:
  - Core references nothing.
  - Adapters reference Core only, and never each other; the shared `ProcessRunner` helper is the only exception.
  - Only `src/AgentTeam.Cli/Composition.cs` names adapter classes.
  - Inside Core the arrows go one way: Api → Workflow → Agents → Ports and Domain.
  - Domain is pure, and only Agents uses files.
- **Documents go in `docs/`.** The root keeps only the files the tool needs there, plus this one.
