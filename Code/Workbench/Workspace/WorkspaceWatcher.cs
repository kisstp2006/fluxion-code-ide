// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Client;

namespace Fluxion.Code.Workbench.Workspace;

/// <summary>What changed below the root: files with new contents, and folders with other entries.</summary>
public sealed record WorkspaceChanges(HashSet<string> Files, HashSet<string> Folders)
{
    /// <summary>More happened than the system could tell: everything has to be read again.</summary>
    public bool Everything { get; set; }
    /// <summary>The files and folders that came, went or have another name.</summary>
    public HashSet<string> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Whether what the projects are made of was written: their own files, or what they share.</summary>
    public bool Projects { get; set; }
}

/// <summary>Tells of changes below a folder, a little after the last of a burst.</summary>
public sealed class WorkspaceWatcher : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(250);
    private const int BufferBytes = 64 * 1024;
    private readonly FileSystemWatcher _watcher;
    private readonly ExcludedFolders _excluded;
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private WorkspaceChanges _changes = Nothing();

    public WorkspaceWatcher(string root, ExcludedFolders excluded, Action<WorkspaceChanges> changed)
    {
        _excluded = excluded;
        _timer = new Timer(_ =>
        {
            WorkspaceChanges changes;
            lock (_gate) (changes, _changes) = (_changes, Nothing());
            changed(changes);
        });
        _watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = BufferBytes,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _watcher.Changed += (_, happened) => Add(happened.FullPath, null);
        _watcher.Created += (_, happened) => Add(happened.FullPath, happened.FullPath);
        _watcher.Deleted += (_, happened) => Add(null, happened.FullPath);
        _watcher.Renamed += (_, happened) =>
        {
            Add(null, happened.OldFullPath);
            Add(happened.FullPath, happened.FullPath);
        };
        _watcher.Error += (_, _) =>
        {
            lock (_gate) _changes.Everything = true;
            _timer.Change(Quiet, Timeout.InfiniteTimeSpan);
        };
        _watcher.EnableRaisingEvents = true;
    }

    private static WorkspaceChanges Nothing() => new(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));

    private void Add(string? file, string? entry)
    {
        if (_excluded.Hold(_watcher.Path, file ?? entry!)) return;
        lock (_gate)
        {
            if (file is not null) _changes.Files.Add(file);
            if (entry is not null)
            {
                _changes.Entries.Add(entry);
                _changes.Folders.Add(Path.GetDirectoryName(entry)!);
            }

            _changes.Projects |= ProjectTarget.IsPartOfOne(file ?? entry!);
        }

        _timer.Change(Quiet, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _timer.Dispose();
    }
}
