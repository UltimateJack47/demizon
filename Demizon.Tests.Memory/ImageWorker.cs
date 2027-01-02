using System.Diagnostics;
using System.Globalization;
using Demizon.Common.Configuration;
using Demizon.Core.Extensions;
using Demizon.Core.Services.FileUpload;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Demizon.Tests.Memory;

/// <summary>
/// Měřený proces: zpracuje fotky stejnou cestou jako aplikace a vypíše špičku paměti a důvod odmítnutí. Argumenty: počet
/// souběžných nahrání a cesta k fotce.
/// </summary>
internal static class ImageWorker
{
    public static async Task<int> Main(string[] args)
    {
        // Nastaví strop alokátoru stejně jako aplikace.
        new ServiceCollection().AddCoreServices();

        var parallel = int.Parse(args[0], CultureInfo.InvariantCulture);
        var path = args[1];

        // JIT a první dekódování do základu nepatří.
        await UploadAsync(new MemoryStream(WarmUpPhoto()));
        var baseline = WorkingSet().Current;

        using var start = new Barrier(parallel);
        var uploads = Enumerable.Range(0, parallel).Select(_ => Task.Factory.StartNew(async () =>
        {
            start.SignalAndWait();
            await using var file = System.IO.File.OpenRead(path);
            return await UploadAsync(file);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap());
        var results = await Task.WhenAll(uploads);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{baseline} {WorkingSet().Peak} {results.Count(r => r.IsSuccessful)}"));
        Console.WriteLine(results[0].ErrorMessage);
        return 0;
    }

    private static Task<FileUploadResult> UploadAsync(Stream stream) =>
        new FileUploadService(new Settings()).UploadImageToDbAsync(new FileUploadRequest
        {
            Stream = stream, FileName = "foto", FileExtension = ".jpg", ContentType = "image/jpeg",
            FileSize = stream.Length,
        });

    private static byte[] WarmUpPhoto()
    {
        using var image = new Image<Rgb24>(1600, 1200, new Rgb24(155, 26, 26));
        using var stream = new MemoryStream();
        image.SaveAsJpeg(stream);
        return stream.ToArray();
    }

    private static (long Current, long Peak) WorkingSet()
    {
        using var process = Process.GetCurrentProcess();
        return (process.WorkingSet64, process.PeakWorkingSet64);
    }

    private sealed class Settings : IOptionsSnapshot<UploadSettings>
    {
        public UploadSettings Value { get; } = new();
        public UploadSettings Get(string? name) => Value;
    }
}
