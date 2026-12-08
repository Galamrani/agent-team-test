# Team guidelines

## Coding rules
- Target the .NET version declared in `team-test-web.csproj`.
- Keep the app dependency-free unless the task clearly needs a package.
- Use asynchronous APIs for network and file operations.

## Architecture and strategy
- Keep HTTP route handlers small and put non-trivial behavior in focused methods or services.
- Preserve existing routes and behavior unless the task asks to change them.

## Definition of done
- `dotnet build` succeeds without warnings or errors.
- Update or add automated coverage when changing behavior.
- Update the README when public setup or usage changes.

## Out of bounds
- Never commit secrets, credentials, or local environment files.
- Do not edit `.team/src/` or `.team/tests/`; those are the copied tool implementation.
