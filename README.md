# Team Test Web

A minimal ASP.NET Core web app used to try the Agent Team workflow.

## Run

```bash
dotnet run
```

Open the URL printed by ASP.NET Core; `/` returns `Hello World!`.

## Agent Team

The Agent Team tool is installed in `.team/`. See `.team/docs/HOW-TO-USE.md` for setup and commands. Its build gate is `dotnet build --no-restore`, with `dotnet restore` run once in each task worktree.
