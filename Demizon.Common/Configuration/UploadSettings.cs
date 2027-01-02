namespace Demizon.Common.Configuration;

public class UploadSettings
{
    /// <summary>Max size of a single uploaded file (default 25 MB).</summary>
    public long MaxFileBytes { get; set; } = 25L * 1024 * 1024;

    /// <summary>
    /// Max total <c>Files.FileSize</c> sum stored in SQLite BLOBs.
    /// Default 2 GB leaves headroom on a 10 GB Stardust disk for OS, image, WAL, and growth.
    /// </summary>
    public long MaxTotalStorageBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Max number of rows in the Files table (default 2 000).</summary>
    public int MaxFileCount { get; set; } = 2_000;

    /// <summary>How long an image waits for the others to be processed before the upload is refused.</summary>
    public TimeSpan ImageQueueTimeout { get; set; } = TimeSpan.FromMinutes(1);
}
