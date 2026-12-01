using Tomlyn;
using Tomlyn.Model;

namespace Skylight.Core.Config;

/// <summary>
/// Reads a TOML file and its tables with user-facing errors (<see cref="ConfigException"/>). Shared by
/// secrets.toml and by each extension's own tables in config.toml.
/// </summary>
public static class TomlReader
{
    public static TomlTable ParseFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new ConfigException($"Config file not found: {path}");
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (IOException ex)
        {
            throw new ConfigException($"Could not read {path}: {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ConfigException($"Could not read {path}: {ex.Message}", ex);
        }

        try
        {
            return TomlSerializer.Deserialize<TomlTable>(text)
                ?? throw new ConfigException($"Invalid TOML in {path}: the document is empty.");
        }
        catch (TomlException ex)
        {
            throw new ConfigException($"Invalid TOML in {path}: {ex.Message}", ex);
        }
    }

    public static TomlTable? Table(TomlTable root, string name)
    {
        if (!root.TryGetValue(name, out var value))
        {
            return null;
        }

        return value as TomlTable ?? throw new ConfigException($"[{name}] must be a table.");
    }

    public static string? GetString(TomlTable? table, string section, string key)
    {
        if (table is null || !table.TryGetValue(key, out var value))
        {
            return null;
        }

        return value as string ?? throw new ConfigException($"[{section}] {key} must be a string.");
    }

    public static string? GetStringEither(TomlTable? table, string section, string underscoreKey, string dashKey)
    {
        return GetString(table, section, underscoreKey) ?? GetString(table, section, dashKey);
    }

    public static string RequireString(TomlTable? table, string section, string key)
    {
        var value = GetString(table, section, key);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ConfigException($"[{section}] {key} is required.");
        }

        return value;
    }

    public static long? GetLong(TomlTable? table, string section, string key)
    {
        if (table is null || !table.TryGetValue(key, out var value))
        {
            return null;
        }

        return value as long? ?? throw new ConfigException($"[{section}] {key} must be an integer.");
    }

    public static int? GetInt(TomlTable? table, string section, string key)
    {
        var value = GetLong(table, section, key);
        if (value is null)
        {
            return null;
        }

        if (value < int.MinValue || value > int.MaxValue)
        {
            throw new ConfigException($"[{section}] {key} is out of range.");
        }

        return (int)value;
    }

    public static bool? GetBool(TomlTable? table, string section, string key)
    {
        if (table is null || !table.TryGetValue(key, out var value))
        {
            return null;
        }

        return value as bool? ?? throw new ConfigException($"[{section}] {key} must be true or false.");
    }

    public static IReadOnlyList<string> RequireStringList(TomlTable? table, string section, string key)
    {
        if (table is null || !table.ContainsKey(key))
        {
            throw new ConfigException($"[{section}] {key} is required.");
        }

        var items = GetStringList(table, section, key);
        if (items.Count == 0)
        {
            throw new ConfigException($"[{section}] {key} must list at least one address.");
        }

        return items;
    }

    /// <summary>An optional array of non-empty strings; a missing key reads as empty.</summary>
    public static IReadOnlyList<string> GetStringList(TomlTable? table, string section, string key)
    {
        if (table is null || !table.TryGetValue(key, out var value))
        {
            return [];
        }

        if (value is not TomlArray array)
        {
            throw new ConfigException($"[{section}] {key} must be an array of strings.");
        }

        var items = new List<string>(array.Count);
        foreach (var element in array)
        {
            if (element is not string text || string.IsNullOrWhiteSpace(text))
            {
                throw new ConfigException($"[{section}] {key} must be an array of non-empty strings.");
            }

            items.Add(text);
        }

        return items;
    }
}
