namespace SizeFit.Core;

/// <summary>
/// Shared security and resource guards for untrusted user files, CLI paths, and temp storage.
/// </summary>
public static class SafetyGuards
{
    public const long MaxInputFileBytes = 512L * 1024 * 1024; // 512 MB cap
    public const int MaxImageDimension = 30_000;
    public const long MaxImagePixels = 100_000_000L; // 100 MP cap to prevent OOM bombs

    private static readonly HashSet<string> AllowedOpenExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".jpg", ".jpeg", ".png"
    };

    public static string NormalizeFullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        return Path.GetFullPath(path.Trim());
    }

    public static bool IsSafeImageDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0) return false;
        if (width > MaxImageDimension || height > MaxImageDimension) return false;
        return (long)width * height <= MaxImagePixels;
    }

    public static bool IsAllowedShellOpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        string ext = Path.GetExtension(path);
        return AllowedOpenExtensions.Contains(ext);
    }

    public static void CleanupStaleTempDirs()
    {
        try
        {
            string baseTemp = Path.Combine(Path.GetTempPath(), "SizeFit");
            if (!Directory.Exists(baseTemp)) return;
            DateTime cutoffUtc = DateTime.UtcNow.AddHours(-24);
            foreach (string dir in Directory.EnumerateDirectories(baseTemp))
            {
                try
                {
                    if (Directory.GetCreationTimeUtc(dir) < cutoffUtc)
                    {
                        Directory.Delete(dir, recursive: true);
                    }
                }
                catch
                {
                    // Ignore locked temp directories belonging to active instances.
                }
            }
        }
        catch
        {
            // Best-effort startup hygiene.
        }
    }
}
