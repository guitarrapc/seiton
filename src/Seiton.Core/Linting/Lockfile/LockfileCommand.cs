namespace Seiton.Core.Linting.Lockfile;

/// <summary>Builds the <c>gh actions-lock</c> command line that Seiton shows. Seiton never runs it.</summary>
public static class LockfileCommand
{
    private const string Command = "gh actions-lock";
    private const string Placeholder = "<workflow-path>";

    /// <summary>
    /// The workflow to lock. Empty when the repository has no lockfile, because then all workflows are locked.
    /// With a lockfile the workflow is named, because the command without arguments onboards every workflow.
    /// </summary>
    internal static string GetTarget(in WorkflowLock workflowLock)
    {
        if (workflowLock.Status == WorkflowLockStatus.NoLockfile)
        {
            return string.Empty;
        }

        // The command is meant to be copied into a shell, and a file name is untrusted input.
        var path = workflowLock.WorkflowPath;
        return path is not null && IsPlainPath(path) ? path : Placeholder;
    }

    /// <summary>Builds the command for one target of <see cref="GetTarget"/>.</summary>
    internal static string Build(string target) => target.Length == 0 ? Command : $"{Command} {target}";

    /// <summary>Builds the command for several targets. An empty target means all workflows.</summary>
    public static string Build(IReadOnlyList<string> targets)
    {
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i].Length == 0)
            {
                return Command;
            }
        }

        return $"{Command} {string.Join(' ', targets)}";
    }

    private static bool IsPlainPath(string path)
    {
        foreach (var c in path)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-' or '/'))
            {
                return false;
            }
        }

        return true;
    }
}
