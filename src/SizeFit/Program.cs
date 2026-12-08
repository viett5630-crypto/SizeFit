using SizeFit.Core;
using SizeFit.UI;

namespace SizeFit;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        SafetyGuards.CleanupStaleTempDirs();

        // Optional CLI mode using the exact same FitService: SizeFit.exe "<file>" --max 2MB
        if (args.Length >= 2 && TryParseCliArgs(args, out string? filePath, out long limitBytes))
        {
            string normalized = SafetyGuards.NormalizeFullPath(filePath!);
            using var service = new FitService();
            var result = service.Run(normalized, limitBytes);
            Console.WriteLine($"{result.Status}: {result.Reason} | Original={result.OriginalBytes} | Result={result.ResultBytes} | Path={result.UsableOutputPath}");
            return result.IsSuccess ? 0 : 1;
        }

        string? initialFile = args.Length == 1 && File.Exists(args[0])
            ? SafetyGuards.NormalizeFullPath(args[0])
            : null;
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(initialFile));
        return 0;
    }

    private static bool TryParseCliArgs(string[] args, out string? filePath, out long limitBytes)
    {
        filePath = null;
        limitBytes = 0;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--max" or "-m" && i + 1 < args.Length)
            {
                string raw = args[++i].Trim().ToUpperInvariant().Replace("MB", "").Trim().Replace(',', '.');
                if (double.TryParse(raw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double mb) && mb > 0)
                {
                    limitBytes = (long)Math.Floor(mb * 1_000_000.0);
                }
            }
            else if (!args[i].StartsWith('-'))
            {
                filePath = args[i];
            }
        }
        return !string.IsNullOrWhiteSpace(filePath) && limitBytes > 0;
    }
}
