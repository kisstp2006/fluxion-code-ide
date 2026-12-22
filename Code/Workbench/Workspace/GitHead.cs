// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Workbench.Workspace;

/// <summary>The branch a folder is on, read from Git's own files.</summary>
public static class GitHead
{
    private const string BranchMark = "ref: refs/heads/", LinkMark = "gitdir: ";
    private const int ShortHash = 7;

    /// <summary>The branch's name, or the start of the commit's hash where no branch is checked out. Null outside a repository.</summary>
    public static string? Read(string folder)
    {
        try
        {
            for (var at = new DirectoryInfo(folder); at is not null; at = at.Parent)
            {
                var git = Path.Combine(at.FullName, ".git");
                // A worktree and a submodule have a file that says where the folder is.
                if (File.Exists(git) && File.ReadAllText(git).Trim() is var link && link.StartsWith(LinkMark, StringComparison.Ordinal))
                    git = Path.GetFullPath(link[LinkMark.Length..], at.FullName);
                var head = Path.Combine(git, "HEAD");
                if (!File.Exists(head)) continue;
                var text = File.ReadAllText(head).Trim();
                return text.StartsWith(BranchMark, StringComparison.Ordinal) ? text[BranchMark.Length..] : text[..Math.Min(ShortHash, text.Length)];
            }
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            // The branch is a convenience: without it the name is simply not shown.
        }

        return null;
    }
}
