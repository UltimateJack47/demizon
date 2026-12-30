import 'dart:convert';

import '../routes.dart';

/// Cíl deep-linku z notifikace — protějšek `PendingTarget`
/// v `NotificationNavigationService.cs`.
///
/// Payload z FCM nese jeden z klíčů: `eventId` (akce, s `program` = `true` její
/// program), `rehearsalDate` (zkouška
/// ve tvaru `yyyy-MM-dd`), `costumeTransferId` (předávka krojů),
/// `costumes` = `mine` (připomínka vrácení) nebo `announcementId` (oznámení). Klíče posílá
/// `AttendanceReminderService`, `CostumeNotifications` a `AnnouncementNotifier` na serveru.
class NotificationTarget {
  const NotificationTarget._({this.eventId, this.program = false, this.rehearsalDate, this.costumeTransferId, this.myCostumes = false, this.announcementId});

  final int? eventId;

  /// Místo detailu akce otevřít její program.
  final bool program;

  /// Kalendářní den zkoušky, `yyyy-MM-dd`.
  final String? rehearsalDate;

  final int? costumeTransferId;

  final bool myCostumes;

  final int? announcementId;

  /// Cesta pro go_router. Zkouška nemá id, proto `/events/0?rehearsalDate=…`
  /// — stejný tvar jako `rehearsalDetailPath`.
  String get location {
    if (eventId != null) return program ? AppRoutes.eventProgramFor(eventId!) : AppRoutes.eventDetailFor(eventId!);
    if (rehearsalDate != null) return '${AppRoutes.eventDetailFor(0)}?rehearsalDate=$rehearsalDate';
    if (costumeTransferId != null) return AppRoutes.costumeTransferFor(costumeTransferId!);
    if (announcementId != null) return AppRoutes.announcementFor(announcementId!);
    return AppRoutes.myCostumes;
  }

  String toPayload() {
    if (eventId != null) return jsonEncode({'eventId': '$eventId', if (program) 'program': 'true'});
    if (rehearsalDate != null) return jsonEncode({'rehearsalDate': rehearsalDate});
    if (costumeTransferId != null) return jsonEncode({'costumeTransferId': '$costumeTransferId'});
    if (announcementId != null) return jsonEncode({'announcementId': '$announcementId'});
    return jsonEncode({'costumes': 'mine'});
  }

  /// MAUI: `eventId` má přednost, jinak `rehearsalDate`; krojárka je až za nimi.
  /// Prázdný / neparsovatelný payload se tiše zahodí — notifikace bez cíle jen
  /// otevře aplikaci.
  static NotificationTarget? parse(Map<String, dynamic>? data) {
    if (data == null) return null;

    final eventId = _positiveInt(data['eventId']);
    if (eventId != null) {
      return NotificationTarget._(eventId: eventId, program: data['program']?.toString() == 'true');
    }

    final dateRaw = data['rehearsalDate']?.toString().trim();
    if (dateRaw != null && dateRaw.isNotEmpty) {
      return NotificationTarget._(rehearsalDate: dateRaw);
    }

    final transferId = _positiveInt(data['costumeTransferId']);
    if (transferId != null) return NotificationTarget._(costumeTransferId: transferId);

    if (data['costumes']?.toString() == 'mine') return const NotificationTarget._(myCostumes: true);

    final announcementId = _positiveInt(data['announcementId']);
    if (announcementId != null) return NotificationTarget._(announcementId: announcementId);

    return null;
  }

  static int? _positiveInt(Object? raw) {
    final id = int.tryParse(raw?.toString() ?? '');
    return id != null && id > 0 ? id : null;
  }

  static NotificationTarget? fromPayload(String? payload) {
    if (payload == null || payload.isEmpty) return null;
    try {
      final decoded = jsonDecode(payload);
      if (decoded is Map) {
        return parse(
          decoded.map((key, value) => MapEntry(key.toString(), value)),
        );
      }
    } catch (_) {
      // Poškozený payload — otevři aplikaci bez navigace, stejně jako MAUI.
    }
    return null;
  }

  @override
  bool operator ==(Object other) =>
      other is NotificationTarget &&
      other.eventId == eventId &&
      other.program == program &&
      other.rehearsalDate == rehearsalDate &&
      other.costumeTransferId == costumeTransferId &&
      other.myCostumes == myCostumes &&
      other.announcementId == announcementId;

  @override
  int get hashCode => Object.hash(eventId, program, rehearsalDate, costumeTransferId, myCostumes, announcementId);
}
