using System;
using System.IO;

namespace Torpedia.ModLoader;

/// <summary>
/// Read-only snapshot of a mod's metadata (from <c>mod.toml</c>) and filesystem paths.
/// All properties are immutable (get-only) once constructed.
/// </summary>
public sealed class ModMetadata
{
    /// <summary>Unique lowercase mod identifier from <c>mod.toml</c> (e.g. "double_click_harvest").</summary>
    public string Id { get; }

    /// <summary>Human-readable display name from <c>mod.toml</c> (e.g. "Double-Click Harvest").</summary>
    public string Name { get; }

    /// <summary>Semantic version string from <c>mod.toml</c> (e.g. "0.1.0").</summary>
    public string Version { get; }

    /// <summary>Optional author string from <c>mod.toml</c> (empty string if omitted).</summary>
    public string Author { get; }

    /// <summary>Optional description from <c>mod.toml</c> (empty string if omitted).</summary>
    public string Description { get; }

    /// <summary>Full path to this mod's root folder (the folder containing <c>mod.toml</c>).</summary>
    public string DirectoryPath { get; }

    /// <summary>Full path to this mod's <c>Assemblies</c> subfolder where C# DLLs are placed.</summary>
    public string AssembliesPath { get; }

    public ModMetadata(
        string id,
        string name,
        string version,
        string? author,
        string? description,
        string directoryPath)
    {
        // "??" is C#'s null-coalescing operator: use the right-hand value if the left-hand value is null.
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Name = string.IsNullOrWhiteSpace(name) ? id : name;
        Version = string.IsNullOrWhiteSpace(version) ? "0.0.0" : version;
        Author = author ?? string.Empty;
        Description = description ?? string.Empty;
        DirectoryPath = directoryPath ?? string.Empty;
        AssembliesPath = string.IsNullOrEmpty(DirectoryPath)
            ? string.Empty
            : Path.Combine(DirectoryPath, "Assemblies");
    }

    /// <summary>
    /// Resolves a relative path (such as <c>"config.toml"</c> or <c>"Data/my_file.xml"</c>)
    /// inside this mod's root directory into a full absolute path.
    /// </summary>
    public string GetPath(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
            return DirectoryPath;
        return Path.GetFullPath(Path.Combine(DirectoryPath, relativePath));
    }

    public override string ToString() => $"{Name} ({Id} v{Version})";
}
