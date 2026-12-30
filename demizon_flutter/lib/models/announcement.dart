import 'package:json_annotation/json_annotation.dart';

part 'announcement.g.dart';

/// Protějšky Demizon.Contracts/Announcements. Server posílá časy v UTC, tady už jsou v místním čase telefonu.

DateTime _localTime(String value) => DateTime.parse(value).toLocal();

DateTime? _localTimeOrNull(String? value) => value == null ? null : _localTime(value);

@JsonSerializable(createToJson: false)
class AnnouncementListItem {
  const AnnouncementListItem({
    required this.id,
    required this.title,
    required this.preview,
    required this.isPinned,
    this.authorName,
    required this.createdAt,
    this.updatedAt,
    required this.isRead,
  });

  final int id;
  final String title;

  /// Začátek textu, nejvýš 200 znaků.
  final String preview;
  final bool isPinned;

  /// `null`, když autor už není člen.
  final String? authorName;
  @JsonKey(fromJson: _localTime)
  final DateTime createdAt;

  /// Poslední změna nadpisu nebo textu, připnutí se nepočítá.
  @JsonKey(fromJson: _localTimeOrNull)
  final DateTime? updatedAt;
  final bool isRead;

  factory AnnouncementListItem.fromJson(Map<String, dynamic> json) => _$AnnouncementListItemFromJson(json);
}

@JsonSerializable(createToJson: false)
class Announcement {
  const Announcement({
    required this.id,
    required this.title,
    required this.body,
    required this.isPinned,
    this.authorName,
    required this.createdAt,
    this.updatedAt,
    required this.isRead,
  });

  final int id;
  final String title;

  /// Prostý text s odstavci.
  final String body;
  final bool isPinned;
  final String? authorName;
  @JsonKey(fromJson: _localTime)
  final DateTime createdAt;
  @JsonKey(fromJson: _localTimeOrNull)
  final DateTime? updatedAt;
  final bool isRead;

  factory Announcement.fromJson(Map<String, dynamic> json) => _$AnnouncementFromJson(json);
}

@JsonSerializable(createToJson: false)
class UnreadAnnouncements {
  const UnreadAnnouncements({required this.count});

  final int count;

  factory UnreadAnnouncements.fromJson(Map<String, dynamic> json) => _$UnreadAnnouncementsFromJson(json);
}

@JsonSerializable(createFactory: false)
class CreateAnnouncementRequest {
  const CreateAnnouncementRequest({
    required this.title,
    required this.body,
    required this.isPinned,
    required this.notify,
  });

  final String title;
  final String body;
  final bool isPinned;

  /// Poslat upozornění všem členům kromě autora.
  final bool notify;

  Map<String, dynamic> toJson() => _$CreateAnnouncementRequestToJson(this);
}

@JsonSerializable(createFactory: false)
class UpdateAnnouncementRequest {
  const UpdateAnnouncementRequest({required this.title, required this.body, required this.isPinned});

  final String title;
  final String body;
  final bool isPinned;

  Map<String, dynamic> toJson() => _$UpdateAnnouncementRequestToJson(this);
}

@JsonSerializable(createToJson: false)
class AnnouncementReaders {
  const AnnouncementReaders({required this.readCount, required this.unread});

  final int readCount;

  /// Seřazené podle příjmení.
  final List<AnnouncementMember> unread;

  factory AnnouncementReaders.fromJson(Map<String, dynamic> json) => _$AnnouncementReadersFromJson(json);
}

@JsonSerializable(createToJson: false)
class AnnouncementMember {
  const AnnouncementMember({required this.memberId, required this.fullName});

  final int memberId;
  final String fullName;

  factory AnnouncementMember.fromJson(Map<String, dynamic> json) => _$AnnouncementMemberFromJson(json);
}
