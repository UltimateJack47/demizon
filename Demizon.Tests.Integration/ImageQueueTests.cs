using Demizon.Common.Configuration;
using Demizon.Core.Services.FileUpload;
using Demizon.Core.Services.Member;
using Demizon.Core.Services.Storage;
using Demizon.Dal;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Integration;

/// <summary>
/// Obrázky se v celém procesu zpracovávají po jednom. Kritéria: <c>docs/features/disk-optimalizace/README.md</c>.
/// </summary>
/// <remarks>Zámek je statický, takže na něj chvíli čekají i ostatní testy, které nahrávají fotku.</remarks>
public sealed class ImageQueueTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>A connection for each context as in the app, the uploads run at the same time.</summary>
    private readonly FileDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private static FileUploadService Uploads(DemizonContext db, UploadSettings? settings = null)
    {
        var options = new StubOptionsSnapshot<UploadSettings>(settings ?? new UploadSettings());
        return new FileUploadService(options, new StorageQuotaService(db, options));
    }

    private static FileUploadRequest Request(byte[] image) => new()
    {
        Stream = new MemoryStream(image), FileName = "foto", FileExtension = ".jpg", ContentType = "image/jpeg",
        FileSize = image.Length,
    };

    private static FileUploadRequest Jpeg() => Request(CostumeTestData.Jpeg().ToArray());

    [Fact]
    public async Task Galerie_fotka_clena_i_krojarka_cekaji_ve_stejne_fronte_a_bez_transakce()
    {
        await using var galleryDb = _database.NewContext();
        await using var memberDb = _database.NewContext();
        await using var costumeDb = _database.NewContext();
        var member = TestData.Member(login: "fronta");
        memberDb.Members.Add(member);
        await memberDb.SaveChangesAsync();
        var members = new MemberPhotoService(memberDb, Uploads(memberDb), NullLogger<MemberPhotoService>.Instance);

        using var first = new BlockingImage();
        var processing = Task.Run(() => ImageOptimizer.OptimizeAsync(first, Limit));
        await first.Started.WaitAsync(Limit);

        var gallery = Uploads(galleryDb).UploadImageToDbAsync(Jpeg());
        var memberPhoto = members.SetAsync(member.Id, isPublic: true, Jpeg(), member.Id);
        var costume = CostumeTestData.PhotoProcessor(costumeDb).ProcessAsync(CostumeTestData.Jpeg(), member.Id);

        // Bez zámku je takhle malý obrázek hotový za desítky milisekund.
        await Task.Delay(1000);
        Assert.False(gallery.IsCompleted);
        Assert.False(memberPhoto.IsCompleted);
        Assert.False(costume.IsCompleted);
        Assert.Null(memberDb.Database.CurrentTransaction);
        Assert.Null(costumeDb.Database.CurrentTransaction);

        first.Continue();
        await processing.WaitAsync(Limit);
        Assert.True((await gallery.WaitAsync(Limit)).IsSuccessful);
        ResultAssert.Ok(await memberPhoto.WaitAsync(Limit));
        Assert.True((await costume.WaitAsync(Limit)).IsSuccess);
    }

    [Fact]
    public async Task Kdo_odejde_z_fronty_nikoho_nezdrzi()
    {
        await using var db = _database.NewContext();
        await using var costumeDb = _database.NewContext();
        using var first = new BlockingImage();
        var processing = Task.Run(() => ImageOptimizer.OptimizeAsync(first, Limit));
        await first.Started.WaitAsync(Limit);

        using var left = new CancellationTokenSource();
        var gallery = Uploads(db).UploadImageToDbAsync(Jpeg(), left.Token);
        var costume = CostumeTestData.PhotoProcessor(costumeDb).ProcessAsync(CostumeTestData.Jpeg(), 1, ct: left.Token);
        var next = ImageOptimizer.OptimizeAsync(CostumeTestData.Jpeg(), Limit);
        await left.CancelAsync();

        // Skončí hned, první obrázek se pořád zpracovává.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gallery.WaitAsync(Limit));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => costume.WaitAsync(Limit));
        Assert.False(processing.IsCompleted);
        Assert.False(next.IsCompleted);

        first.Continue();
        await processing.WaitAsync(Limit);
        await next.WaitAsync(Limit);
    }

    [Fact]
    public async Task Kdo_ceka_moc_dlouho_dostane_hlasku_a_frontu_neposkodi()
    {
        await using var db = _database.NewContext();
        await using var costumeDb = _database.NewContext();
        var impatient = new UploadSettings { ImageQueueTimeout = TimeSpan.FromMilliseconds(200) };
        using var stuck = new BlockingImage();
        var processing = Task.Run(() => ImageOptimizer.OptimizeAsync(stuck, Limit));
        await stuck.Started.WaitAsync(Limit);

        var gallery = await Uploads(db, impatient).UploadImageToDbAsync(Jpeg()).WaitAsync(Limit);
        var costume = await CostumeTestData.PhotoProcessor(costumeDb, uploads: impatient)
            .ProcessAsync(CostumeTestData.Jpeg(), 1).WaitAsync(Limit);

        Assert.False(processing.IsCompleted);
        Assert.Equal(ImageOptimizer.QueueTimeoutMessage, gallery.ErrorMessage);
        Assert.Equal(ImageOptimizer.QueueTimeoutMessage, costume.Error);

        // Kdo to vzdal, nesmí zámek uvolnit za toho, kdo ho drží.
        var next = ImageOptimizer.OptimizeAsync(CostumeTestData.Jpeg(), Limit);
        await Task.Delay(300);
        Assert.False(next.IsCompleted);
        stuck.Continue();
        await processing.WaitAsync(Limit);
        await next.WaitAsync(Limit);
    }

    [Fact]
    public async Task Po_odmitnutem_obrazku_i_vyjimce_zpracuje_dalsi()
    {
        await using var db = _database.NewContext();

        var rejected = await Uploads(db).UploadImageToDbAsync(Request("tohle neni obrazek"u8.ToArray())).WaitAsync(Limit);
        Assert.Equal("Soubor není platný obrázek.", rejected.ErrorMessage);

        using var broken = new BlockingImage(fail: true);
        broken.Continue();
        await Assert.ThrowsAsync<IOException>(() => ImageOptimizer.OptimizeAsync(broken, Limit).WaitAsync(Limit));

        Assert.True((await Uploads(db).UploadImageToDbAsync(Jpeg()).WaitAsync(Limit)).IsSuccessful);
    }

    /// <summary>Obrázek, jehož zpracování stojí uprostřed čtení, dokud ho test nepustí.</summary>
    private sealed class BlockingImage(bool fail = false) : MemoryStream(CostumeTestData.Jpeg().ToArray())
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _continue = new();

        public Task Started => _started.Task;

        public void Continue() => _continue.Set();

        public override int Read(Span<byte> buffer)
        {
            Wait();
            return base.Read(buffer);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Wait();
            return base.Read(buffer, offset, count);
        }

        private void Wait()
        {
            _started.TrySetResult();
            if (!_continue.Wait(Limit))
                throw new TimeoutException("Test obrázek nepustil dál.");
            if (fail)
                throw new IOException("Čtení selhalo.");
        }
    }
}
