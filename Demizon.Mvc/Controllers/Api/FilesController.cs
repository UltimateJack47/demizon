using Demizon.Contracts.Gallery;
using Demizon.Core.Services.File;
using Demizon.Core.Services.FileUpload;
using Demizon.Dal.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Demizon.Mvc.Extensions;
using Microsoft.EntityFrameworkCore;
using Demizon.Mvc.Services.Authentication;

namespace Demizon.Mvc.Controllers.Api;

[ApiController]
[Route("api/files")]
public class FilesController(IFileService fileService) : ControllerBase
{
    [HttpGet("{id:int}/image")]
    public async Task<IActionResult> GetImage(int id, [FromQuery] string size = "full")
    {
        // Not [ResponseCache]: it covers 404 and 401 as well, and the browser would keep hiding the photo after login.
        Response.Headers.CacheControl = "no-store";

        try
        {
            var file = await fileService.GetOneAsync(id);

            // Documents are served via dedicated endpoint
            if (file.Kind != FileKind.Image)
                return NotFound();

            // Non-public photos are only visible to members: the web sends a cookie (the default scheme),
            // the mobile app a JWT, which has to be checked explicitly on this anonymous endpoint.
            if (!file.IsPublic && User.Identity?.IsAuthenticated != true)
            {
                var jwt = await HttpContext.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
                if (!jwt.Succeeded)
                {
                    // A rejected token gets 401 so that the client refreshes it and retries; no token stays 404.
                    return jwt.Failure is null ? NotFound() : Unauthorized();
                }
            }

            var data = await fileService.GetContentAsync(id, thumbnail: size == "thumb");
            if (data == null || data.Length == 0)
                return NotFound();

            Response.Headers.CacheControl = "private,max-age=86400";
            return File(data, file.ContentType);
        }
        catch (Common.Exceptions.EntityNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("gallery")]
    public async Task<ActionResult<List<GalleryPhotoDto>>> GetGalleryPhotos()
    {
        var photos = await fileService.GetAll()
            .Where(f => f.IsPublic && f.MemberId == null && f.Kind == FileKind.Image && f.Data != null)
            .Include(f => f.Dance)
            .OrderByDescending(f => f.Id)
            .Select(f => new GalleryPhotoDto(f.Id, f.Dance != null ? f.Dance.Name : null))
            .ToListAsync();

        return Ok(photos);
    }

    [HttpGet("{id:int}/document")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    public async Task<IActionResult> GetDocument(int id)
    {
        try
        {
            var file = await fileService.GetOneAsync(id);
            if (file.Kind != FileKind.Document)
                return NotFound();

            var data = await fileService.GetContentAsync(id);
            if (data is null || data.Length == 0)
                return NotFound();

            var fileName = System.IO.Path.GetFileName(file.Path);
            return File(data, file.ContentType, fileName);
        }
        catch (Common.Exceptions.EntityNotFoundException)
        {
            return NotFound();
        }
    }
}

[ApiController]
[Route("api/gallery")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.ContentEditors)]
public class GalleryController(IFileService fileService, IFileUploadService fileUploadService) : ControllerBase
{
    [HttpPost("upload")]
    [RequestSizeLimit(25 * 1024 * 1024)]
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken ct)
    {
        // Hlášení jsou česky, protože ErrorMessage z Demizon.Core taky — klient je
        // renderuje beze změny a členská aplikace je česká.
        //
        // Pozor: úplně anglicky zatím endpoint odpovědět umí, a to mimo tenhle kód.
        // Parametr `IFormFile file` je non-nullable a projekt má zapnuté nullable
        // reference types, takže [ApiController] na něj sám navěsí implicit required
        // validaci — request bez části `file` skončí automatickým ProblemDetails
        // ("The file field is required.") a sem vůbec nedojde. Sjednotit i to by
        // znamenalo lokalizovat ProblemDetails globálně, což je vlastní úkol.
        if (file.Length == 0)
            return BadRequest(new { error = "Nahraný soubor je prázdný." });

        if (!file.ContentType.StartsWith("image/"))
            return BadRequest(new { error = "Nahrát lze jen obrázek." });

        await using var stream = file.OpenReadStream();
        var result = await fileUploadService.UploadImageToDbAsync(new FileUploadRequest
        {
            Stream = stream,
            FileExtension = Path.GetExtension(file.FileName),
            FileName = Path.GetFileNameWithoutExtension(file.FileName),
            FileSize = file.Length,
            ContentType = file.ContentType
        }, ct);

        // Nedekódovatelný nebo příliš velký obrázek, plné úložiště nebo přetížená fronta. Text chyby klient ukáže.
        if (!result.IsSuccessful)
            return BadRequest(new { error = result.ErrorMessage ?? "Nahrání se nezdařilo." });

        var entity = new Dal.Entities.File
        {
            Path = result.RelativePath,
            FileExtension = result.FileExtension,
            ContentType = result.ContentType,
            FileSize = result.FileSize,
            Data = result.Data,
            ThumbnailData = result.ThumbnailData,
            IsPublic = true
        };

        // Kvóta na úložiště se zamítá právě tady. Bez kontroly dostal klient 200
        // a fotku, která se neuložila — přesně to, na co si kvóta byla určená.
        var stored = await fileService.CreateAsync(entity);
        if (!stored.IsSuccess)
            return stored.ToErrorResponse();

        return Ok(new { entity.Id });
    }
}
