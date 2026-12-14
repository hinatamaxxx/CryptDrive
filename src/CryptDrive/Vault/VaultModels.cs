using System.Collections.Concurrent;

namespace CryptDrive.Vault;

public sealed class VaultIndex
{
    public ConcurrentDictionary<string, VaultEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// An item of a vault as the vault's backends show it. <see cref="Revision"/> is the version of a file's encrypted file
/// (its content version at the storage: contract D's remote revision) and <see cref="ObjectId"/> the storage's object
/// that holds it (contract D's remote id: a common ancestor is bound to both); null for a folder or where unknown.
/// </summary>
public sealed record VaultEntry(
    string Path,
    bool IsDirectory,
    long PlaintextSize,
    DateTimeOffset ModifiedUtc,
    string? Revision = null,
    string? ObjectId = null);
