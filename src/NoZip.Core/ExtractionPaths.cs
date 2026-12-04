namespace NoZip.Core;

internal static class ExtractionPaths
{
    public static string NormalizeEntry(string key, bool isDirectory)
    {
        if (string.IsNullOrEmpty(key) || key[0] is '/' or '\\')
            throw UnsafeEntry(key);

        var parts = key.Replace('\\', '/').Split('/');
        var clean = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part is "" or ".")
                continue;
            if (part == ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.Any(c => c < 32 || "<>:\"|?*".Contains(c)))
                throw UnsafeEntry(key);

            var stem = part.Split('.')[0].TrimEnd(' ', '.');
            if (IsDeviceName(stem))
                throw UnsafeEntry(key);
            clean.Add(part);
        }

        if (clean.Count == 0 && !isDirectory)
            throw UnsafeEntry(key);
        if (!isDirectory && key[^1] is '/' or '\\')
            throw UnsafeEntry(key);
        return string.Join(Path.DirectorySeparatorChar, clean);
    }

    public static string DestinationPath(string root, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(path, root, comparison) && !path.StartsWith(prefix, comparison))
            throw UnsafeEntry(relative);
        return path;
    }

    public static void EnsureNoLinks(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Choose a regular file or folder instead of a symbolic link or reparse point: {current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    public static void EnsureDirectory(string path)
    {
        EnsureNoLinks(path);
        Directory.CreateDirectory(path);
        EnsureNoLinks(path);
    }

    private static bool IsDeviceName(string stem)
    {
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CLOCK$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
            return true;
        return stem.Length == 4 &&
            (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
             stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
            "123456789¹²³".Contains(stem[3]);
    }

    private static InvalidDataException UnsafeEntry(string? key) =>
        new($"The archive contains an unsafe Windows extraction path: {key}");
}
