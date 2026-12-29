namespace Demizon.Contracts.Announcements;

/// <param name="Title">1–100 characters.</param>
/// <param name="Body">Plain text, 1–4000 characters.</param>
/// <param name="Notify">Push to all members except the author, sent in the background.</param>
public sealed record CreateAnnouncementRequest(string Title, string Body, bool IsPinned, bool Notify);

/// <summary>Sends no notification and keeps who has read it.</summary>
public sealed record UpdateAnnouncementRequest(string Title, string Body, bool IsPinned);
