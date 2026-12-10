using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VeKit.Services
{
    public sealed record DiagnosticBundleResult(
        string OutputZipPath,
        int IncludedFileCount,
        long ZipSizeBytes,
        IReadOnlyList<string> IncludedEntries);

    public interface IDiagnosticBundleService
    {
        Task<DiagnosticBundleResult> ExportAsync(string outputZipPath, CancellationToken ct = default);
    }
}
