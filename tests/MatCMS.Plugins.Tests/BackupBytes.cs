using MatCMS.Services;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// A backup as bytes, for tests that look into one or change it. Only here: the application itself writes and reads backups as
/// files (<see cref="BackupStreamingTests"/> says why), so the comfortable version must not exist in it.
/// </summary>
internal static class BackupBytes
{
    public static async Task<byte[]> ExportAsync(this ContentTransferService transfer, ContentTransferService.BackupOptions options)
    {
        using var ms = new MemoryStream();
        await transfer.ExportAsync(ms, options);
        return ms.ToArray();
    }

    public static Task<string> ImportAsync(this ContentTransferService transfer, byte[] backup) =>
        transfer.ImportAsync(new MemoryStream(backup));

    public static ContentTransferService.BackupInfo Inspect(this ContentTransferService transfer, byte[] backup) =>
        transfer.InspectAsync(new MemoryStream(backup)).GetAwaiter().GetResult();
}
