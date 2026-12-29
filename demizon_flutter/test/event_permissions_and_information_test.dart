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
  @override
  Future<List<String>> get roles async => const [];

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

class _Auth extends AuthController {
  _Auth(this._roles);

  final List<String> _roles;

  @override
  Future<AuthState> build() async => Authenticated(login: 'x', roles: _roles);
}

class _Api implements ApiClient {
  bool eventFails = false;
  CreateEventRequest? created;
  UpdateEventRequest? updated;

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
      dateFrom: DateTime(2026, 6, 1, 18),
      dateTo: DateTime(2026, 6, 1, 21),
      isCancelled: false,
      recurrence: 'None',
      information: 'Sraz v 17:00\nKroje s sebou',
    );
  }

  @override
  Future<EventAttendees> getEventAttendees(int id) async => const EventAttendees(
        attendees: [],
        dancerCount: 0,
        musicianCount: 0,
        totalCount: 0,
      );

  @override
  Future<Event> createEvent(CreateEventRequest request) async {
    created = request;
    return getEvent(1);
  }

  @override
  Future<void> updateEvent(int id, UpdateEventRequest request) async =>
      updated = request;

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

void main() {
  late _Api api;

  setUpAll(() async => initializeDateFormatting(czechLocale));
  setUp(() => api = _Api());

  List<Override> overrides(List<String> roles) => [
        apiClientProvider.overrideWithValue(api),
        tokenStorageProvider.overrideWithValue(_Tokens()),
        authControllerProvider.overrideWith(() => _Auth(roles)),
      ];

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
      });
    }
  });

  group('informace k akci', () {
    /// Formulář se po uložení zavírá, takže pod ním musí být obrazovka.
    Future<void> open(WidgetTester tester, Widget screen) async {
      tester.view.physicalSize = const Size(1200, 3000);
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
        overrides: overrides([kAdminRole]),
        child: MaterialApp.router(routerConfig: router),
      ));
      await tester.pumpAndSettle();
    }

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
