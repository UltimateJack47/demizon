using Demizon.Common;
using Demizon.Core.Services.FileUpload;

namespace Demizon.Core.Services.Member;

/// <param name="InternalId">Visible to signed-in users only.</param>
/// <param name="PublicId">Visible to anyone.</param>
public sealed record MemberPhotoIds(int? InternalId, int? PublicId)
{
    /// <summary>The photo for signed-in users. Public pages use <see cref="PublicId"/> only.</summary>
    public int? ForSignedIn => InternalId ?? PublicId;
}

/// <summary>
/// A member has at most two photos, an internal and a public one, told apart by <c>File.IsPublic</c>.
/// The member and an admin may change them. See <c>docs/features/profilovky/</c>.
/// </summary>
public interface IMemberPhotoService
{
    Task<MemberPhotoIds> GetAsync(int memberId);

    /// <summary>Public photo ids keyed by member id. Members without a public photo are missing.</summary>
    Task<Dictionary<int, int>> GetPublicIdsAsync();

    /// <summary>Replaces the photo of the given kind. When it fails, the previous photo stays. <c>Value</c> is the file id.</summary>
    Task<Result<int>> SetAsync(int memberId, bool isPublic, FileUploadRequest image, int actorId);

    /// <summary>Deletes every photo of the given kind, so that no older one shows up instead.</summary>
    Task<Result> RemoveAsync(int memberId, bool isPublic, int actorId);
}
