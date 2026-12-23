// SPDX-License-Identifier: MIT OR Apache-2.0
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Fluxion.Code.Workbench.Workspace;

public enum FileState { Same, Changed, Added, Deleted, Renamed, Untracked, Conflicted }

/// <summary>A file that is not as in the last commit: how it differs in what is staged, and how the disk differs from that.</summary>
public sealed record GitFile(string Path, FileState Staged, FileState OnDisk, string? OldPath = null);

/// <param name="Commit">The last commit, or null in a repository without one.</param>
public sealed record GitStatus(string Branch, string? Commit, int Ahead, int Behind, GitFile[] Files);

public sealed class GitException(string message) : Exception(message);

/// <summary>A repository on this disk. All but its branch is asked of the git program, which may take its time: not on the window's thread.</summary>
public sealed class GitRepository(string root, string folder)
{
    private const string BranchMark = "ref: refs/heads/", LinkMark = "gitdir: ";
    private const int ShortHash = 7;

    public string Root { get; } = root;
    /// <summary>Where git keeps what is this checkout's own: its branch and what is staged.</summary>
    public string Folder { get; } = folder;

    /// <summary>The repository that a folder is in.</summary>
    public static GitRepository? Find(string folder)
    {
        try
        {
            for (var at = new DirectoryInfo(folder); at is not null; at = at.Parent)
            {
                var git = Path.Combine(at.FullName, ".git");
                // A worktree and a submodule have a file that says where the folder is.
                if (File.Exists(git) && File.ReadAllText(git).Trim() is var link && link.StartsWith(LinkMark, StringComparison.Ordinal))
                    git = Path.GetFullPath(link[LinkMark.Length..], at.FullName);
                if (File.Exists(Path.Combine(git, "HEAD"))) return new GitRepository(at.FullName, git);
            }
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            // As good as none.
        }

        return null;
    }

    /// <summary>Makes a folder a repository. One that is in a repository already stays a part of that.</summary>
    public static void Create(string folder, CancellationToken stop)
    {
        if (Find(folder) is null) new GitRepository(folder, Path.Combine(folder, ".git")).Run(stop, null, "init", "--quiet");
    }

    /// <summary>The branch's name, or the start of the commit's hash where no branch is checked out. Read without git.</summary>
    public string? ReadBranch()
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(Folder, "HEAD")).Trim();
            return text.StartsWith(BranchMark, StringComparison.Ordinal) ? text[BranchMark.Length..] : Shortened(text);
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public GitStatus ReadStatus(CancellationToken stop) =>
        ParseStatus(Encoding.UTF8.GetString(Run(stop, null, "status", "--porcelain=v2", "--branch", "--untracked-files=all", "-z")), Root);

    /// <summary>A file as it is in the last commit, or null where it is not in it.</summary>
    public byte[]? ReadCommitted(string path, CancellationToken stop)
    {
        try { return Run(stop, null, "cat-file", "blob", $"HEAD:{Path.GetRelativePath(Root, path).Replace('\\', '/')}"); }
        catch (GitException) { return null; }
    }

    /// <summary>A new file that is gone by now is passed over: git would leave the others as well.</summary>
    public void Stage(IEnumerable<GitFile> files, CancellationToken stop)
    {
        string[] paths = [.. files.Where(static file => file.OnDisk != FileState.Untracked || Path.Exists(file.Path)).Select(static file => file.Path)];
        // Without any, git would take everything there is.
        if (paths.Length > 0) RunOn(paths, stop, "add", "--all");
    }

    public void Unstage(IEnumerable<string> paths, bool hasCommit, CancellationToken stop)
    {
        if (hasCommit) RunOn(paths, stop, "restore", "--staged");
        else RunOn(paths, stop, "rm", "--cached", "--quiet", "-r");
    }

    /// <summary>Makes files on disk what is staged of them.</summary>
    public void Discard(IEnumerable<string> paths, CancellationToken stop) => RunOn(paths, stop, "restore", "--worktree");

    public void Commit(string message, CancellationToken stop) => Run(stop, message, "commit", "--quiet", "--file=-");

    private void RunOn(IEnumerable<string> paths, CancellationToken stop, params string[] arguments) =>
        Run(stop, string.Join('\0', paths.Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))), [.. arguments, "--pathspec-from-file=-", "--pathspec-file-nul"]);

    private byte[] Run(CancellationToken stop, string? input, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
        };
        // A repository may name a program to be asked what changed. One that was only opened does not get to run it.
        foreach (var argument in (string[])["-c", "core.fsmonitor=false", .. arguments]) start.ArgumentList.Add(argument);
        start.Environment["GIT_LITERAL_PATHSPECS"] = "1";
        // Looking does not lock out the person's own git, and nobody is there to be asked for a password.
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception error) { throw new GitException(error.Message); }

        using var ending = stop.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var output = new MemoryStream();
        try
        {
            using (var typed = process.StandardInput) typed.Write(input);
        }
        catch (IOException)
        {
            // It ended without reading: its own error says why.
        }

        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        stop.ThrowIfCancellationRequested();
        if (process.ExitCode == 0) return output.ToArray();
        // It says most of what went wrong in one place, and some of it in the other.
        var said = errors.GetAwaiter().GetResult().Trim();
        if (said.Length == 0) said = Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length).Trim();
        throw new GitException(said.Length > 0 ? said : $"git {arguments[0]}: {process.ExitCode}");
    }

    /// <summary>Reads what "status --porcelain=v2 --branch -z" says.</summary>
    public static GitStatus ParseStatus(string text, string root)
    {
        var (branch, commit, ahead, behind) = (string.Empty, (string?)null, 0, 0);
        var files = new List<GitFile>();
        var entries = text.Split('\0');
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            if (entry.Length < 3) continue;
            switch (entry[0])
            {
                case '#':
                    var words = entry.Split(' ');
                    if (words[1] == "branch.head") branch = string.Join(' ', words[2..]);
                    else if (words[1] == "branch.oid" && words[2] != "(initial)") commit = words[2];
                    else if (words[1] == "branch.ab") (ahead, behind) = (int.Parse(words[2], CultureInfo.InvariantCulture), -int.Parse(words[3], CultureInfo.InvariantCulture));
                    break;
                case '1':
                    files.Add(new GitFile(PathIn(entry, 8), StateOf(entry[2]), StateOf(entry[3])));
                    break;
                case '2':
                    files.Add(new GitFile(PathIn(entry, 9), StateOf(entry[2]), StateOf(entry[3]), Full(entries[++index])));
                    break;
                case 'u':
                    files.Add(new GitFile(PathIn(entry, 10), FileState.Same, FileState.Conflicted));
                    break;
                case '?':
                    files.Add(new GitFile(Full(entry[2..]), FileState.Same, FileState.Untracked));
                    break;
            }
        }

        if (branch == "(detached)" && commit is not null) branch = Shortened(commit);
        return new GitStatus(branch, commit, ahead, behind, [.. files]);

        // The path is the last of an entry's fields, and may have spaces itself.
        string PathIn(string entry, int fields) => Full(entry.Split(' ', fields + 1)[fields]);
        string Full(string path) => Path.GetFullPath(path, root);
    }

    private static FileState StateOf(char letter) => letter switch
    {
        '.' => FileState.Same, 'A' => FileState.Added, 'D' => FileState.Deleted, 'R' or 'C' => FileState.Renamed, 'U' => FileState.Conflicted, _ => FileState.Changed,
    };

    private static string Shortened(string hash) => hash[..Math.Min(ShortHash, hash.Length)];
}

/// <summary>Tells when git wrote something: a commit, a switch of branches, or what is staged.</summary>
public sealed class GitWatcher : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(200);
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;

    public GitWatcher(string folder, Action changed)
    {
        _timer = new Timer(_ => changed());
        _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
        _watcher.Changed += Happened;
        _watcher.Created += Happened;
        _watcher.Renamed += Happened;
        _watcher.EnableRaisingEvents = true;
    }

    private void Happened(object sender, FileSystemEventArgs happened)
    {
        if (!happened.Name!.EndsWith(".lock", StringComparison.Ordinal)) _timer.Change(Quiet, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _timer.Dispose();
    }
}
