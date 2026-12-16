using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

public sealed class LinuxDeploymentRecord
{
    public string GameKey { get; set; } = "";
    public string GameName { get; set; } = "";
    public ManagedComponentKind Component { get; set; }
    public string BinaryDirectory { get; set; } = "";
    public string? SourceUrl { get; set; }
    public string? Version { get; set; }
    public DateTime InstalledAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>
    /// When the ledger last saved this record (stamped by <see cref="LinuxDeploymentRecordStore.Upsert"/>): an update in
    /// place (DX9 migration, swaps) keeps <see cref="InstalledAtUtc"/> but moves this, so start-up recovery can tell a
    /// record committed after a journaled step. Records saved before this field existed read null.
    /// </summary>
    public DateTime? SavedAtUtc { get; set; }
    /// <summary>
    /// w15/tune (Sol r1 S5): this install's identity, given by the ledger the first time the record is saved and kept by every
    /// later save of the same game and component (updates, swaps, repairs); a removal and a new install get a new one. Older
    /// records read null until their next save.
    /// </summary>
    public string? InstallId { get; set; }
    public List<LinuxDeployedFile> Files { get; set; } = [];
    public List<string> DirectoriesCreatedByRhi { get; set; } = [];
    public WineOverrideRecord? WineOverride { get; set; }
    /// <summary>Additional per-component Wine overrides (for example ReShade shader compiler compatibility). Old records deserialize as an empty list.</summary>
    public List<WineOverrideRecord> AdditionalWineOverrides { get; set; } = [];
    /// <summary>
    /// Other registry values the component set in the prefix (#92: the Vulkan implicit-layer registration in
    /// <c>system.reg</c>), restored on removal while they still hold RHI's value. Old records deserialize as an empty list.
    /// </summary>
    public List<WineRegistryValueRecord> RegistryValues { get; set; } = [];
    /// <summary>Small component-specific state used for safe updates/rollback. Missing keys are treated conservatively for old records.</summary>
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What is installed, for "did this change?" questions (Update All's updated count, update history): the
    /// version plus each RHI-owned payload file and its hash. Install time, operation ids in metadata and files the
    /// user may edit (configs) are left out, so re-deploying the same payload compares equal (#113). Hashes compare
    /// case-insensitively: older records hold lower-case hex, the w2/trust toolkit writes upper case.
    /// </summary>
    public static string PayloadFingerprint(LinuxDeploymentRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var files = record.Files
            .Where(file => !file.AllowUserChanges)
            .Select(file => $"{file.Path}\t{file.Sha256?.Trim().ToUpperInvariant()}")
            .Order(StringComparer.Ordinal);
        return string.Join("\n", files.Prepend(record.Version ?? string.Empty));
    }
}

public sealed class LinuxDeployedFile
{
    public string Path { get; set; } = "";
    public bool ExistedBeforeInstall { get; set; }
    public string? Sha256 { get; set; }
    /// <summary>True for configuration files that the user or another RHI component may legitimately edit after installation.</summary>
    public bool AllowUserChanges { get; set; }
}

public sealed class WineOverrideRecord
{
    public string DllName { get; set; } = "";
    public string? PreviousValue { get; set; }
    /// <summary>
    /// True when <see cref="PreviousValue"/> is a non-string value's raw registry text (<c>hex(2):…</c> with its
    /// continuation lines, <c>dword:…</c>): restored in its original type. Older records read false (a string).
    /// </summary>
    public bool PreviousValueIsRaw { get; set; }
    public bool ChangedByRhi { get; set; }
    /// <summary>True only when RHI had to create the target DllOverrides registry section.</summary>
    public bool SectionCreatedByRhi { get; set; }
    public string? ApplicationName { get; set; }

    /// <summary>
    /// The value RHI wrote (#30). Restore acts only while the override still holds it, so a value the user or
    /// another tool set later survives uninstall. Records written before this field existed read null, which
    /// means <see cref="WineDllOverrideService.RhiValue"/>: the only value RHI has ever written.
    /// </summary>
    public string? WrittenValue { get; set; }
}
