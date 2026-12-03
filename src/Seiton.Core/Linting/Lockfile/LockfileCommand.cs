namespace Seiton.Core.Linting.Lockfile;

/// <summary>Builds the <c>gh actions-lock</c> command line that Seiton shows. Seiton never runs it.</summary>
public static class LockfileCommand
{
    private const string Command = "gh actions-lock";
    private const string Placeholder = "WORKFLOW_PATH";

    /// <summary>The command for workflows that Seiton cannot name.</summary>
    internal const string ForUnknownWorkflow = $"{Command} {Placeholder}";

    /// <summary>Repository-relative path of the lockfile that the command writes.</summary>
    public const string LockfilePath = ActionsLockfile.RelativePath;

    /// <summary>
    /// Builds the command for repository-relative workflow paths. An empty path means that the repository has no
    /// lockfile. The command then names no workflow, and it locks all of them.
    /// </summary>
    public static string Build(params IReadOnlyList<string> workflowPaths)
    {
        var command = Command;
        var hasPlaceholder = false;
        for (var i = 0; i < workflowPaths.Count; i++)
        {
            var path = workflowPaths[i];
            if (path.Length == 0)
            {
                return Command;
            }

            // The command is meant to be copied into a shell, and a file name is untrusted input.
            var isPlain = IsPlainPath(path);
            if (isPlain || !hasPlaceholder)
            {
                command = $"{command} {(isPlain ? path : Placeholder)}";
            }

            hasPlaceholder |= !isPlain;
        }

        return command;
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
