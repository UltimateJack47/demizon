import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:shared_preferences/shared_preferences.dart';

import 'package:demizon/core/auth/auth_interceptor.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/models/models.dart';

/// Program uložený v telefonu pro čtení bez signálu. Název a datum akce jsou u něj proto, že bez
/// signálu se nenačte ani akce.
class SavedProgram {
  const SavedProgram({
    required this.eventId,
    required this.eventName,
    required this.eventDate,
    required this.loadedAt,
    required this.program,
  });

  final int eventId;
  final String eventName;
  final DateTime eventDate;
  final DateTime loadedAt;
  final EventProgram program;

  factory SavedProgram.fromJson(Map<String, dynamic> json) => SavedProgram(
        eventId: json['eventId'] as int,
        eventName: json['eventName'] as String,
        eventDate: DateTime.parse(json['eventDate'] as String),
        loadedAt: DateTime.parse(json['loadedAt'] as String),
        program: EventProgram.fromJson(json['program'] as Map<String, dynamic>),
      );

  Map<String, dynamic> toJson() => {
        'eventId': eventId,
        'eventName': eventName,
        'eventDate': eventDate.toIso8601String(),
        'loadedAt': loadedAt.toIso8601String(),
        'program': program.toJson(),
      };
}

final savedProgramsProvider = Provider<SavedPrograms>(
  (ref) => SavedPrograms(
    tokens: ref.watch(tokenStorageProvider),
    interceptor: ref.watch(authInterceptorProvider),
    onChanged: ref.notifyListeners,
  ),
);

/// Uložené programy přihlášeného člena, naposledy otevřený první.
final savedProgramListProvider = FutureProvider.autoDispose<List<SavedProgram>>(
  (ref) => ref.watch(savedProgramsProvider).readAll(),
);

/// Naposledy otevřené programy v `SharedPreferences`. Jsou podepsané loginem, takže je jiný člen
/// neuvidí, ani kdyby se je při odhlášení nepodařilo smazat.
///
/// Selhání se jen zaloguje: uložená kopie je doplněk a nesmí shodit zobrazení ani odhlášení.
class SavedPrograms {
  SavedPrograms({
    required TokenStorage tokens,
    required AuthInterceptor interceptor,
    required void Function() onChanged,
  })  : _tokens = tokens,
        _interceptor = interceptor,
        _onChanged = onChanged;

  static const limit = 20;
  static const _key = 'event_programs';

  final TokenStorage _tokens;
  final AuthInterceptor _interceptor;
  final void Function() _onChanged;

  Future<List<SavedProgram>> readAll() async {
    try {
      final login = await _tokens.login;
      final raw = (await SharedPreferences.getInstance()).getString(_key);
      if (login == null || raw == null) return const [];

      final stored = jsonDecode(raw) as Map<String, dynamic>;
      if (stored['login'] != login) return const [];
      return [
        for (final item in stored['programs'] as List)
          SavedProgram.fromJson(item as Map<String, dynamic>),
      ];
    } catch (e) {
      debugPrint('Uložené programy se nepodařilo přečíst: $e');
      return const [];
    }
  }

  Future<SavedProgram?> find(int eventId) async =>
      (await readAll()).where((p) => p.eventId == eventId).firstOrNull;

  /// [login] je člen, který o program požádal. Když se mezitím odhlásil, nic se neuloží.
  Future<void> put(SavedProgram program, {required String? login}) => _change((prefs) async {
        if (login == null || await _tokens.login != login) return;
        final others = (await readAll()).where((p) => p.eventId != program.eventId);
        await _write(prefs, login, [program, ...others.take(limit - 1)]);
      });

  Future<void> remove(int eventId, {required String? login}) => _change((prefs) async {
        if (login == null || await _tokens.login != login) return;
        await _write(prefs, login, [
          for (final p in await readAll())
            if (p.eventId != eventId) p,
        ]);
      });

  Future<void> clear() => _change((prefs) => prefs.remove(_key));

  Future<void> _write(SharedPreferences prefs, String login, List<SavedProgram> programs) =>
      prefs.setString(
        _key,
        jsonEncode({'login': login, 'programs': [for (final p in programs) p.toJson()]}),
      );

  /// Ve stejné frontě jako tokeny: odhlášení tak nemůže proběhnout mezi kontrolou loginu a zápisem.
  Future<void> _change(Future<void> Function(SharedPreferences prefs) action) async {
    try {
      await _interceptor.withStoredTokens(
        () async => action(await SharedPreferences.getInstance()),
      );
      _onChanged();
    } catch (e) {
      debugPrint('Uložené programy se nepodařilo změnit: $e');
    }
  }
}
