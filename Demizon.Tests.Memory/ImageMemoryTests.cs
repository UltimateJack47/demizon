using System.Diagnostics;
using System.Globalization;
using Xunit.Abstractions;

namespace Demizon.Tests.Memory;

/// <summary>
/// Paměť zpracování fotek, měřená zvenku na samostatném procesu (<see cref="ImageWorker"/>): v testovacím
/// procesu by se do ní počítal xUnit i výroba fotek.
/// </summary>
/// <remarks>
/// Strop 128 MB v <c>AddCoreServices</c> platí pro <b>jeden buffer</b> ImageSharpu, ne pro proces. Souběžná
/// nahrání drží na uzdě až fronta v <c>ImageOptimizer</c>. Limity proto vycházejí z měření, tabulka je
/// v <c>docs/testing-plan.md</c>.
/// </remarks>
public class ImageMemoryTests(ITestOutputHelper output)
{
    private const int AllocatorLimitMb = 128;

    [Fact]
    public async Task Jedna_fotka_z_mobilu_se_vejde_do_128_MB_i_s_celym_procesem()
    {
        var run = await MeasureAsync("24 Mpx JPEG", parallel: 1, path => TestPhotos.SaveJpeg(path, 6000, 4000, noise: 40));

        Assert.Equal(1, run.Stored);
        Assert.InRange(run.PeakMb, 1, AllocatorLimitMb);
    }

    /// <summary>Běžný případ po vystoupení. Vejde se i bez fronty, tu hlídá test čtyř PNG níž.</summary>
    [Fact]
    public async Task Ctyri_fotky_z_mobilu_naraz_se_vejdou_do_160_MB()
    {
        var run = await MeasureAsync("24 Mpx JPEG", parallel: 4, path => TestPhotos.SaveJpeg(path, 6000, 4000, noise: 40));

        Assert.Equal(4, run.Stored);
        Assert.InRange(run.PeakMb, 1, 160);
    }

    /// <summary>PNG se zmenšit při dekódování neumí, celý rastr (tady 120 MB) je nejhorší případ pod stropem.</summary>
    [Fact]
    public async Task Png_tesne_pod_stropem_stoji_strop_a_malou_rezervu()
    {
        var run = await MeasureAsync("42 Mpx PNG", parallel: 1, path => TestPhotos.SavePng(path, 7500, 5600));

        Assert.Equal(1, run.Stored);
        Assert.InRange(run.GrowthMb, 1, AllocatorLimitMb + 32);
    }

    /// <summary>Jedno takové PNG přidá asi 120 MB, čtyři souběžně zpracovaná by přidala skoro 500 MB.</summary>
    [Fact]
    public async Task Ctyri_png_tesne_pod_stropem_naraz_stoji_skoro_jako_jedno()
    {
        var run = await MeasureAsync("42 Mpx PNG", parallel: 4, path => TestPhotos.SavePng(path, 7500, 5600));

        Assert.Equal(4, run.Stored);
        Assert.InRange(run.GrowthMb, 1, AllocatorLimitMb + 64);
    }

    [Fact]
    public async Task Png_nad_stropem_se_odmitne_driv_nez_pamet_zabere()
    {
        var run = await MeasureAsync("50 Mpx PNG", parallel: 1, path => TestPhotos.SavePng(path, 8192, 6144));

        Assert.Equal(0, run.Stored);
        Assert.Contains("příliš", run.Error);
        Assert.InRange(run.GrowthMb, 0, 32);
    }

    private sealed record Measurement(long BaselineMb, long PeakMb, int Stored, string Error)
    {
        public long GrowthMb => PeakMb - BaselineMb;
    }

    private async Task<Measurement> MeasureAsync(string name, int parallel, Action<string> savePhoto)
    {
        var photo = Path.GetTempFileName();
        try
        {
            savePhoto(photo);
            using var worker = Process.Start(new ProcessStartInfo("dotnet",
                [typeof(ImageWorker).Assembly.Location, parallel.ToString(CultureInfo.InvariantCulture), photo])
            {
                RedirectStandardOutput = true, RedirectStandardError = true,
                // glibc keeps large freed blocks per thread, which would count images that are long gone.
                // The production image is Alpine (musl), where the setting does nothing, same as on Windows.
                Environment = { ["MALLOC_MMAP_THRESHOLD_"] = "131072" },
            })!;
            var stdout = worker.StandardOutput.ReadToEndAsync();
            var stderr = worker.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            try
            {
                await worker.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                worker.Kill();
                Assert.Fail("Měřený proces do minuty neskončil, nejspíš stojí fronta obrázků.");
            }

            Assert.True(worker.ExitCode == 0, $"Měřený proces spadl: {await stderr}");

            var lines = (await stdout).Split('\n', 2);
            var values = lines[0].Split(' ').Select(v => long.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            var run = new Measurement(values[0] >> 20, values[1] >> 20, (int)values[2], lines[1].Trim());
            output.WriteLine($"{parallel}× {name}, {new FileInfo(photo).Length / 1e6:0.0} MB: " +
                             $"základ {run.BaselineMb} MB, špička {run.PeakMb} MB, uloženo {run.Stored}");
            return run;
        }
        finally
        {
            System.IO.File.Delete(photo);
        }
    }
}
