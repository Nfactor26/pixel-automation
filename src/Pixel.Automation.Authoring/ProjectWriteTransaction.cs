using System.Security.Cryptography;
using System.Text.Json;

namespace Pixel.Automation.Authoring;

/// <summary>Serializes local authoring and journals the old bytes before publishing a verified stage.</summary>
internal sealed class ProjectWriteTransaction(string project)
{
    internal const string LockName = ".pixel-authoring.lock";
    internal const string DirectoryName = ".pixel-authoring-transaction";
    private string TransactionRoot => Path.Combine(project, DirectoryName);
    private string JournalPath => Path.Combine(TransactionRoot, "journal.json");

    internal sealed record Entry(string Path, string? Before, string? After);
    internal sealed record Journal(string Version, List<Entry> Files, List<string> NewDirectories);

    internal FileStream Lock()
    {
        ApplicationAuthoringService.ValidateNoLinks(project);
        var file = Path.Combine(project, LockName);
        try
        {
            return new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (IOException) when (File.Exists(file))
        {
            throw new AuthoringException("PROJECT_BUSY", "Another authoring operation holds the project lock.");
        }
    }

    internal void RequireClean()
    {
        if (Directory.Exists(TransactionRoot) || File.Exists(TransactionRoot))
            throw new AuthoringException("PROJECT_RECOVERY_REQUIRED",
                $"A prior write left recovery files at '{TransactionRoot}'. Run project-recover before continuing.");
    }

    internal void Publish(string stage, string version, List<Entry> files, Action<int>? afterPublish = null)
    {
        if (files.Count == 0) return;
        RequireClean();
        var newDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in files)
        {
            var destination = Resolve(entry.Path, version);
            if (HashIfPresent(destination) != entry.Before)
                throw new AuthoringException("STALE_REVISION", $"'{entry.Path}' changed before publication. Plan the edit again.");
            for (var parent = Path.GetDirectoryName(destination)!; !Directory.Exists(parent); parent = Path.GetDirectoryName(parent)!)
                newDirectories.Add(Path.GetRelativePath(project, parent).Replace('\\', '/'));
        }
        var journal = new Journal(version, files, newDirectories.OrderByDescending(path => path.Length).ToList());
        Directory.CreateDirectory(TransactionRoot);
        try
        {
            for (var index = 0; index < files.Count; index++)
            {
                var entry = files[index];
                if (entry.Before != null)
                {
                    var backup = Backup(index);
                    CopyDurably(Resolve(entry.Path, version), backup);
                    if (HashIfPresent(backup) != entry.Before)
                        throw new AuthoringException("STALE_REVISION", $"'{entry.Path}' changed while preparing its backup.");
                }
            }
            var pending = Path.Combine(TransactionRoot, "journal.pending");
            using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(file, journal, SpecJson.Options);
                file.Flush(flushToDisk: true);
            }
            File.Move(pending, JournalPath);

            for (var index = 0; index < files.Count; index++)
            {
                var entry = files[index];
                var destination = Resolve(entry.Path, version);
                if (HashIfPresent(destination) != entry.Before)
                    throw new AuthoringException("STALE_REVISION", $"'{entry.Path}' changed during publication.");
                if (entry.After == null)
                {
                    File.Delete(destination);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    var source = Path.Combine(stage, entry.Path);
                    // Flush the staged bytes before the rename so a recoverable journal never points at a partial write.
                    using (var stagedFile = new FileStream(source, FileMode.Open, FileAccess.Write))
                        stagedFile.Flush(flushToDisk: true);
                    File.Move(source, destination, overwrite: entry.Before != null);
                }
                afterPublish?.Invoke(index + 1);
            }
            // Removing the journal is the commit point. Recovery can clean leftover backups after this.
            File.Delete(JournalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AuthoringException)
        {
            try
            {
                Recover();
            }
            catch (Exception recovery) when (recovery is IOException or UnauthorizedAccessException or AuthoringException)
            {
                throw new AuthoringException("PROJECT_RECOVERY_REQUIRED",
                    $"Write failed ({ex.Message}). Recovery is pending in '{TransactionRoot}': {recovery.Message}");
            }
            if (ex is AuthoringException) throw;
            throw new AuthoringException("PROJECT_WRITE_FAILED", $"Write failed and the project was restored: {ex.Message}");
        }
        try { CleanUp(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AuthoringException)
        {
            throw new AuthoringException("PROJECT_RECOVERY_REQUIRED",
                $"The update committed. Run project-recover to remove the remaining backups: {ex.Message}");
        }
    }

    internal int Recover()
    {
        if (!Directory.Exists(TransactionRoot))
        {
            if (File.Exists(TransactionRoot))
                throw new AuthoringException("RECOVERY_INVALID", $"Expected a recovery directory at '{TransactionRoot}'.");
            return 0;
        }
        ValidateRecoveryDirectory();
        if (!File.Exists(JournalPath))
        {
            CleanUp();
            return 0;
        }
        Journal journal;
        try { journal = SpecJson.Read<Journal>(JournalPath); }
        catch (JsonException ex)
        {
            throw new AuthoringException("RECOVERY_INVALID", $"Cannot read the project journal: {ex.Message}");
        }
        if (!Version.TryParse(journal.Version, out var version) || version.ToString() != journal.Version ||
            journal.Files == null || journal.NewDirectories == null ||
            journal.Files.Any(entry => entry == null || (entry.After != null && !IsHash(entry.After)) ||
                (entry.Before != null && !IsHash(entry.Before))) ||
            journal.Files.Select(entry => entry.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != journal.Files.Count)
            throw new AuthoringException("RECOVERY_INVALID", "The project journal is invalid.");

        // Check all live states and backups before restoring anything.
        for (var index = 0; index < journal.Files.Count; index++)
        {
            var entry = journal.Files[index];
            CheckRecoverable(entry, journal.Version);
            if (entry.Before != null && HashIfPresent(Backup(index)) != entry.Before)
                throw new AuthoringException("RECOVERY_INVALID", $"Backup for '{entry.Path}' is missing or corrupt.");
        }
        foreach (var directory in journal.NewDirectories) _ = Resolve(directory, journal.Version);
        var restored = 0;
        for (var index = journal.Files.Count - 1; index >= 0; index--)
        {
            var entry = journal.Files[index];
            if (!CheckRecoverable(entry, journal.Version)) continue;
            var destination = Resolve(entry.Path, journal.Version);
            if (entry.Before == null) File.Delete(destination);
            else
            {
                var temporary = Path.Combine(TransactionRoot, "restore.tmp");
                File.Delete(temporary);
                CopyDurably(Backup(index), temporary);
                File.Move(temporary, destination, overwrite: true);
            }
            restored++;
        }
        foreach (var directory in journal.NewDirectories)
        {
            var path = Resolve(directory, journal.Version);
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
        }
        File.Delete(JournalPath);
        CleanUp();
        return restored;
    }

    private bool CheckRecoverable(Entry entry, string version)
    {
        var current = HashIfPresent(Resolve(entry.Path, version));
        if (current == entry.Before) return false;
        if (current == entry.After) return true;
        throw new AuthoringException("RECOVERY_CONFLICT",
            $"'{entry.Path}' was changed outside the interrupted transaction. Preserve the file and inspect the recovery journal.");
    }

    private string Resolve(string relative, string version)
    {
        var projectMetadata = relative is ".pixel-authoring-cases.json" or "provenance.json";
        if (string.IsNullOrWhiteSpace(relative) ||
            (!projectMetadata && !relative.StartsWith(version + "/", StringComparison.Ordinal)) ||
            relative.Contains(':') || relative.Contains('\\') ||
            relative.Split('/').Any(part => part is "" or "." or ".." || part.TrimEnd(' ', '.') != part))
            throw new AuthoringException("RECOVERY_INVALID", $"Invalid project journal path '{relative}'.");
        var destination = Path.Combine(project, relative);
        ApplicationAuthoringService.ValidateNoLinks(destination);
        return destination;
    }

    private string Backup(int index) => Path.Combine(TransactionRoot, $"{index:D6}.bak");

    private void ValidateRecoveryDirectory()
    {
        ApplicationAuthoringService.ValidateNoLinks(TransactionRoot);
        foreach (var entry in new DirectoryInfo(TransactionRoot).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                (entry.Name is not ("journal.json" or "journal.pending" or "restore.tmp") &&
                 !(entry.Name.EndsWith(".bak", StringComparison.Ordinal) && int.TryParse(entry.Name[..^4], out _))))
                throw new AuthoringException("RECOVERY_INVALID", $"Unexpected recovery file '{entry.FullName}'.");
        }
    }

    private void CleanUp()
    {
        ValidateRecoveryDirectory();
        foreach (var file in Directory.EnumerateFiles(TransactionRoot)) File.Delete(file);
        Directory.Delete(TransactionRoot);
    }

    private static void CopyDurably(string source, string destination)
    {
        using var input = File.OpenRead(source);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    internal static string? HashIfPresent(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Project path '{path}' is a link or junction.");
        if ((attributes & FileAttributes.Directory) != 0)
            throw new AuthoringException("PROJECT_WRITE_CONFLICT", $"Expected a file at '{path}', found a directory.");
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool IsHash(string? value) => value?.Length == 64 && value.All(Uri.IsHexDigit);
}
