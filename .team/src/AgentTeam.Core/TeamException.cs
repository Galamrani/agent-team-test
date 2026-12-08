namespace AgentTeam.Core;

/// <summary>An expected failure (bad input, missing tool, unreadable file). Printed as "ERROR: message", exit code 1.</summary>
public sealed class TeamException : Exception
{
    public TeamException() { }
    public TeamException(string message) : base(message) { }
    public TeamException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Exit codes of the <c>team</c> command.</summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Cancelled = 130;   // the shell convention for Ctrl+C
}
