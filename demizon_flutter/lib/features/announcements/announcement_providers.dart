import 'dart:async';

import 'package:dio/dio.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'package:demizon/core/invalidation.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/models/models.dart';

/// Všechno je `autoDispose`: načítá se při otevření a po odhlášení se nic neptá serveru.

/// Appka se vrátila z pozadí, data mezitím mohl někdo změnit.
void _reloadAfterReturn(Ref<Object?> ref) {
  final lifecycle = AppLifecycleListener(onShow: ref.invalidateSelf);
  ref.onDispose(lifecycle.dispose);
}

/// Číslo na zvonku, společné pro všechny obrazovky. `null` = nenačetlo se a zvonek je bez čísla.
final unreadAnnouncementsProvider = FutureProvider.autoDispose<int?>((ref) async {
  _reloadAfterReturn(ref);
  try {
    return (await ref.read(apiClientProvider).getUnreadAnnouncements()).count;
  } catch (e) {
    debugPrint('Počet nepřečtených oznámení se nenačetl: $e');
    return null;
  }
});

final announcementsProvider = FutureProvider.autoDispose<List<AnnouncementListItem>>((ref) {
  _reloadAfterReturn(ref);
  return ref.read(apiClientProvider).getAnnouncements();
});

final announcementProvider = AsyncNotifierProvider.autoDispose
    .family<AnnouncementController, Announcement, int>(AnnouncementController.new);

/// Načtení detailu oznámení zároveň označí jako přečtené.
class AnnouncementController extends AutoDisposeFamilyAsyncNotifier<Announcement, int> {
  @override
  Future<Announcement> build(int arg) async {
    _reloadAfterReturn(ref);
    try {
      final announcement = await ref.read(apiClientProvider).getAnnouncement(arg);
      if (!announcement.isRead) unawaited(_markRead());
      return announcement;
    } on DioException catch (e) {
      // Smazané oznámení nemá zůstat v seznamu ani v počtu.
      if (e.response?.statusCode == 404) invalidateAnnouncementViews(ref.invalidate);
      rethrow;
    }
  }

  /// Bez hlášky: text je načtený a označení se zopakuje při dalším otevření.
  Future<void> _markRead() async {
    // Doběhne, i když člen obrazovku mezitím zavře.
    final link = ref.keepAlive();
    try {
      await ref.read(apiClientProvider).markAnnouncementRead(arg);
      invalidateAnnouncementViews(ref.invalidate);
      // `invalidate` v debug buildu provider založí, a běžnému členovi by přišlo 403.
      final readers = announcementReadersProvider(arg);
      if (ref.exists(readers)) ref.invalidate(readers);
    } catch (e) {
      debugPrint('Oznámení $arg se nepodařilo označit jako přečtené: $e');
    } finally {
      link.close();
    }
  }
}

/// Úpravy začínají od čerstvého textu a nic nepřepisuje rozepsaný formulář.
final announcementForEditProvider = FutureProvider.autoDispose.family<Announcement, int>(
  (ref, id) => ref.read(apiClientProvider).getAnnouncement(id),
);

/// Jen pro admina a vůdce, ostatním server vrátí 403.
final announcementReadersProvider = FutureProvider.autoDispose.family<AnnouncementReaders, int>((ref, id) {
  _reloadAfterReturn(ref);
  return ref.read(apiClientProvider).getAnnouncementReaders(id);
});

enum AnnouncementEditorStatus { unchanged, changed, saving }

/// Stav otevřeného formuláře. Je mimo obrazovku, aby se na něj mohl router zeptat při odchodu.
final announcementEditorStatusProvider =
    StateProvider.autoDispose<AnnouncementEditorStatus>((ref) => AnnouncementEditorStatus.unchanged);
