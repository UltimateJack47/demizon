using Demizon.Common;
using Demizon.Core.Services.FileUpload;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Dal.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Core.Services.Member;

public class MemberPhotoService(
    DemizonContext demizonContext,
    IFileUploadService fileUploadService,
    ILogger<MemberPhotoService> logger) : IMemberPhotoService
{
    public async Task<MemberPhotoIds> GetAsync(int memberId)
    {
        var photos = await demizonContext.Files
            .Where(f => f.MemberId == memberId && f.Kind == FileKind.Image && f.Data != null)
            .Select(f => new { f.Id, f.IsPublic })
            .ToListAsync();

        return new MemberPhotoIds(
            photos.Where(p => !p.IsPublic).Max(p => (int?)p.Id),
            photos.Where(p => p.IsPublic).Max(p => (int?)p.Id));
    }

    public async Task<Dictionary<int, int>> GetPublicIdsAsync()
    {
        return await demizonContext.Files
            .Where(f => f.MemberId != null && f.IsPublic && f.Kind == FileKind.Image && f.Data != null)
            .GroupBy(f => f.MemberId!.Value)
            .Select(g => new { MemberId = g.Key, PhotoId = g.Max(f => f.Id) })
            .ToDictionaryAsync(x => x.MemberId, x => x.PhotoId);
    }

    public async Task<Result<int>> SetAsync(int memberId, bool isPublic, FileUploadRequest image, int actorId)
    {
        try
        {
            var allowed = await CheckActorAsync(memberId, actorId);
            if (!allowed.IsSuccess)
                return Result<int>.Fail(allowed.Error!, allowed.ErrorKind);

            var upload = await fileUploadService.UploadImageToDbAsync(image);
            if (!upload.IsSuccessful)
                return Result<int>.Rejected(upload.ErrorMessage ?? "Fotku se nepodařilo zpracovat.");

            var photo = new Dal.Entities.File
            {
                MemberId = memberId,
                IsPublic = isPublic,
                Path = upload.RelativePath,
                FileExtension = upload.FileExtension,
                ContentType = upload.ContentType,
                FileSize = upload.FileSize,
                Data = upload.Data,
                ThumbnailData = upload.ThumbnailData,
            };

            await using var transaction = await demizonContext.Database.BeginTransactionAsync();
            await PhotosOf(memberId, isPublic).ExecuteDeleteAsync();
            demizonContext.Files.Add(photo);
            await demizonContext.SaveChangesAsync();
            await transaction.CommitAsync();
            return Result<int>.Ok(photo.Id);
        }
        catch (Exception ex)
        {
            demizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to save a photo of member {MemberId}.", memberId);
            return Result<int>.Fail("Fotku se nepodařilo uložit.");
        }
    }

    public async Task<Result> RemoveAsync(int memberId, bool isPublic, int actorId)
    {
        try
        {
            var allowed = await CheckActorAsync(memberId, actorId);
            if (!allowed.IsSuccess)
                return allowed;

            await PhotosOf(memberId, isPublic).ExecuteDeleteAsync();
            return Result.Ok();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to remove a photo of member {MemberId}.", memberId);
            return Result.Fail("Fotku se nepodařilo odebrat.");
        }
    }

    private IQueryable<Dal.Entities.File> PhotosOf(int memberId, bool isPublic) =>
        demizonContext.Files.Where(f => f.MemberId == memberId && f.IsPublic == isPublic && f.Kind == FileKind.Image);

    /// <summary>Asks the database, not the page: a role may have been removed while the page was open.</summary>
    private async Task<Result> CheckActorAsync(int memberId, int actorId)
    {
        if (!await demizonContext.Members.AnyAsync(m => m.Id == memberId))
            return Result.NotFound("Člen nebyl nalezen.");

        var allowed = await demizonContext.Members.AnyAsync(m =>
            m.Id == actorId && (m.Id == memberId || m.Roles.Any(r => r.Role == UserRole.Admin)));
        return allowed ? Result.Ok() : Result.Rejected("Fotku může změnit jen sám člen nebo admin.");
    }
}
