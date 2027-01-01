using System.Collections.Concurrent;
using LibGit2Sharp;

namespace Stalker.Gamma.Services;

public partial class GitService
{
    private static Repository OpenRepository(string path)
    {
        GitOpenSsl.EnsureAvailable();
        return new Repository(path);
    }

    /// <summary>
    /// Whether there's a git repo at <paramref name="path"/>, and not e.g. a folder left by a clone
    /// that was killed before it finished creating the repo
    /// </summary>
    public static bool IsValidRepo(string path)
    {
        GitOpenSsl.EnsureAvailable();
        return Directory.Exists(path) && Repository.IsValid(path);
    }

    public string GetLatestCommitHash(string pathToRepo)
    {
        try
        {
            using var repo = OpenRepository(pathToRepo);
            return repo.Head.Tip.Sha;
        }
        catch (Exception e)
        {
            throw new GitUtilityException(
                $"""
                Error getting latest commit hash
                Path to repo: {pathToRepo}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    public void FetchGitRepo(
        string pathToRepo,
        Action<double>? onProgress = null,
        CancellationToken ct = default
    )
    {
        try
        {
            using var repo = OpenRepository(pathToRepo);
            var remote =
                repo.Network.Remotes["origin"]
                ?? repo.Network.Remotes["Grokitach"]
                ?? throw new InvalidOperationException(
                    "The repo has neither an origin nor a Grokitach remote to fetch from"
                );
            var options = new FetchOptions
            {
                OnTransferProgress = progress =>
                {
                    if (ct.IsCancellationRequested)
                    {
                        return false;
                    }
                    if (progress.TotalObjects > 0)
                    {
                        onProgress?.Invoke(
                            (double)progress.ReceivedObjects / progress.TotalObjects
                        );
                    }
                    return true;
                },
            };
            Commands.Fetch(
                repo,
                remote.Name,
                ["+refs/heads/*:refs/heads/*", "+refs/tags/*:refs/tags/*"],
                options,
                "Fetch updates"
            );
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            throw new GitUtilityException(
                $"""
                Error fetching updates for repo
                Path to repo: {pathToRepo}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    public void CloneGitRepo(
        string outputDir,
        string repoUrl,
        Action<double>? onProgress = null,
        bool bare = false,
        CancellationToken ct = default
    )
    {
        try
        {
            var options = new CloneOptions
            {
                IsBare = bare,
                Checkout = !bare,
                FetchOptions =
                {
                    OnTransferProgress = progress =>
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return false;
                        }
                        if (progress.TotalObjects > 0)
                        {
                            onProgress?.Invoke(
                                (double)progress.ReceivedObjects / progress.TotalObjects
                            );
                        }
                        return true;
                    },
                },
            };
            GitOpenSsl.EnsureAvailable();
            Repository.Clone(repoUrl, outputDir, options);
            using var repo = OpenRepository(outputDir);
            repo.Config.Set("core.longpaths", true);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            throw new GitUtilityException(
                $"""
                Error cloning repo
                Output Dir: {outputDir}
                Repo URL: {repoUrl}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    private record ExtractableBlob(string Path, ObjectId Id, long Size);

    private static void CollectExtractableBlobs(
        Repository repo,
        Tree tree,
        List<ExtractableBlob> blobs,
        Func<string, bool>? includePath = null
    )
    {
        foreach (var entry in tree)
        {
            switch (entry.TargetType)
            {
                case TreeEntryTargetType.Blob when includePath?.Invoke(entry.Path) ?? true:
                    blobs.Add(
                        new ExtractableBlob(
                            entry.Path,
                            entry.Target.Id,
                            repo.ObjectDatabase.RetrieveObjectMetadata(entry.Target.Id).Size
                        )
                    );
                    break;
                case TreeEntryTargetType.Tree:
                    CollectExtractableBlobs(repo, (Tree)entry.Target, blobs, includePath);
                    break;
            }
        }
    }

    /// <param name="includePath">Only extract blobs whose repo relative path this returns true for</param>
    public static async Task ExtractAsync(
        string pathToRepo,
        string outputDir,
        Action<double>? onProgress = null,
        string branch = "main",
        Func<string, bool>? includePath = null,
        CancellationToken ct = default
    )
    {
        try
        {
            List<ExtractableBlob> blobs = [];
            using (var repo = OpenRepository(pathToRepo))
            {
                CollectExtractableBlobs(repo, LookupCommit(repo, branch).Tree, blobs, includePath);
            }
            await Task.Run(() => ExtractBlobs(pathToRepo, outputDir, blobs, onProgress, ct), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            throw new GitUtilityException(
                $"""
                Error extracting repo
                Path to repo: {pathToRepo}
                Output Dir: {outputDir}
                Branch: {branch}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    private static Commit LookupCommit(Repository repo, string branch)
    {
        var branchOrSha = branch is "main" or "dev2" ? $"refs/remotes/origin/{branch}" : branch;
        var gammaLauncherBranch = $"refs/remotes/Grokitach/{branch}";
        return repo.Lookup<Commit>(branchOrSha) ?? repo.Lookup<Commit>(gammaLauncherBranch);
    }

    /// <summary>
    /// The sha of the commit <see cref="ExtractAsync"/> extracts for a branch
    /// </summary>
    public static string GetCommitSha(string pathToRepo, string branch = "main")
    {
        try
        {
            using var repo = OpenRepository(pathToRepo);
            return LookupCommit(repo, branch).Sha;
        }
        catch (Exception e)
        {
            throw new GitUtilityException(
                $"""
                Error getting commit sha
                Path to repo: {pathToRepo}
                Branch: {branch}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    /// <summary>
    /// The text of a file at the top of the commit <see cref="ExtractAsync"/> extracts for a
    /// branch, matching its name ignoring case
    /// </summary>
    /// <returns>The file's text, or null when the commit has no such file</returns>
    public static string? ReadRootFile(string pathToRepo, string branch, string fileName)
    {
        try
        {
            using var repo = OpenRepository(pathToRepo);
            var commit =
                LookupCommit(repo, branch)
                ?? throw new InvalidOperationException($"{branch} isn't in the repo");
            return commit
                .Tree.Where(entry =>
                    entry.TargetType == TreeEntryTargetType.Blob
                    && string.Equals(entry.Name, fileName, StringComparison.OrdinalIgnoreCase)
                )
                .Select(entry => ((Blob)entry.Target).GetContentText())
                .FirstOrDefault();
        }
        catch (Exception e)
        {
            throw new GitUtilityException(
                $"""
                Error reading file
                Path to repo: {pathToRepo}
                Branch: {branch}
                File: {fileName}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    /// <summary>
    /// The sha of the commit a branch or tag is at in the repo at <paramref name="url"/>,
    /// like <c>git ls-remote</c>, or null if it has neither. A full commit sha is returned as
    /// is, because it never moves.
    /// </summary>
    /// <param name="url">A url or path git can fetch from</param>
    /// <param name="branch">The branch, tag or full commit sha</param>
    public static string? GetRemoteCommitSha(string url, string branch)
    {
        try
        {
            GitOpenSsl.EnsureAvailable();
            var refs = Repository
                .ListRemoteReferences(url)
                .Where(x => x.TargetIdentifier is not null)
                .ToDictionary(x => x.CanonicalName, x => x.TargetIdentifier);
            // an annotated tag points at a tag object, and its ^{} entry at the tagged commit
            foreach (
                var name in new[]
                {
                    $"refs/heads/{branch}",
                    $"refs/tags/{branch}^{{}}",
                    $"refs/tags/{branch}",
                }
            )
            {
                if (refs.TryGetValue(name, out var sha))
                {
                    return sha;
                }
            }
            return IsFullSha(branch) ? branch.ToLowerInvariant() : null;
        }
        catch (Exception e)
        {
            throw new GitUtilityException(
                $"""
                Error listing remote references
                Url: {url}
                Branch: {branch}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    private static bool IsFullSha(string value) =>
        value.Length == 40 && value.All(char.IsAsciiHexDigit);

    /// <summary>
    /// The repo relative paths of the files that changed between two commits,
    /// or null if either commit isn't in the repo
    /// </summary>
    public static GitTreeChanges? GetChanges(string pathToRepo, string oldSha, string newSha)
    {
        try
        {
            using var repo = OpenRepository(pathToRepo);
            var oldCommit = repo.Lookup<Commit>(oldSha);
            var newCommit = repo.Lookup<Commit>(newSha);
            if (oldCommit is null || newCommit is null)
            {
                return null;
            }

            List<string> changedPaths = [];
            List<string> deletedPaths = [];
            foreach (var change in repo.Diff.Compare<TreeChanges>(oldCommit.Tree, newCommit.Tree))
            {
                switch (change.Status)
                {
                    case ChangeKind.Unmodified:
                        break;
                    case ChangeKind.Deleted:
                        deletedPaths.Add(change.OldPath);
                        break;
                    case ChangeKind.Renamed:
                        deletedPaths.Add(change.OldPath);
                        changedPaths.Add(change.Path);
                        break;
                    default:
                        changedPaths.Add(change.Path);
                        break;
                }
            }
            return new GitTreeChanges(changedPaths, deletedPaths);
        }
        catch (Exception e)
        {
            throw new GitUtilityException(
                $"""
                Error getting changes between commits
                Path to repo: {pathToRepo}
                Old Sha: {oldSha}
                New Sha: {newSha}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    /// <summary>
    /// The blob ids of the files under a folder in a commit, which are what <c>git hash-object</c>
    /// prints for them, keyed by their path inside the folder with / separators, ignoring case
    /// </summary>
    /// <returns>The blob ids, empty when the folder isn't in the commit, or null when the commit isn't in the repo</returns>
    public static Dictionary<string, string>? GetBlobIds(
        string pathToRepo,
        string sha,
        string folder
    )
    {
        try
        {
            using var repo = OpenRepository(pathToRepo);
            if (repo.Lookup<Commit>(sha) is not { } commit)
            {
                return null;
            }

            var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (commit[folder]?.Target is Tree tree)
            {
                CollectBlobIds(tree, "", ids);
            }
            return ids;
        }
        catch (Exception e)
        {
            throw new GitUtilityException(
                $"""
                Error getting blob ids
                Path to repo: {pathToRepo}
                Sha: {sha}
                Folder: {folder}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    // TreeEntry.Path uses the OS's separator, so the path is built from the names instead
    private static void CollectBlobIds(Tree tree, string prefix, Dictionary<string, string> ids)
    {
        foreach (var entry in tree)
        {
            switch (entry.Target)
            {
                case Blob blob:
                    ids[prefix + entry.Name] = blob.Sha;
                    break;
                case Tree subTree:
                    CollectBlobIds(subTree, $"{prefix}{entry.Name}/", ids);
                    break;
            }
        }
    }

    /// <summary>
    /// The repo relative paths of every file in a commit
    /// </summary>
    public static List<string> GetFilePaths(string pathToRepo, string sha)
    {
        try
        {
            using var repo = OpenRepository(pathToRepo);
            List<string> paths = [];
            CollectBlobPaths(repo.Lookup<Commit>(sha).Tree, paths);
            return paths;
        }
        catch (Exception e)
        {
            throw new GitUtilityException(
                $"""
                Error getting file paths
                Path to repo: {pathToRepo}
                Sha: {sha}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    private static void CollectBlobPaths(Tree tree, List<string> paths)
    {
        foreach (var entry in tree)
        {
            switch (entry.TargetType)
            {
                case TreeEntryTargetType.Blob:
                    paths.Add(entry.Path);
                    break;
                case TreeEntryTargetType.Tree:
                    CollectBlobPaths((Tree)entry.Target, paths);
                    break;
            }
        }
    }

    private static void ExtractBlobs(
        string pathToRepo,
        string outputDir,
        List<ExtractableBlob> blobs,
        Action<double>? onProgress,
        CancellationToken ct
    )
    {
        Directory.CreateDirectory(outputDir);
        foreach (
            var directoryName in blobs
                .Select(blob => Path.GetDirectoryName(Path.Combine(outputDir, blob.Path)))
                .Distinct()
        )
        {
            if (!string.IsNullOrWhiteSpace(directoryName))
            {
                Directory.CreateDirectory(directoryName);
            }
        }

        var extracted = 0;
        Parallel.ForEach(
            // largest first so a big file doesn't start last and leave the other workers idle.
            // NoBuffering hands out one blob at a time in this order instead of in chunks
            Partitioner.Create(
                blobs.OrderByDescending(blob => blob.Size),
                EnumerablePartitionerOptions.NoBuffering
            ),
            // leave half the cores free so the rest of the app (and the machine) stays responsive
            new ParallelOptions
            {
                CancellationToken = ct,
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
            },
            // libgit2 handles aren't safe to share across threads, so each worker opens its own
            () => OpenRepository(pathToRepo),
            (blob, _, repo) =>
            {
                using var content = repo.Lookup<Blob>(blob.Id).GetContentStream();
                using var file = File.Create(Path.Combine(outputDir, blob.Path));
                content.CopyTo(file);
                onProgress?.Invoke((double)Interlocked.Increment(ref extracted) / blobs.Count);
                return repo;
            },
            repo => repo.Dispose()
        );
    }
}

public record GitTreeChanges(
    IReadOnlyList<string> ChangedPaths,
    IReadOnlyList<string> DeletedPaths
);

public class GitUtilityException(string msg, Exception innerException)
    : Exception(msg, innerException);
