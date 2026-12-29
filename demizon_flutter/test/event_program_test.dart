import 'dart:async';
import 'dart:convert';
import 'dart:io' show HttpException;

import 'package:demizon/app.dart';
import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/notifications/notification_navigation.dart';
import 'package:demizon/core/notifications/push_notifications.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/router.dart';
import 'package:demizon/core/routes.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/features/auth/login_screen.dart';
import 'package:demizon/features/dances/dance_detail_screen.dart';
import 'package:demizon/features/events/event_detail_screen.dart';
import 'package:demizon/features/events/event_program_controller.dart';
import 'package:demizon/features/events/event_program_screen.dart';
import 'package:demizon/features/events/events_screen.dart';
import 'package:demizon/features/events/saved_programs.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:intl/date_symbol_data_local.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  String? member = 'clen';
  List<String> memberRoles = const [kLeaderRole];

  @override
  bool isExpiringSoon = false;

  @override
  Future<void> initialize() async {}

  @override
  Future<String?> readAccessToken() async => member == null ? null : 'access';

  @override
  Future<String?> readRefreshToken() async => member == null ? null : 'refresh';

  @override
  Future<String?> get login async => member;

  @override
  Future<List<String>> get roles async => memberRoles;

  @override
  Future<int?> get memberId async => 7;

  @override
  Future<bool> get gcalConnected async => false;

  @override
  Future<void> saveTokens(TokenResponse response, String login) async {
    member = login;
    isExpiringSoon = false;
  }

  @override
  Future<void> clear() async => member = null;

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Server s jedním programem společným pro všechny akce.
class _Server implements HttpClientAdapter {
  bool offline = false;
  int refreshStatus = 401;

  /// Status místo odpovědi, klíč je `METODA cesta`.
  final failures = <String, (int, Object?)>{};

  /// Odpověď na daný request dorazí až po dokončení.
  final holds = <String, Completer<void>>{};
  final requests = <String>[];
  List<Map<String, dynamic>>? savedItems;
  String? savedVersion;

  int version = 1;
  List<Map<String, dynamic>> items = [
    {'kind': 'heading', 'danceId': null, 'title': 'Sobota', 'note': null, 'minutes': null},
    {'kind': 'text', 'danceId': null, 'title': 'Příchod', 'note': 'zleva', 'minutes': 5},
    {'kind': 'dance', 'danceId': 3, 'title': 'Čardáš', 'note': null, 'minutes': null},
    {'kind': 'heading', 'danceId': null, 'title': 'Neděle', 'note': null, 'minutes': null},
    {'kind': 'dance', 'danceId': 4, 'title': 'Verbuňk', 'note': null, 'minutes': 40},
  ];

  Map<String, dynamic> get _program =>
      {'version': 'v$version', 'totalMinutes': 45, 'itemsWithoutMinutes': 1, 'items': items};

  static Map<String, dynamic> _event(int id) => {
        'id': id,
        'name': 'Hody $id',
        'dateFrom': '2027-01-08T18:00:00',
        'dateTo': '2027-01-08T21:00:00',
        'isCancelled': false,
        'recurrence': 'None',
      };

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    final request = '${options.method} ${options.path}';
    requests.add(request);
    final isOffline = offline;
    await holds[request]?.future;
    if (isOffline) {
      throw DioException.connectionError(requestOptions: options, reason: 'offline');
    }
    if (failures[request] case (final status, final body)) return _json(status, body);
    if (options.path == '/api/auth/refresh') return _json(refreshStatus, null);

    final id = int.tryParse(options.path.split('/').elementAtOrNull(3) ?? '');
    if (options.path.endsWith('/program/notify')) return ResponseBody.fromString('', 204);
    if (options.path.endsWith('/program')) {
      if (options.method == 'PUT') {
        final body = options.data as Map<String, dynamic>;
        if (body['version'] != 'v$version') {
          return _json(409, {'error': 'Program mezitím změnil někdo jiný. Načti ho znovu.'});
        }
        savedVersion = body['version'] as String;
        savedItems = (body['items'] as List).cast();
        items = savedItems!;
        version++;
      }
      return _json(200, _program);
    }
    return switch (options.path) {
      '/api/events/upcoming' => _json(200, [_event(1)]),
      '/api/dances' => _json(200, [_dance(3, 'Čardáš'), _dance(9, 'Polka')]),
      '/api/dances/3' => _json(200, _dance(3, 'Čardáš')),
      _ when options.path.endsWith('/attendees') => _json(200, {'members': <Object>[]}),
      _ when options.path.startsWith('/api/events/') && id != null => _json(200, _event(id)),
      _ => _json(200, const <Object>[]),
    };
  }

  static Map<String, dynamic> _dance(int id, String name) =>
      {'id': id, 'name': name, 'videos': <Object>[]};

  static ResponseBody _json(int status, Object? body) => ResponseBody.fromString(
        jsonEncode(body),
        status,
        headers: {
          Headers.contentTypeHeader: [Headers.jsonContentType],
        },
      );

  @override
  void close({bool force = false}) {}
}

class _NoPush implements PushNotifications {
  @override
  Future<void> start() async {}

  @override
  void dispose() {}

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

const _programPath = '/api/events/1/program';

void main() {
  late _Tokens tokens;
  late _Server server;

  setUpAll(() async => initializeDateFormatting(czechLocale));
  setUp(() {
    SharedPreferences.setMockInitialValues({});
    tokens = _Tokens();
    server = _Server();
  });

  /// Každý kontejner je nově spuštěná appka, telefon ([SharedPreferences]) zůstává.
  ProviderContainer newApp() {
    final container = ProviderContainer(overrides: [
      tokenStorageProvider.overrideWithValue(tokens),
      pushNotificationsProvider.overrideWithValue(_NoPush()),
    ]);
    addTearDown(container.dispose);
    container.read(dioProvider).httpClientAdapter = server;
    container.read(refreshDioProvider).httpClientAdapter = server;
    return container;
  }

  Future<ProviderContainer> start(
    WidgetTester tester, {
    String? location,
    Size size = const Size(400, 900),
  }) async {
    tester.view.devicePixelRatio = 1;
    tester.view.physicalSize = size;
    addTearDown(tester.view.reset);
    final container = newApp();
    await tester.pumpWidget(
      UncontrolledProviderScope(
        key: UniqueKey(),
        container: container,
        child: const DemizonApp(),
      ),
    );
    await tester.pumpAndSettle();
    if (location != null) {
      container.read(routerProvider).go(location);
      await tester.pumpAndSettle();
    }
    return container;
  }

  Future<ProviderContainer> openProgram(WidgetTester tester) =>
      start(tester, location: AppRoutes.eventProgramFor(1));

  Future<void> tap(WidgetTester tester, Finder finder) async {
    await tester.tap(finder);
    await tester.pumpAndSettle();
  }

  Future<void> edit(WidgetTester tester) => tap(tester, find.byTooltip('Upravit program'));

  /// Rozepíše změnu: smaže první položku („Sobota“).
  Future<void> editAndDeleteFirst(WidgetTester tester) async {
    await edit(tester);
    await tap(tester, find.byTooltip('Smazat položku').first);
    expect(find.text('Sobota'), findsNothing);
  }

  Finder tab(String label) =>
      find.descendant(of: find.byType(NavigationBar), matching: find.text(label));

  Future<List<int>> savedIds(ProviderContainer container) async =>
      [for (final p in await container.read(savedProgramsProvider).readAll()) p.eventId];

  Future<EventProgramState> load(ProviderContainer container, int eventId) async {
    final subscription = container.listen(eventProgramProvider(eventId), (_, __) {});
    try {
      return await container.read(eventProgramProvider(eventId).future);
    } finally {
      subscription.close();
      // Zavřená obrazovka, další otevření začíná znovu.
      await pumpEventQueue();
    }
  }

  group('C1 zobrazení', () {
    test('pod každým nadpisem se čísluje od 1, nadpis číslo nemá', () {
      const heading = EventProgramItem(kind: 'heading', title: 'N');
      const text = EventProgramItem(kind: 'text', title: 'T');
      expect(
        programNumbers([text, heading, text, text, heading, heading, text]),
        [1, null, 1, 2, null, null, 1],
      );
    });

    testWidgets('z detailu akce se otevře pořadí s poznámkami a součtem', (tester) async {
      await start(tester, location: AppRoutes.eventDetailFor(1));
      await tap(tester, find.text('Program vystoupení'));

      expect(find.byType(EventProgramScreen), findsOneWidget);
      expect(find.text('Hody 1'), findsOneWidget);
      expect(find.text('1.'), findsNWidgets(2));
      expect(find.text('2.'), findsOneWidget);
      expect(find.text('zleva'), findsOneWidget);
      expect(find.text('5 min'), findsOneWidget);
      expect(find.text('Celkem 45 min, položek bez minut: 1'), findsOneWidget);
      expect(find.textContaining('Bez připojení'), findsNothing);
    });

    testWidgets('tanec otevře svůj detail a zpět se vrátí na program', (tester) async {
      await openProgram(tester);

      await tap(tester, find.text('Příchod'));
      expect(find.byType(DanceDetailScreen), findsNothing);

      await tap(tester, find.text('Čardáš'));
      expect(find.byType(DanceDetailScreen), findsOneWidget);

      await tap(tester, find.byType(BackButton));
      expect(find.byType(EventProgramScreen), findsOneWidget);
    });

    testWidgets('v tmavém režimu má text světlou barvu', (tester) async {
      tester.platformDispatcher.platformBrightnessTestValue = Brightness.dark;
      addTearDown(tester.platformDispatcher.clearPlatformBrightnessTestValue);
      await openProgram(tester);

      Color? color(String text) => tester.widget<Text>(find.text(text)).style?.color;
      expect(color('Příchod'), DemizonPalette.dark.textPrimary);
      expect(color('Sobota'), DemizonPalette.dark.accentText);
      expect(color('zleva'), DemizonPalette.dark.textSecondary);
    });

    testWidgets('prázdný program to řekne', (tester) async {
      server.items = [];
      await openProgram(tester);

      expect(find.text('Program zatím není sestavený.'), findsOneWidget);
      expect(find.byTooltip('Upozornit členy'), findsNothing);
    });
  });

  group('C2 úpravy', () {
    for (final (roles, allowed) in [
      (<String>[], false),
      (['ContentManager', 'CostumeKeeper'], false),
      ([kLeaderRole], true),
      ([kAdminRole], true),
    ]) {
      testWidgets('role $roles: ${allowed ? 'smí' : 'nesmí'}', (tester) async {
        tokens.memberRoles = roles;
        await openProgram(tester);

        final matcher = allowed ? findsOneWidget : findsNothing;
        expect(find.byTooltip('Upravit program'), matcher);
        expect(find.byTooltip('Upozornit členy'), matcher);
      });
    }

    testWidgets('přidání, úprava, smazání a uložení', (tester) async {
      await openProgram(tester);
      await editAndDeleteFirst(tester);
      expect(find.textContaining('Celkem'), findsNothing);

      // Úprava poznámky a minut u tance.
      await tap(tester, find.text('Čardáš'));
      expect(find.widgetWithText(TextFormField, 'Název'), findsNothing);
      await tester.enterText(
        find.widgetWithText(TextFormField, 'Poznámka (nepovinná)'),
        ' jen ženy ',
      );
      await tester.enterText(find.widgetWithText(TextFormField, 'Minuty (nepovinné)'), '601');
      await tap(tester, find.text('Použít'));
      expect(find.text('Zadejte 1 až 600 minut.'), findsOneWidget);
      await tester.enterText(find.widgetWithText(TextFormField, 'Minuty (nepovinné)'), '6');
      await tap(tester, find.text('Použít'));

      // Tanec z katalogu.
      await tap(tester, find.text('Přidat'));
      await tap(tester, find.text('Tanec z katalogu'));
      await tester.enterText(find.byType(TextField), 'pol');
      await tester.pumpAndSettle();
      expect(find.widgetWithText(ListTile, 'Čardáš'), findsNothing);
      await tap(tester, find.widgetWithText(ListTile, 'Polka'));

      // Nadpis: bez názvu nejde, minuty nenabízí.
      await tap(tester, find.text('Přidat'));
      await tap(tester, find.widgetWithText(ListTile, 'Nadpis'));
      expect(find.widgetWithText(TextFormField, 'Minuty (nepovinné)'), findsNothing);
      await tap(tester, find.text('Použít'));
      expect(find.text('Vyplňte název.'), findsOneWidget);
      await tester.enterText(find.widgetWithText(TextFormField, 'Název'), 'Večer');
      await tap(tester, find.text('Použít'));

      // Text.
      await tap(tester, find.text('Přidat'));
      await tap(tester, find.widgetWithText(ListTile, 'Text'));
      await tester.enterText(find.widgetWithText(TextFormField, 'Název'), 'Děkovačka');
      await tap(tester, find.text('Použít'));

      await tap(tester, find.text('Uložit program'));

      expect(server.savedVersion, 'v1');
      expect(server.savedItems, [
        {'kind': 'text', 'danceId': null, 'title': 'Příchod', 'note': 'zleva', 'minutes': 5},
        {'kind': 'dance', 'danceId': 3, 'title': 'Čardáš', 'note': 'jen ženy', 'minutes': 6},
        {'kind': 'heading', 'danceId': null, 'title': 'Neděle', 'note': null, 'minutes': null},
        {'kind': 'dance', 'danceId': 4, 'title': 'Verbuňk', 'note': null, 'minutes': 40},
        {'kind': 'dance', 'danceId': 9, 'title': 'Polka', 'note': null, 'minutes': null},
        {'kind': 'heading', 'danceId': null, 'title': 'Večer', 'note': null, 'minutes': null},
        {'kind': 'text', 'danceId': null, 'title': 'Děkovačka', 'note': null, 'minutes': null},
      ]);
      expect(find.byTooltip('Upravit program'), findsOneWidget);
      expect(find.text('Děkovačka'), findsOneWidget);
    });

    testWidgets('pořadí se mění přetažením', (tester) async {
      await openProgram(tester);
      await edit(tester);

      final gesture = await tester.startGesture(
        tester.getCenter(find.byIcon(Icons.drag_handle).first),
      );
      await tester.pump(const Duration(milliseconds: 100));
      // Po krocích, ostatní položky se při tažení posouvají.
      for (var i = 0; i < 7; i++) {
        await gesture.moveBy(const Offset(0, 20));
        await tester.pumpAndSettle();
      }
      await tester.pumpAndSettle();
      await gesture.up();
      await tester.pumpAndSettle();
      await tap(tester, find.text('Uložit program'));

      expect(
        [for (final item in server.savedItems!) item['title']],
        ['Příchod', 'Čardáš', 'Sobota', 'Neděle', 'Verbuňk'],
      );
    });

    testWidgets('po odmítnutém uložení úpravy zůstanou a jdou uložit znovu', (tester) async {
      await openProgram(tester);
      await editAndDeleteFirst(tester);

      const busy = 'Program se neuložil, databáze je právě zaneprázdněná.';
      server.failures['PUT $_programPath'] = (400, {'error': busy});
      await tap(tester, find.text('Uložit program'));
      expect(find.text(busy), findsOneWidget);
      await tap(tester, find.text('OK'));
      expect(find.text('Sobota'), findsNothing);

      server.failures.clear();
      await tap(tester, find.text('Uložit program'));
      expect(server.savedItems, hasLength(4));
      expect(find.byTooltip('Upravit program'), findsOneWidget);
    });

    group('odchod s neuloženými změnami se zeptá', () {
      Future<void> refuseThenLeave(WidgetTester tester, Future<void> Function() leave) async {
        await leave();
        expect(find.text('Neuložené změny'), findsOneWidget);
        await tap(tester, find.text('Pokračovat v úpravách'));
        expect(find.text('Uložit program'), findsOneWidget);
        expect(find.text('Sobota'), findsNothing);

        await leave();
        await tap(tester, find.text('Zahodit'));
        expect(find.text('Uložit program'), findsNothing);
      }

      testWidgets('šipka zpět', (tester) async {
        await openProgram(tester);
        await editAndDeleteFirst(tester);
        await refuseThenLeave(tester, () => tap(tester, find.byType(BackButton)));
        expect(find.byType(EventDetailScreen), findsOneWidget);
      });

      testWidgets('systémové zpět', (tester) async {
        await openProgram(tester);
        await editAndDeleteFirst(tester);
        await refuseThenLeave(tester, () async {
          await tester.binding.handlePopRoute();
          await tester.pumpAndSettle();
        });
        expect(find.byType(EventDetailScreen), findsOneWidget);
      });

      testWidgets('jiný tab, po návratu už se neupravuje', (tester) async {
        await openProgram(tester);
        await editAndDeleteFirst(tester);
        await refuseThenLeave(tester, () => tap(tester, tab('Tance')));

        await tap(tester, tab('Akce'));
        expect(find.byTooltip('Upravit program'), findsOneWidget);
        expect(find.text('Sobota'), findsOneWidget);
      });

      testWidgets('návrat na kořen tabu Akce', (tester) async {
        await openProgram(tester);
        await editAndDeleteFirst(tester);
        await refuseThenLeave(tester, () => tap(tester, tab('Akce')));
        expect(find.byType(EventsScreen), findsOneWidget);
      });

      testWidgets('tlačítko Zrušit', (tester) async {
        await openProgram(tester);
        await editAndDeleteFirst(tester);
        await refuseThenLeave(tester, () => tap(tester, find.text('Zrušit')));
        expect(find.text('Sobota'), findsOneWidget);
      });

      testWidgets('klepnutí na notifikaci jiné akce', (tester) async {
        final container = await openProgram(tester);
        await editAndDeleteFirst(tester);
        await refuseThenLeave(tester, () async {
          container.read(notificationNavigationProvider).handle({'eventId': '2', 'program': 'true'});
          await tester.pumpAndSettle();
        });
        expect(find.text('Hody 2'), findsOneWidget);
      });

      testWidgets('beze změny se neptá, ani při odhlášení', (tester) async {
        final container = await openProgram(tester);
        await edit(tester);
        await tap(tester, find.byType(BackButton));
        expect(find.byType(EventDetailScreen), findsOneWidget);

        await tap(tester, find.text('Program vystoupení'));
        await editAndDeleteFirst(tester);
        unawaited(container.read(authControllerProvider.notifier).logout());
        await tester.pumpAndSettle();
        expect(find.byType(LoginScreen), findsOneWidget);
        expect(find.text('Neuložené změny'), findsNothing);
      });
    });
  });

  group('rozepsaná položka v dialogu', () {
    Finder field(String label) => find.widgetWithText(TextFormField, label);

    Future<void> back(WidgetTester tester) async {
      await tester.binding.handlePopRoute();
      await tester.pumpAndSettle();
    }

    Future<void> push(WidgetTester tester, ProviderContainer container, Map<String, String> data) async {
      container.read(notificationNavigationProvider).handle(data);
      await tester.pumpAndSettle();
    }

    Future<ProviderContainer> openItem(WidgetTester tester, {bool change = true}) async {
      final container = await openProgram(tester);
      await edit(tester);
      await tap(tester, find.text('Příchod'));
      if (change) {
        await tester.enterText(field('Název'), 'Rozepsáno');
        await tester.pumpAndSettle();
      }
      return container;
    }

    testWidgets('systémové zpět se u změněného textu zeptá', (tester) async {
      await openItem(tester);

      await back(tester);
      expect(find.text('Zahodit rozepsanou položku?'), findsOneWidget);
      await tap(tester, find.text('Pokračovat v úpravách'));
      expect(find.text('Rozepsáno'), findsOneWidget);

      await back(tester);
      await tap(tester, find.text('Zahodit'));
      expect(field('Název'), findsNothing);
      expect(find.text('Uložit program'), findsOneWidget);
      expect(find.text('Příchod'), findsOneWidget);

      // Zahozená položka už se za změnu nepočítá.
      await back(tester);
      expect(find.text('Neuložené změny'), findsNothing);
      expect(find.byType(EventDetailScreen), findsOneWidget);
    });

    testWidgets('nezměněný dialog se zavře bez ptaní', (tester) async {
      await openItem(tester);
      await tester.enterText(field('Název'), 'Příchod');
      await tester.pumpAndSettle();

      await back(tester);

      expect(find.text('Neuložené změny'), findsNothing);
      expect(field('Název'), findsNothing);
      expect(find.text('Uložit program'), findsOneWidget);
    });

    for (final (name, data) in [
      ('jiného programu', {'eventId': '2', 'program': 'true'}),
      ('detailu akce', {'eventId': '1'}),
    ]) {
      testWidgets('push do $name se zeptá a dialog po odchodu zmizí', (tester) async {
        final container = await openItem(tester);

        await push(tester, container, data);
        expect(find.text('Neuložené změny'), findsOneWidget);
        await tap(tester, find.text('Pokračovat v úpravách'));
        expect(find.text('Rozepsáno'), findsOneWidget);

        await push(tester, container, data);
        await tap(tester, find.text('Zahodit'));
        expect(field('Název'), findsNothing);
        expect(find.byType(AlertDialog), findsNothing);
        expect(find.text('Uložit program'), findsNothing);
        expect(find.text('Hody ${data['eventId']}'), findsWidgets);
      });

      testWidgets('push do $name se u nezměněného dialogu neptá a zavře ho', (tester) async {
        final container = await openItem(tester, change: false);

        await push(tester, container, data);

        expect(find.byType(AlertDialog), findsNothing);
        expect(find.text('Hody ${data['eventId']}'), findsWidgets);
      });
    }

    testWidgets('push při otevřeném dotazu ze systémového zpět nenechá nic viset', (tester) async {
      final container = await openItem(tester);
      await back(tester);

      await push(tester, container, {'eventId': '2', 'program': 'true'});
      await tap(tester, find.text('Zahodit').last);

      expect(find.byType(AlertDialog), findsNothing);
      expect(find.text('Hody 2'), findsOneWidget);
    });

    testWidgets('odhlášení se neptá a dialog zavře', (tester) async {
      final container = await openItem(tester);

      unawaited(container.read(authControllerProvider.notifier).logout());
      await tester.pumpAndSettle();

      expect(find.byType(LoginScreen), findsOneWidget);
      expect(find.byType(AlertDialog), findsNothing);
    });
  });

  group('stáří programu', () {
    void background(WidgetTester tester) {
      for (final state in [
        AppLifecycleState.inactive,
        AppLifecycleState.hidden,
        AppLifecycleState.paused,
      ]) {
        tester.binding.handleAppLifecycleStateChanged(state);
      }
    }

    Future<void> foreground(WidgetTester tester) async {
      for (final state in [
        AppLifecycleState.hidden,
        AppLifecycleState.inactive,
        AppLifecycleState.resumed,
      ]) {
        tester.binding.handleAppLifecycleStateChanged(state);
      }
      // Načítání na pozadí nic neanimuje, `pumpAndSettle` na odpověď nečeká.
      await tester.pump(const Duration(seconds: 1));
      await tester.pumpAndSettle();
    }

    int loads() => server.requests.where((r) => r == 'GET $_programPath').length;

    testWidgets('čas načtení je vidět i s připojením', (tester) async {
      await openProgram(tester);
      expect(find.textContaining('Načteno '), findsOneWidget);
      expect(find.textContaining('Bez připojení'), findsNothing);
    });

    testWidgets('po návratu z pozadí se program načte znovu', (tester) async {
      await openProgram(tester);
      background(tester);
      server.items = [
        {'kind': 'text', 'danceId': null, 'title': 'Nové pořadí', 'note': null, 'minutes': null},
      ];
      await foreground(tester);
      expect(find.text('Nové pořadí'), findsOneWidget);

      background(tester);
      server.offline = true;
      await foreground(tester);
      expect(find.textContaining('Bez připojení. Uložený program, načtený'), findsOneWidget);
      expect(find.text('Nové pořadí'), findsOneWidget);
    });

    testWidgets('při úpravách se po návratu nenačítá', (tester) async {
      await openProgram(tester);
      await editAndDeleteFirst(tester);
      final before = loads();

      background(tester);
      await foreground(tester);

      expect(loads(), before);
      expect(find.text('Sobota'), findsNothing);
      expect(find.text('Uložit program'), findsOneWidget);
    });

    testWidgets('načítání zahájené před uložením uložený program nepřepíše', (tester) async {
      final container = await openProgram(tester);
      final old = container.read(eventProgramProvider(1)).requireValue.program;
      final hold = server.holds['GET /api/events/1'] = Completer<void>();
      final stale = Completer<void>();
      server.holds['GET $_programPath'] = stale;
      background(tester);
      await foreground(tester);
      await editAndDeleteFirst(tester);
      await tap(tester, find.text('Uložit program'));

      // Odpověď vznikla před uložením.
      server.items = [for (final i in old.items) i.toJson()];
      hold.complete();
      stale.complete();
      await tester.pump(const Duration(seconds: 1));
      await tester.pumpAndSettle();

      expect(find.text('Sobota'), findsNothing);
      final saved = await container.read(savedProgramsProvider).find(1);
      expect(saved!.program.items, hasLength(4));
    });

    testWidgets('odchod během načítání ničemu nevadí', (tester) async {
      await openProgram(tester);
      final hold = server.holds['GET $_programPath'] = Completer<void>();
      background(tester);
      await foreground(tester);
      await tap(tester, find.byType(BackButton));

      hold.complete();
      await tester.pump(const Duration(seconds: 1));
      await tester.pumpAndSettle();
      expect(find.byType(EventDetailScreen), findsOneWidget);
    });
  });

  group('C3 konflikt', () {
    /// Program mezitím uloží někdo jiný.
    void saveElsewhere() {
      server.version = 5;
      server.items = [
        {'kind': 'text', 'danceId': null, 'title': 'Cizí číslo', 'note': null, 'minutes': null},
      ];
    }

    testWidgets('úpravy zůstanou, dokud si člen nenačte nový program', (tester) async {
      await openProgram(tester);
      await editAndDeleteFirst(tester);
      saveElsewhere();

      await tap(tester, find.text('Uložit program'));
      expect(find.textContaining('Program mezitím změnil někdo jiný.'), findsOneWidget);
      await tap(tester, find.text('Nechat moje úpravy'));
      expect(find.text('Příchod'), findsOneWidget);
      expect(find.text('Sobota'), findsNothing);
      expect(find.text('Uložit program'), findsOneWidget);
      expect(server.savedItems, isNull);

      await tap(tester, find.text('Uložit program'));
      await tap(tester, find.text('Načíst nový'));
      expect(find.text('Cizí číslo'), findsOneWidget);
      expect(find.text('Příchod'), findsNothing);

      // Další úprava už vychází z nové verze.
      await edit(tester);
      await tap(tester, find.byTooltip('Smazat položku'));
      await tap(tester, find.text('Uložit program'));
      expect(server.savedVersion, 'v5');
      expect(server.savedItems, isEmpty);
    });

    /// Úpravy, které server odmítl a člen si je zatím nechal.
    Future<void> refuseSave(WidgetTester tester) async {
      await openProgram(tester);
      await editAndDeleteFirst(tester);
      saveElsewhere();
      await tap(tester, find.text('Uložit program'));
      await tap(tester, find.text('Nechat moje úpravy'));
    }

    testWidgets('zrušení úprav načte aktuální program', (tester) async {
      await refuseSave(tester);

      await tap(tester, find.text('Zrušit'));
      await tap(tester, find.text('Zahodit'));

      expect(find.text('Cizí číslo'), findsOneWidget);
      expect(find.text('Příchod'), findsNothing);
    });

    testWidgets('zahození úprav přepnutím tabu ho načte taky', (tester) async {
      await refuseSave(tester);

      await tap(tester, tab('Tance'));
      await tap(tester, find.text('Zahodit'));
      await tap(tester, tab('Akce'));

      expect(find.text('Cizí číslo'), findsOneWidget);
      expect(find.text('Příchod'), findsNothing);
    });

    testWidgets('když se po zrušení úprav nenačte, starý program není vidět', (tester) async {
      await refuseSave(tester);
      server.failures['GET $_programPath'] = (500, null);

      await tap(tester, find.text('Zrušit'));
      await tap(tester, find.text('Zahodit'));

      expect(find.text('Nepodařilo se načíst program.'), findsOneWidget);
      expect(find.text('Příchod'), findsNothing);
      expect(find.byTooltip('Upravit program'), findsNothing);
    });

    testWidgets('bez signálu po zrušení úprav zbude jen označená kopie', (tester) async {
      await refuseSave(tester);
      server.offline = true;

      await tap(tester, find.text('Zrušit'));
      await tap(tester, find.text('Zahodit'));

      expect(find.textContaining('Bez připojení. Uložený program, načtený'), findsOneWidget);
      expect(find.byTooltip('Upravit program'), findsNothing);
      expect(find.byTooltip('Upozornit členy'), findsNothing);
    });

    testWidgets('když se nový program nenačte, úpravy zůstanou', (tester) async {
      await openProgram(tester);
      await editAndDeleteFirst(tester);
      saveElsewhere();
      await tap(tester, find.text('Uložit program'));

      server.offline = true;
      await tap(tester, find.text('Načíst nový'));
      expect(find.text('Nepodařilo se spojit se serverem.'), findsOneWidget);
      await tap(tester, find.text('OK'));

      expect(find.text('Uložit program'), findsOneWidget);
      expect(find.text('Příchod'), findsOneWidget);
      expect(find.text('Sobota'), findsNothing);
    });
  });

  group('C4 bez signálu', () {
    testWidgets('studený start: k programu se jde dostat z nenačteného seznamu', (tester) async {
      await openProgram(tester);
      server.offline = true;
      // Token mezitím vypršel a bez signálu ho obnovit nejde.
      tokens.isExpiringSoon = true;

      await start(tester);
      await tap(tester, tab('Akce'));
      expect(find.text('Nepodařilo se načíst akce.'), findsOneWidget);
      expect(find.text('08.01.2027'), findsOneWidget);

      await tap(tester, find.text('Hody 1'));
      expect(find.textContaining('Bez připojení. Uložený program, načtený'), findsOneWidget);
      expect(find.text('Hody 1'), findsOneWidget);
      expect(find.text('Příchod'), findsOneWidget);
      expect(find.byTooltip('Upravit program'), findsNothing);
      expect(find.byTooltip('Upozornit členy'), findsNothing);

      // Signál se vrátil.
      server.offline = false;
      tokens.isExpiringSoon = false;
      await tester.fling(find.text('Příchod'), const Offset(0, 400), 1000);
      await tester.pumpAndSettle();
      expect(find.textContaining('Bez připojení'), findsNothing);
      expect(find.byTooltip('Upravit program'), findsOneWidget);
    });

    testWidgets('i z nenačteného detailu akce, ale jen k jejímu programu', (tester) async {
      await openProgram(tester);
      server.offline = true;

      await start(tester, location: AppRoutes.eventDetailFor(2));
      expect(find.text('Nepodařilo se načíst akci.'), findsOneWidget);
      expect(find.text('Hody 1'), findsNothing);

      await start(tester, location: AppRoutes.eventDetailFor(1));
      await tap(tester, find.text('Hody 1'));
      expect(find.text('Příchod'), findsOneWidget);
    });

    testWidgets('bez uložené kopie zůstane chyba', (tester) async {
      server.offline = true;
      await openProgram(tester);
      expect(find.text('Nepodařilo se spojit se serverem.'), findsOneWidget);
    });

    for (final status in [401, 403, 404, 500]) {
      testWidgets('odpověď $status starý program neukáže', (tester) async {
        final container = await openProgram(tester);
        tokens.isExpiringSoon = false;
        server.failures['GET $_programPath'] = (status, null);
        // 401 tady není konec session, obnova tokenu jen dočasně nejde.
        server.refreshStatus = 500;

        unawaited(container.read(eventProgramProvider(1).notifier).refresh());
        await tester.pumpAndSettle();

        expect(find.text('Příchod'), findsNothing);
        expect(find.byTooltip('Upravit program'), findsNothing);
        expect(
          find.text(status == 404 ? 'Akce už neexistuje.' : 'Nepodařilo se načíst program.'),
          findsOneWidget,
        );
        expect(await savedIds(container), status == 404 ? isEmpty : [1]);
      });
    }

    test('spojení přerušené uprostřed odpovědi je taky výpadek, zrušený request ne', () async {
      final container = newApp();
      await container.read(authControllerProvider.future);
      await load(container, 1);
      final adapter = _Broken();
      container.read(dioProvider).httpClientAdapter = adapter;

      expect((await load(container, 1)).isOffline, isTrue);
      adapter.cancel = true;
      await expectLater(load(container, 1), throwsA(isA<DioException>()));
    });

    testWidgets('po uložení úprav je v telefonu nová verze', (tester) async {
      final container = await openProgram(tester);
      await editAndDeleteFirst(tester);
      await tap(tester, find.text('Uložit program'));

      final saved = await container.read(savedProgramsProvider).find(1);
      expect(saved!.program.version, 'v2');
      expect(saved.program.items, hasLength(4));
      expect(saved.eventName, 'Hody 1');
    });
  });

  group('C5 uložené programy', () {
    test('21. program vytlačí nejdéle neotevřený', () async {
      final container = newApp();
      await container.read(authControllerProvider.future);
      for (var id = 1; id <= 20; id++) {
        await load(container, id);
      }
      await load(container, 1);
      await load(container, 21);

      expect(await savedIds(container), [21, 1, for (var id = 20; id >= 3; id--) id]);
    });

    test('odhlášení je smaže', () async {
      final container = newApp();
      await container.read(authControllerProvider.future);
      await load(container, 1);

      await container.read(authControllerProvider.notifier).logout();

      expect((await SharedPreferences.getInstance()).getKeys(), isEmpty);
    });

    test('odhlášení vynucené serverem je smaže', () async {
      final container = newApp();
      await container.read(authControllerProvider.future);
      await load(container, 1);

      tokens.isExpiringSoon = true;
      server.failures['GET $_programPath'] = (401, null);
      await expectLater(load(container, 1), throwsA(isA<DioException>()));
      await pumpEventQueue();

      expect(container.read(authControllerProvider).requireValue, isA<Unauthenticated>());
      expect((await SharedPreferences.getInstance()).getKeys(), isEmpty);
    });

    test('odhlášení při startu appky je smaže', () async {
      final first = newApp();
      await first.read(authControllerProvider.future);
      await load(first, 1);

      tokens.isExpiringSoon = true;
      final second = newApp();
      expect(await second.read(authControllerProvider.future), isA<Unauthenticated>());
      expect((await SharedPreferences.getInstance()).getKeys(), isEmpty);
    });

    test('jiný člen je neuvidí, ani kdyby v telefonu zůstaly', () async {
      final container = newApp();
      await container.read(authControllerProvider.future);
      await load(container, 1);

      tokens.member = 'jiny';
      expect(await savedIds(container), isEmpty);
      server.offline = true;
      await expectLater(load(container, 1), throwsA(isA<DioException>()));
    });

    for (final next in [null, 'jiny']) {
      test('odpověď po odhlášení se neuloží, teď je přihlášený: $next', () async {
        final container = newApp();
        await container.read(authControllerProvider.future);
        final hold = server.holds['GET $_programPath'] = Completer<void>();
        final loading = load(container, 1);
        await pumpEventQueue();
        expect(server.requests, contains('GET $_programPath'));

        await container.read(authControllerProvider.notifier).logout();
        tokens.member = next;
        hold.complete();
        await loading;

        expect((await SharedPreferences.getInstance()).getKeys(), isEmpty);
      });
    }
  });

  group('C6 klepnutí na push', () {
    testWidgets('s program=true otevře program, bez něj detail', (tester) async {
      final container = await start(tester);
      final navigation = container.read(notificationNavigationProvider);

      navigation.handle({'eventId': '1', 'program': 'true'});
      await tester.pumpAndSettle();
      expect(find.byType(EventProgramScreen), findsOneWidget);

      navigation.handle({'eventId': '1'});
      await tester.pumpAndSettle();
      expect(find.byType(EventProgramScreen), findsNothing);
      expect(find.byType(EventDetailScreen), findsOneWidget);
    });

    testWidgets('otevřený program se načte znovu', (tester) async {
      final container = await openProgram(tester);
      server.items = [
        {'kind': 'text', 'danceId': null, 'title': 'Nové pořadí', 'note': null, 'minutes': null},
      ];

      container.read(notificationNavigationProvider).handle({'eventId': '1', 'program': 'true'});
      await tester.pumpAndSettle();
      // Načítání na pozadí nic neanimuje, `pumpAndSettle` na odpověď nečeká.
      await tester.pump(const Duration(seconds: 1));
      await tester.pump();

      expect(find.text('Nové pořadí'), findsOneWidget);
      expect(find.text('Příchod'), findsNothing);
    });
  });

  group('C7 upozornit členy', () {
    const notify = 'POST $_programPath/notify';

    testWidgets('před odesláním se zeptá', (tester) async {
      await openProgram(tester);

      await tap(tester, find.byTooltip('Upozornit členy'));
      await tap(tester, find.text('Zrušit'));
      expect(server.requests, isNot(contains(notify)));

      await tap(tester, find.byTooltip('Upozornit členy'));
      await tap(tester, find.text('Odeslat'));
      expect(server.requests.where((r) => r == notify), hasLength(1));
      expect(find.text('Upozornění odesláno.'), findsOneWidget);
    });

    testWidgets('odmítnutí serveru ukáže', (tester) async {
      server.failures[notify] = (400, {'error': 'Akce už proběhla.'});
      await openProgram(tester);

      await tap(tester, find.byTooltip('Upozornit členy'));
      await tap(tester, find.text('Odeslat'));
      expect(find.text('Akce už proběhla.'), findsOneWidget);
    });
  });
}

/// Spojení, které spadne až po odeslání requestu.
class _Broken implements HttpClientAdapter {
  bool cancel = false;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    if (cancel) throw DioException.requestCancelled(requestOptions: options, reason: null);
    throw const HttpException('Connection closed before full header was received');
  }

  @override
  void close({bool force = false}) {}
}
