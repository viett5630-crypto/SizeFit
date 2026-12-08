namespace SizeFit.Core;

public enum FitStatus
{
    Success,
    AlreadyUnderLimit,
    NotReached,
    Cancelled,
    ReadError,
    WriteError,
    UnsupportedFormat,
    InvalidOrCorruptFile,
    ProtectedPdf,
    CompressorError
}

public enum FitFileKind
{
    Unknown,
    Jpeg,
    Png,
    Pdf
}

public sealed record FitProgress(
    string Message,
    int? AttemptIndex = null,
    int? TotalAttempts = null
);

public sealed record FitResult(
    FitStatus Status,
    FitFileKind FileKind,
    string InputPath,
    long OriginalBytes,
    long LimitBytes,
    long? ResultBytes,
    string? UsableOutputPath,
    string? PendingSmallestTempPath,
    string Reason,
    string? ConfigUsed = null,
    bool CanRasterizeFallback = false,
    bool IsRasterized = false,
    bool ConvertedPngToJpeg = false
)
{
    public bool IsSuccess => Status is FitStatus.Success or FitStatus.AlreadyUnderLimit;
}
