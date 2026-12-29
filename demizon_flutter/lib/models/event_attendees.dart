import 'package:json_annotation/json_annotation.dart';

part 'event_attendees.g.dart';

/// Protějšek Demizon.Contracts/Events/EventAttendeesDto.cs (záznam EventAttendeeDto)
///
/// Jeden člen v obsazení akce.
@JsonSerializable()
class EventAttendee {
  const EventAttendee({
    required this.memberId,
    required this.fullName,
    required this.section,
    this.status,
    this.comment,
  });

  final int memberId;
  final String fullName;

  /// "women" | "men" | "music".
  final String section;

  /// "yes" | "maybe" | "no", `null` = ještě neodpověděl.
  final String? status;
  final String? comment;

  factory EventAttendee.fromJson(Map<String, dynamic> json) =>
      _$EventAttendeeFromJson(json);

  Map<String, dynamic> toJson() => _$EventAttendeeToJson(this);
}

/// Protějšek Demizon.Contracts/Events/EventAttendeesDto.cs
///
/// Obsazení akce, seřazené podle příjmení.
@JsonSerializable(explicitToJson: true)
class EventAttendees {
  const EventAttendees({required this.members});

  final List<EventAttendee> members;

  factory EventAttendees.fromJson(Map<String, dynamic> json) =>
      _$EventAttendeesFromJson(json);

  Map<String, dynamic> toJson() => _$EventAttendeesToJson(this);
}
