import 'package:json_annotation/json_annotation.dart';

part 'event_program.g.dart';

/// Protějšek Demizon.Contracts/Events/EventProgramDto.cs
///
/// `version` se posílá zpátky v [UpdateEventProgramRequest]. Součet minut a počet položek
/// bez minut počítá jen server.
@JsonSerializable(explicitToJson: true)
class EventProgram {
  const EventProgram({
    required this.version,
    required this.totalMinutes,
    required this.itemsWithoutMinutes,
    required this.items,
  });

  final String version;
  final int totalMinutes;
  final int itemsWithoutMinutes;
  final List<EventProgramItem> items;

  factory EventProgram.fromJson(Map<String, dynamic> json) => _$EventProgramFromJson(json);

  Map<String, dynamic> toJson() => _$EventProgramToJson(this);
}

/// Protějšek EventProgramItemDto. `kind` je `dance` | `text` | `heading`.
@JsonSerializable()
class EventProgramItem {
  const EventProgramItem({
    required this.kind,
    this.danceId,
    required this.title,
    this.note,
    this.minutes,
  });

  final String kind;
  final int? danceId;
  final String title;
  final String? note;
  final int? minutes;

  bool get isDance => kind == 'dance';
  bool get isHeading => kind == 'heading';

  factory EventProgramItem.fromJson(Map<String, dynamic> json) => _$EventProgramItemFromJson(json);

  Map<String, dynamic> toJson() => _$EventProgramItemToJson(this);
}

/// Protějšek Demizon.Contracts/Events/UpdateEventProgramRequest.cs
///
/// Nahradí celý program.
@JsonSerializable(explicitToJson: true)
class UpdateEventProgramRequest {
  const UpdateEventProgramRequest({required this.version, required this.items});

  final String version;
  final List<EventProgramItem> items;

  factory UpdateEventProgramRequest.fromJson(Map<String, dynamic> json) =>
      _$UpdateEventProgramRequestFromJson(json);

  Map<String, dynamic> toJson() => _$UpdateEventProgramRequestToJson(this);
}
