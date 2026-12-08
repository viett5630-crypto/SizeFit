namespace SizeFit.Core;

public sealed record BatchItemProgress(
    int Index,
    int Total,
    string InputPath,
    FitResult Result
);

public sealed record BatchSummary(
    int Total,
    int Succeeded,
    int AlreadyUnderLimit,
    int NotReached,
    int Failed,
    bool WasCancelled,
    string OutputDirectory,
    IReadOnlyList<FitResult> Results
);

/// <summary>
/// Compresses multiple JPEG, PNG, and PDF files sequentially using FitService
/// into a dedicated non-overwriting output folder.
/// </summary>
public sealed class BatchFitService
{
    private readonly string? _explicitQpdfPath;

    public BatchFitService(string? explicitQpdfPath = null)
    {
        _explicitQpdfPath = explicitQpdfPath;
    }

    public static IReadOnlyList<string> CollectSupportedFiles(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var collected = new List<string>();

        foreach (string raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full = SafetyGuards.NormalizeFullPath(raw);

            if (Directory.Exists(full))
            {
                foreach (string f in Directory.EnumerateFiles(full, "*.*", SearchOption.TopDirectoryOnly))
                {
                    if (FitService.DetectKind(f) != FitFileKind.Unknown && seen.Add(f))
                    {
                        collected.Add(f);
                    }
                }
            }
            else if (File.Exists(full) && FitService.DetectKind(full) != FitFileKind.Unknown && seen.Add(full))
            {
                collected.Add(full);
            }
        }

        return collected;
    }

    public BatchSummary RunBatch(
        IReadOnlyList<string> inputFiles,
        long limitBytes,
        string outputDirectory,
        IProgress<BatchItemProgress>? itemCompleted = null,
        IProgress<(int Index, string Message)>? itemStatus = null,
        CancellationToken cancellationToken = default)
    {
        string outDir = SafetyGuards.NormalizeFullPath(outputDirectory);
        Directory.CreateDirectory(outDir);

        var results = new List<FitResult>(inputFiles.Count);
        int succeeded = 0, alreadyUnder = 0, notReached = 0, failed = 0;
        bool cancelled = false;

        using var service = new FitService(_explicitQpdfPath);

        for (int i = 0; i < inputFiles.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            string file = SafetyGuards.NormalizeFullPath(inputFiles[i]);
            var stepProgress = new Progress<FitProgress>(p => itemStatus?.Report((i, p.Message)));
            FitResult res = service.Run(file, limitBytes, stepProgress, cancellationToken,
                rasterFallbackOnly: false, explicitOutputDirectory: outDir);

            results.Add(res);

            switch (res.Status)
            {
                case FitStatus.Success:
                    succeeded++;
                    break;
                case FitStatus.AlreadyUnderLimit:
                    alreadyUnder++;
                    break;
                case FitStatus.NotReached:
                    service.DiscardPendingTemp();
                    notReached++;
                    break;
                case FitStatus.Cancelled:
                    cancelled = true;
                    break;
                default:
                    failed++;
                    break;
            }

            itemCompleted?.Report(new BatchItemProgress(i, inputFiles.Count, file, res));
            if (cancelled) break;
        }

        return new BatchSummary(
            inputFiles.Count,
            succeeded,
            alreadyUnder,
            notReached,
            failed,
            cancelled,
            outDir,
            results
        );
    }
}
