import 'dart:typed_data';

import 'package:demizon/api/api_client.dart';
import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/router.dart';
import 'package:demizon/core/routes.dart';
import 'package:demizon/features/events/create_event_screen.dart';
import 'package:demizon/features/events/edit_event_screen.dart';
import 'package:demizon/features/events/event_detail_screen.dart';
import 'package:demizon/features/events/events_screen.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/date_symbol_data_local.dart';

class _Tokens implements TokenStorage {
  _Tokens(this._roles);

  final List<String> _roles;

  @override
  Future<List<String>> get roles async => _roles;

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

class _Auth extends AuthController {
  _Auth(this._roles);

  final List<String> _roles;

  @override
  Future<AuthState> build() async => Authenticated(login: 'x', roles: _roles);
}

/// Zachytí odeslaný request, aby šlo ověřit, co jde opravdu na server.
class _Wire implements HttpClientAdapter {
  RequestOptions? sent;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    sent = options;
    return ResponseBody.fromString('', 200);
  }

  @override
  void close({bool force = false}) {}
}

class _Api implements ApiClient {
  bool eventFails = false;
  DateTime dateFrom = DateTime(2026, 6, 1, 18);
  CreateEventRequest? created;
  UpdateEventRequest? updated;
  bool? notified;
  DioException? updateError;

  @override
  Future<List<Event>> getUpcomingEvents() async => const [];

  @override
  Future<List<Event>> getEventsByMonth(int year, int month) async => const [];

  @override
  Future<Event> getEvent(int id) async {
    if (eventFails) throw DioException(requestOptions: RequestOptions());
    return Event(
      id: id,
      name: 'Hody',
      dateFrom: dateFrom,
      dateTo: dateFrom.add(const Duration(hours: 3)),
      isCancelled: false,
      recurrence: 'None',
      information: 'Sraz v 17:00\nKroje s sebou',
      meetingAt: DateTime(2026, 6, 1, 16, 30),
      meetingPlace: 'U kulturáku',
      costumeNote: 'Ženy kopanický',
    );
  }

  @override
  Future<EventAttendees> getEventAttendees(int id) async => const EventAttendees(members: []);

  @override
  Future<NotifyMissingAttendanceResponse> notifyMissingAttendance(int id) async =>
      const NotifyMissingAttendanceResponse(
        notifiedCount: 3,
        skippedWithAttendance: 0,
        skippedWithoutNotifications: 2,
      );

  @override
  Future<Event> createEvent(CreateEventRequest request) async {
    created = request;
    return getEvent(1);
  }

  @override
  Future<void> updateEvent(int id, UpdateEventRequest request, bool notify) async {
    final error = updateError;
    if (error != null) throw error;
    updated = request;
    notified = notify;
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

void main() {
  late _Api api;

  setUpAll(() async => initializeDateFormatting(czechLocale));
  setUp(() => api = _Api());

  List<Override> overrides(List<String> roles) => [
        apiClientProvider.overrideWithValue(api),
        tokenStorageProvider.overrideWithValue(_Tokens(roles)),
        authControllerProvider.overrideWith(() => _Auth(roles)),
      ];

  /// Formulář se po uložení zavírá, takže pod ním musí být obrazovka.
  Future<void> open(
    WidgetTester tester,
    Widget screen, {
    List<String> roles = const [kAdminRole],
    Size size = const Size(1200, 4800),
  }) async {
    tester.view.physicalSize = size;
    addTearDown(tester.view.reset);
    final router = GoRouter(routes: [
      GoRoute(
        path: '/',
        builder: (_, __) => const Scaffold(),
        routes: [GoRoute(path: 'screen', builder: (_, __) => screen)],
      ),
    ], initialLocation: '/screen');
    addTearDown(router.dispose);
    await tester.pumpWidget(ProviderScope(
      overrides: overrides(roles),
      child: MaterialApp.router(routerConfig: router),
    ));
    await tester.pumpAndSettle();
  }

  group('založení akce', () {
    for (final (roles, allowed) in [
      (<String>[], false),
      (['ContentManager', 'CostumeKeeper'], false),
      ([kLeaderRole], true),
      ([kAdminRole], true),
    ]) {
      testWidgets('role $roles: ${allowed ? 'smí' : 'nesmí'}', (tester) async {
        final container = ProviderContainer(overrides: overrides(roles));
        addTearDown(container.dispose);
        await container.read(authControllerProvider.future);
        final router = container.read(routerProvider);
        await tester.pumpWidget(UncontrolledProviderScope(
          container: container,
          child: MaterialApp.router(routerConfig: router),
        ));
        await tester.pumpAndSettle();

        router.go(AppRoutes.events);
        await tester.pumpAndSettle();
        expect(find.byType(EventsScreen), findsOneWidget);
        expect(
          find.byType(FloatingActionButton),
          allowed ? findsOneWidget : findsNothing,
        );

        // Přímá cesta mimo tlačítko.
        router.go(AppRoutes.eventCreate);
        await tester.pumpAndSettle();
        expect(
          find.byType(CreateEventScreen),
          allowed ? findsOneWidget : findsNothing,
        );

        router.go(AppRoutes.eventEditFor(1));
        await tester.pumpAndSettle();
        expect(
          find.byType(EditEventScreen),
          allowed ? findsOneWidget : findsNothing,
        );
      });
    }
  });

  group('úprava a mazání podle role', () {
    for (final (roles, canEdit, canDelete) in [
      (<String>[], false, false),
      ([kLeaderRole], true, false),
      ([kAdminRole], true, true),
    ]) {
      testWidgets('detail, role $roles', (tester) async {
        await open(tester, const EventDetailScreen(eventId: 1), roles: roles);

        // Oprávnění musí přežít i změnu stavu obrazovky.
        await tester.tap(find.text('✓ Přijdu'));
        await tester.pumpAndSettle();

        expect(find.text('✏️ Upravit akci'), canEdit ? findsOneWidget : findsNothing);
        expect(find.text('🗑️ Smazat akci'), canDelete ? findsOneWidget : findsNothing);
        expect(find.text('Správa'), canEdit ? findsOneWidget : findsNothing);
      });
    }

    for (final (role, canDelete) in [(kLeaderRole, false), (kAdminRole, true)]) {
      testWidgets('obrazovka úpravy, role $role', (tester) async {
        await open(tester, const EditEventScreen(eventId: 1), roles: [role]);

        expect(find.text('Uložit změny'), findsOneWidget);
        expect(find.text('Smazat akci'), canDelete ? findsOneWidget : findsNothing);
      });
    }
  });

  testWidgets('připomínka netvrdí o členech, kterým neodešla, že nemají povolené notifikace', (tester) async {
    api.dateFrom = DateTime.now().add(const Duration(days: 2));
    await open(tester, const EventDetailScreen(eventId: 1));

    await tester.tap(find.text('🔔 Upozornit na docházku'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Odeslat'));
    await tester.pumpAndSettle();

    expect(
      find.text('Notifikace odeslána 3 členům. '
          '2 se upozornit nepodařilo: nemá zapnuté notifikace, nebo odeslání selhalo.'),
      findsOneWidget,
    );
  });

  group('sraz, místo srazu a kroj', () {
    Finder field(String label) => find.descendant(
          of: find.widgetWithText(EventFormField, label),
          matching: find.byType(TextField),
        );

    /// Posune začátek akce na 1. 6. 2026 15:00, tedy před sraz v 16:30.
    Future<void> startAtThree(WidgetTester tester) async {
      await tester.tap(find.descendant(
        of: find.widgetWithText(EventFormField, 'Začátek'),
        matching: find.text('18:00'),
      ));
      await tester.pumpAndSettle();
      await tester.tap(find.byIcon(Icons.keyboard_outlined));
      await tester.pumpAndSettle();
      final inputs = find.descendant(
        of: find.byType(TimePickerDialog),
        matching: find.byType(TextField),
      );
      await tester.enterText(inputs.first, '3');
      await tester.enterText(inputs.last, '00');
      await tester.tap(find.text('PM'));
      await tester.tap(find.text('OK'));
      await tester.pumpAndSettle();
    }

    test('přijdou z EventDto a jdou v requestu jako místní čas bez offsetu', () {
      final event = Event.fromJson({
        'id': 1,
        'name': 'Hody',
        'dateFrom': '2027-01-08T18:00:00',
        'dateTo': '2027-01-08T21:00:00',
        'isCancelled': false,
        'recurrence': 'None',
        'meetingAt': '2027-01-08T16:30:00',
        'meetingPlace': 'U kulturáku',
        'costumeNote': 'Ženy kopanický',
      });
      expect(event.meetingAt, DateTime(2027, 1, 8, 16, 30));
      expect(event.meetingPlace, 'U kulturáku');
      expect(event.costumeNote, 'Ženy kopanický');

      final json = CreateEventRequest(
        name: event.name,
        dateFrom: event.dateFrom,
        dateTo: event.dateTo,
        recurrence: 'None',
        meetingAt: event.meetingAt,
      ).toJson();
      expect(json['meetingAt'], '2027-01-08T16:30:00.000');
    });

    testWidgets('založení je pošle, sraz se předvyplní začátkem akce', (tester) async {
      await open(tester, const CreateEventScreen(), roles: [kLeaderRole]);

      await tester.enterText(find.byType(TextField).first, 'Hody');
      await tester.tap(find.text('Nastavit sraz'));
      await tester.pumpAndSettle();
      await tester.enterText(field('Místo srazu (volitelné)'), ' U kulturáku ');
      await tester.enterText(field('Kroj (volitelné)'), 'Ženy kopanický');
      await tester.tap(find.text('Vytvořit akci'));
      await tester.pumpAndSettle();

      expect(api.created?.meetingAt, api.created?.dateFrom);
      expect(api.created?.meetingPlace, 'U kulturáku');
      expect(api.created?.costumeNote, 'Ženy kopanický');
    });

    testWidgets('založení bez nich pošle null', (tester) async {
      await open(tester, const CreateEventScreen());

      await tester.enterText(find.byType(TextField).first, 'Hody');
      await tester.tap(find.text('Vytvořit akci'));
      await tester.pumpAndSettle();

      expect(api.created, isNotNull);
      expect(api.created?.meetingAt, isNull);
      expect(api.created?.meetingPlace, isNull);
      expect(api.created?.costumeNote, isNull);
    });

    testWidgets('úprava je předvyplní a beze změny pošle zpátky', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(api.updated?.meetingAt, DateTime(2026, 6, 1, 16, 30));
      expect(api.updated?.meetingPlace, 'U kulturáku');
      expect(api.updated?.costumeNote, 'Ženy kopanický');
    });

    testWidgets('vymazané v úpravě pošle jako null', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      await tester.tap(find.byTooltip('Smazat sraz'));
      await tester.enterText(field('Místo srazu (volitelné)'), '');
      await tester.enterText(field('Kroj (volitelné)'), '  ');
      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(api.updated, isNotNull);
      expect(api.updated?.meetingAt, isNull);
      expect(api.updated?.meetingPlace, isNull);
      expect(api.updated?.costumeNote, isNull);
    });

    testWidgets('sraz po začátku akce se neodešle', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      await startAtThree(tester);
      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(find.text('Sraz nemůže být po začátku akce.'), findsOneWidget);
      expect(api.updated, isNull);
    });

    /// V okně výběru data přepne na psaní a potvrdí [date] (en-US, MM/dd/yyyy).
    Future<void> pickStartDay(WidgetTester tester, String current, String date) async {
      await tester.tap(find.descendant(
        of: find.widgetWithText(EventFormField, 'Začátek'),
        matching: find.text(current),
      ));
      await tester.pumpAndSettle();
      await tester.tap(find.byIcon(Icons.edit_outlined));
      await tester.pumpAndSettle();
      await tester.enterText(
        find.descendant(
          of: find.byType(DatePickerDialog),
          matching: find.byType(TextField),
        ),
        date,
      );
      await tester.tap(find.text('OK'));
      await tester.pumpAndSettle();
    }

    testWidgets('v úpravě se sraz posune se dnem začátku', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      await pickStartDay(tester, '01.06.2026', '06/12/2026');
      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(api.updated?.dateFrom, DateTime(2026, 6, 12, 18));
      expect(api.updated?.meetingAt, DateTime(2026, 6, 12, 16, 30));
    });

    testWidgets('změna jen času začátku sraz neposune', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      await startAtThree(tester);

      final meeting = find.widgetWithText(EventFormField, 'Sraz (volitelné)');
      expect(find.descendant(of: meeting, matching: find.text('01.06.2026')), findsOneWidget);
      expect(find.descendant(of: meeting, matching: find.text('16:30')), findsOneWidget);
    });

    testWidgets('při založení se sraz posune se dnem začátku', (tester) async {
      await open(tester, const CreateEventScreen());
      final now = DateTime.now();
      final today = DateTime(now.year, now.month, now.day);
      final moved = DateTime(now.year, now.month, now.day + 10);

      await tester.enterText(find.byType(TextField).first, 'Hody');
      await tester.tap(find.text('Nastavit sraz'));
      await tester.pumpAndSettle();
      await pickStartDay(
        tester,
        formatDate(today),
        '${moved.month}/${moved.day}/${moved.year}',
      );
      await tester.tap(find.text('Vytvořit akci'));
      await tester.pumpAndSettle();

      expect(api.created?.dateFrom, moved.add(const Duration(hours: 18)));
      expect(api.created?.meetingAt, api.created?.dateFrom);
    });

    test('posun srazu drží počet dní i čas, bez srazu nic nevznikne', () {
      final meeting = DateTime(2026, 3, 27, 8, 5);
      expect(
        // Přes změnu času i konec měsíce, sraz den předem.
        moveMeeting(meeting, DateTime(2026, 3, 28), DateTime(2026, 4, 4)),
        DateTime(2026, 4, 3, 8, 5),
      );
      expect(
        moveMeeting(meeting, DateTime(2026, 3, 30), DateTime(2026, 3, 29)),
        DateTime(2026, 3, 26, 8, 5),
      );
      expect(moveMeeting(null, DateTime(2026, 3, 28), DateTime(2026, 4, 4)), isNull);
    });

    testWidgets('chybu ze serveru ukáže a formulář nechá otevřený', (tester) async {
      final options = RequestOptions();
      api.updateError = DioException(
        requestOptions: options,
        response: Response(
          requestOptions: options,
          statusCode: 400,
          data: {'error': 'Text ze serveru.'},
        ),
      );
      await open(tester, const EditEventScreen(eventId: 1));

      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(find.text('Text ze serveru.'), findsOneWidget);
      expect(find.byType(EditEventScreen), findsOneWidget);
    });

    testWidgets('formulář se vejde na úzký displej', (tester) async {
      tester.view.devicePixelRatio = 1;
      await open(
        tester,
        const EditEventScreen(eventId: 1),
        size: const Size(320, 1600),
      );

      expect(tester.takeException(), isNull);
      expect(find.byTooltip('Smazat sraz'), findsOneWidget);
    });

    /// Regrese: bez nejstaršího data končil výběr rokem 2005 a u dnešní akce spadl.
    testWidgets('datum srazu i začátku jde v úpravě vybrat', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      for (final label in ['Začátek', 'Sraz (volitelné)']) {
        await tester.tap(find.descendant(
          of: find.widgetWithText(EventFormField, label),
          matching: find.text('01.06.2026'),
        ));
        await tester.pumpAndSettle();
        expect(tester.takeException(), isNull);
        expect(find.byType(DatePickerDialog), findsOneWidget);
        await tester.tap(find.text('Cancel'));
        await tester.pumpAndSettle();
      }
    });
  });

  group('upozornit členy', () {
    Finder notifySwitch() => find.descendant(
          of: find.ancestor(
            of: find.text('Upozornit členy'),
            matching: find.byType(Card),
          ),
          matching: find.byType(Switch),
        );

    testWidgets('je předem vypnuté', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      expect(tester.widget<Switch>(notifySwitch()).value, isFalse);
      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(api.notified, isFalse);
    });

    testWidgets('zapnuté se pošle', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1), roles: [kLeaderRole]);

      await tester.tap(notifySwitch());
      await tester.pumpAndSettle();
      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(api.notified, isTrue);
    });

    testWidgets('u zrušené akce není a neposílá se', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      await tester.tap(notifySwitch());
      await tester.pumpAndSettle();
      await tester.tap(find.descendant(
        of: find.ancestor(
          of: find.text('Zrušená akce'),
          matching: find.byType(Card),
        ),
        matching: find.byType(Switch),
      ));
      await tester.pumpAndSettle();
      expect(find.text('Upozornit členy'), findsNothing);
      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(api.updated?.isCancelled, isTrue);
      expect(api.notified, isFalse);
    });

    test('jde v query a vymazaná pole v těle jako null', () async {
      final wire = _Wire();
      final dio = Dio(BaseOptions(baseUrl: 'http://test'))
        ..httpClientAdapter = wire;

      await ApiClient(dio).updateEvent(
        5,
        UpdateEventRequest(
          name: 'Hody',
          dateFrom: DateTime(2027, 1, 8, 18),
          dateTo: DateTime(2027, 1, 8, 21),
          recurrence: 'None',
          isPublic: false,
          isCancelled: false,
        ),
        true,
      );

      expect(wire.sent?.uri.toString(), 'http://test/api/events/5?notify=true');
      final body = wire.sent?.data as Map<String, dynamic>;
      expect(body['meetingAt'], isNull);
      expect(body['meetingPlace'], isNull);
      expect(body['costumeNote'], isNull);
    });
  });

  group('informace k akci', () {
    Finder informationField() => find.descendant(
          of: find.widgetWithText(EventFormField, 'Informace (volitelné)'),
          matching: find.byType(TextField),
        );

    test('přijdou z EventDto', () {
      final event = Event.fromJson({
        'id': 1,
        'name': 'Hody',
        'dateFrom': '2026-06-01T18:00:00',
        'dateTo': '2026-06-01T21:00:00',
        'isCancelled': false,
        'recurrence': 'None',
        'information': 'Sraz v 17:00',
      });
      expect(event.information, 'Sraz v 17:00');
    });

    testWidgets('detail je ukáže', (tester) async {
      await open(tester, const EventDetailScreen(eventId: 1));

      expect(find.text('Sraz v 17:00\nKroje s sebou'), findsOneWidget);
    });

    testWidgets('založení je pošle', (tester) async {
      await open(tester, const CreateEventScreen());

      await tester.enterText(find.byType(TextField).first, 'Hody');
      await tester.enterText(informationField(), 'Sraz v 17:00');
      await tester.tap(find.text('Vytvořit akci'));
      await tester.pumpAndSettle();

      expect(api.created?.toJson(), containsPair('information', 'Sraz v 17:00'));
    });

    testWidgets('úprava je předvyplní a beze změny pošle zpátky', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(
        api.updated?.toJson(),
        containsPair('information', 'Sraz v 17:00\nKroje s sebou'),
      );
    });

    /// Regrese: prázdný formulář šel po chybě načtení uložit a přepsal místo i informace.
    testWidgets('nenačtená akce nejde uložit, potažení ji načte znovu', (tester) async {
      api.eventFails = true;
      await open(tester, const EditEventScreen(eventId: 1));

      expect(find.text('Nepodařilo se načíst akci.'), findsOneWidget);
      expect(find.text('Uložit změny'), findsNothing);
      expect(find.text('Smazat akci'), findsNothing);

      Future<void> pull() async {
        await tester.fling(find.byType(ListView), const Offset(0, 1200), 1000);
        await tester.pumpAndSettle();
      }

      await pull();
      expect(find.text('Nepodařilo se načíst akci.'), findsOneWidget);

      api.eventFails = false;
      await pull();
      expect(find.text('Nepodařilo se načíst akci.'), findsNothing);
      expect(find.widgetWithText(TextField, 'Hody'), findsOneWidget);
      expect(find.text('Uložit změny'), findsOneWidget);
    });

    testWidgets('vymazané pošle jako prázdný text, ne null', (tester) async {
      await open(tester, const EditEventScreen(eventId: 1));

      await tester.enterText(informationField(), '');
      await tester.tap(find.text('Uložit změny'));
      await tester.pumpAndSettle();

      expect(api.updated?.toJson(), containsPair('information', ''));
    });
  });
}
