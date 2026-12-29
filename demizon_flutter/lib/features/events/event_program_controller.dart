import 'package:dio/dio.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'package:demizon/core/api_errors.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/models/models.dart';

import 'saved_programs.dart';

@immutable
class EventProgramState {
  const EventProgramState({required this.saved, this.isOffline = false});

  final SavedProgram saved;

  /// Server je nedostupný a tohle je kopie z telefonu: jen ke čtení a s časem načtení.
  final bool isOffline;

  EventProgram get program => saved.program;
}

/// Rozepsané úpravy. Jsou mimo obrazovku, aby se na ně mohl router zeptat při odchodu, a drží si
/// verzi, ze které vyšly: program pod nimi se může načíst znovu.
@immutable
class ProgramDraft {
  const ProgramDraft({required this.version, required this.original, required this.items});

  ProgramDraft.of(EventProgram program)
      : this(version: program.version, original: program.items, items: program.items);

  final String version;
  final List<EventProgramItem> original;
  final List<EventProgramItem> items;

  bool get isChanged => !listEquals(original, items);

  ProgramDraft withItems(List<EventProgramItem> items) =>
      ProgramDraft(version: version, original: original, items: items);
}

/// `null` = program se právě neupravuje.
final programDraftProvider =
    StateProvider.autoDispose.family<ProgramDraft?, int>((ref, eventId) => null);

/// Pořadové číslo položky. Nadpis číslo nemá a pod ním se začíná znovu od 1.
List<int?> programNumbers(List<EventProgramItem> items) {
  final numbers = <int?>[];
  var last = 0;
  for (final item in items) {
    last = item.isHeading ? 0 : last + 1;
    numbers.add(item.isHeading ? null : last);
  }
  return numbers;
}

/// `autoDispose`: program se při každém otevření načte znovu.
final eventProgramProvider = AsyncNotifierProvider.autoDispose
    .family<EventProgramController, EventProgramState, int>(EventProgramController.new);

class EventProgramController extends AutoDisposeFamilyAsyncNotifier<EventProgramState, int> {
  @override
  Future<EventProgramState> build(int arg) => _load();

  Future<void> refresh() async {
    state = await AsyncValue.guard(_load);
  }

  /// Načte program ze serveru, bez náhrady z telefonu. Při chybě zůstane dosavadní stav.
  Future<void> reloadFromServer() async {
    state = AsyncData(await _fetch());
  }

  Future<void> save(ProgramDraft draft) async {
    // Uložení doběhne, i když člen obrazovku mezitím zavře.
    final link = ref.keepAlive();
    try {
      final saved = ref.read(savedProgramsProvider);
      final login = await ref.read(tokenStorageProvider).login;
      final event = state.requireValue.saved;
      final EventProgram program;
      try {
        program = await ref.read(apiClientProvider).updateEventProgram(
              arg,
              UpdateEventProgramRequest(version: draft.version, items: draft.items),
            );
      } on DioException catch (e) {
        if (e.response?.statusCode == 404) await saved.remove(arg, login: login);
        rethrow;
      }
      final copy = SavedProgram(
        eventId: arg,
        eventName: event.eventName,
        eventDate: event.eventDate,
        loadedAt: DateTime.now(),
        program: program,
      );
      await saved.put(copy, login: login);
      state = AsyncData(EventProgramState(saved: copy));
    } finally {
      link.close();
    }
  }

  Future<void> notifyMembers() => ref.read(apiClientProvider).notifyEventProgram(arg);

  Future<EventProgramState> _load() async {
    final saved = ref.read(savedProgramsProvider);
    try {
      return await _fetch();
    } on DioException catch (e) {
      // Jen výpadek spojení. Po odpovědi 403 nebo 500 by starý program vypadal jako platný.
      if (!isConnectionFailure(e)) rethrow;
      final copy = await saved.find(arg);
      if (copy == null) rethrow;
      return EventProgramState(saved: copy, isOffline: true);
    }
  }

  Future<EventProgramState> _fetch() async {
    final api = ref.read(apiClientProvider);
    final saved = ref.read(savedProgramsProvider);
    final login = await ref.read(tokenStorageProvider).login;
    try {
      final event = await api.getEvent(arg);
      final copy = SavedProgram(
        eventId: arg,
        eventName: event.name,
        eventDate: event.dateFrom,
        program: await api.getEventProgram(arg),
        loadedAt: DateTime.now(),
      );
      await saved.put(copy, login: login);
      return EventProgramState(saved: copy);
    } on DioException catch (e) {
      if (e.response?.statusCode == 404) await saved.remove(arg, login: login);
      rethrow;
    }
  }
}
