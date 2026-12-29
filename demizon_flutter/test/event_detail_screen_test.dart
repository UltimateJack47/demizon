import 'package:demizon/api/api_client.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/features/events/event_detail_controller.dart';
import 'package:demizon/features/events/event_detail_screen.dart';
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

class _OfflineApi implements ApiClient {
  @override
  Future<Event> getEvent(int id) async => throw DioException(
        requestOptions: RequestOptions(path: '/api/events/$id'),
        type: DioExceptionType.connectionError,
      );

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

class _Api implements ApiClient {
  Attendance? myAttendance;
  bool withInstructions = true;
  bool attendeesFail = false;
  List<EventAttendee> members = const [];

  UpsertAttendanceRequest? saved;
  bool deleted = false;

  @override
  Future<Event> getEvent(int id) async => Event(
        id: id,
        name: 'Hody',
        dateFrom: DateTime(2027, 1, 8, 18),
        dateTo: DateTime(2027, 1, 8, 21),
        isCancelled: false,
        recurrence: 'None',
        myAttendance: myAttendance,
        meetingAt: withInstructions ? DateTime(2027, 1, 7, 16, 30) : null,
        meetingPlace: withInstructions ? 'U kulturáku' : null,
        costumeNote: withInstructions ? 'Ženy kopanický, muži bez vesty' : null,
      );

  @override
  Future<EventAttendees> getEventAttendees(int id) async {
    if (attendeesFail) throw DioException(requestOptions: RequestOptions());
    return EventAttendees(members: members);
  }

  @override
  Future<List<Event>> getEventsByMonth(int year, int month) async =>
      [rehearsalPlaceholder(DateTime(2027, 1, 15))];

  @override
  Future<Attendance> getRehearsalAttendance(DateTime date) async {
    final options = RequestOptions();
    throw DioException(
      requestOptions: options,
      response: Response(requestOptions: options, statusCode: 404),
    );
  }

  @override
  Future<Attendance> upsertAttendance(int eventId, UpsertAttendanceRequest request) async {
    saved = request;
    return Attendance(id: 1, status: request.status, lastUpdated: DateTime(2027));
  }

  @override
  Future<void> deleteMyAttendance(int eventId) async => deleted = true;

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

const _members = [
  EventAttendee(memberId: 1, fullName: 'Jana Nová', section: 'women', status: 'yes', comment: 'Přijedu až na místo'),
  EventAttendee(memberId: 2, fullName: 'Eva Malá', section: 'women', status: 'yes'),
  EventAttendee(memberId: 3, fullName: 'Petr Dlouhý', section: 'men', status: 'yes'),
  EventAttendee(memberId: 4, fullName: 'Karel Basa', section: 'music', status: 'maybe', comment: 'Možná směna'),
  EventAttendee(memberId: 5, fullName: 'Ivan Krátký', section: 'men', status: 'no'),
  EventAttendee(memberId: 6, fullName: 'Lucie Tichá', section: 'women'),
];

/// Regrese: obrazovka četla `AsyncValue.value`, které při chybě výjimku
/// znovu vyhodí — místo hlášky se ukázala červená (v release šedá) obrazovka.
void main() {
  setUpAll(() async => initializeDateFormatting(czechLocale));

  testWidgets('chyba načtení akce ukáže hlášku, ne pád', (tester) async {
    await tester.pumpWidget(
      ProviderScope(
        overrides: [
          apiClientProvider.overrideWithValue(_OfflineApi()),
          tokenStorageProvider.overrideWithValue(_Tokens()),
        ],
        child: const MaterialApp(home: EventDetailScreen(eventId: 12)),
      ),
    );
    await tester.pumpAndSettle();

    expect(tester.takeException(), isNull);
    expect(find.text('Nepodařilo se načíst akci.'), findsOneWidget);
  });

  late _Api api;
  setUp(() => api = _Api());

  /// Uložení docházky obrazovku zavírá, takže pod ní musí být jiná.
  Future<void> open(
    WidgetTester tester, {
    Widget screen = const EventDetailScreen(eventId: 1),
    ThemeData? theme,
    double width = 400,
  }) async {
    tester.view.devicePixelRatio = 1;
    tester.view.physicalSize = Size(width, 2000);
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
      overrides: [
        apiClientProvider.overrideWithValue(api),
        tokenStorageProvider.overrideWithValue(_Tokens()),
      ],
      child: MaterialApp.router(
        theme: theme ?? DemizonTheme.light,
        routerConfig: router,
      ),
    ));
    await tester.pumpAndSettle();
  }

  double top(WidgetTester tester, String text) =>
      tester.getTopLeft(find.text(text)).dy;

  test('obsazení se čte podle kontraktu', () {
    final attendees = EventAttendees.fromJson({
      'members': [
        {'memberId': 1, 'fullName': 'Jana Nová', 'section': 'women', 'status': 'yes', 'comment': 'Autem'},
        {'memberId': 2, 'fullName': 'Karel Basa', 'section': 'music', 'status': null, 'comment': null},
      ],
    });

    expect(attendees.members.first.section, 'women');
    expect(attendees.members.first.status, 'yes');
    expect(attendees.members.first.comment, 'Autem');
    expect(attendees.members.last.status, isNull);
  });

  group('pokyny', () {
    testWidgets('sraz, místo srazu a kroj', (tester) async {
      await open(tester);

      expect(find.text('Sraz: 07. ledna 2027, 16:30'), findsOneWidget);
      expect(find.text('Místo srazu: U kulturáku'), findsOneWidget);
      expect(find.text('Kroj: Ženy kopanický, muži bez vesty'), findsOneWidget);
    });

    testWidgets('prázdné se nezobrazí', (tester) async {
      api.withInstructions = false;
      await open(tester);

      expect(find.text('Hody'), findsOneWidget);
      expect(find.textContaining('Sraz'), findsNothing);
      expect(find.textContaining('Místo srazu'), findsNothing);
      expect(find.textContaining('Kroj'), findsNothing);
    });
  });

  group('obsazení', () {
    testWidgets('počty, skupiny, další odpovědi a poznámky', (tester) async {
      api.members = _members;
      await open(tester);

      expect(find.text('Ženy: 2'), findsOneWidget);
      expect(find.text('Muži: 1'), findsOneWidget);
      expect(find.text('Muzika: 0'), findsOneWidget);
      expect(find.text('Přijedu až na místo'), findsOneWidget);
      expect(find.text('Možná směna'), findsOneWidget);

      final order = [
        'Ženy',
        'Jana Nová',
        'Eva Malá',
        'Muži',
        'Petr Dlouhý',
        'Nevím (1)',
        'Karel Basa',
        'Nepřijde (1)',
        'Ivan Krátký',
        'Bez odpovědi (1)',
        'Lucie Tichá',
      ].map((text) => top(tester, text)).toList();
      expect(order, [...order]..sort());

      // Z muziky nikdo nejde, prázdná skupina se nevypisuje.
      expect(find.text('Muzika'), findsNothing);
    });

    testWidgets('je vidět, i když nikdo nejde', (tester) async {
      api.members = [_members.last];
      await open(tester);

      expect(find.text('Ženy: 0'), findsOneWidget);
      expect(find.text('Bez odpovědi (1)'), findsOneWidget);
      expect(find.textContaining('Nevím ('), findsNothing);
      expect(find.textContaining('Nepřijde ('), findsNothing);
    });

    testWidgets('když se nenačte, detail se ukáže bez něj', (tester) async {
      api.attendeesFail = true;
      await open(tester);

      expect(find.text('Hody'), findsOneWidget);
      expect(find.text('Kdo přijde'), findsNothing);
    });

    for (final (name, theme, background) in [
      ('světlý', DemizonTheme.light, DemizonColors.cardBackground),
      ('tmavý', DemizonTheme.dark, DemizonColors.cardBackgroundDark),
    ]) {
      testWidgets('$name režim na úzkém displeji: vejde se a je čitelný', (tester) async {
        api.members = [
          ..._members,
          const EventAttendee(
            memberId: 7,
            fullName: 'Maximiliána Nejdelší-Příjmeníčková Dlouhánská',
            section: 'women',
            status: 'yes',
            comment: 'Dlouhá poznámka, která se na jeden řádek úzkého displeje určitě nevejde',
          ),
        ];
        await open(tester, theme: theme, width: 320);

        expect(tester.takeException(), isNull);
        for (final text in [
          'Kroj: Ženy kopanický, muži bez vesty',
          'Kdo přijde',
          'Ženy: 3',
          'Ženy',
          'Jana Nová',
          'Přijedu až na místo',
          'Bez odpovědi (1)',
        ]) {
          final color = tester.widget<Text>(find.text(text)).style!.color!;
          final light = color.computeLuminance();
          final dark = background.computeLuminance();
          final contrast = light > dark
              ? (light + 0.05) / (dark + 0.05)
              : (dark + 0.05) / (light + 0.05);
          expect(contrast, greaterThan(4.5), reason: text);
        }
      });
    }
  });

  group('moje docházka na akci', () {
    const hint = 'Zatím bez odpovědi. Vyberte, jestli přijdete.';

    bool canSave(WidgetTester tester) => tester
        .widget<FilledButton>(find.widgetWithText(FilledButton, 'Uložit docházku'))
        .enabled;

    /// Vybrané tlačítko má bílý text na barevném podkladu.
    bool isSelected(WidgetTester tester, String label) =>
        tester
            .widget<OutlinedButton>(find.widgetWithText(OutlinedButton, label))
            .style!
            .foregroundColor!
            .resolve({}) ==
        Colors.white;

    testWidgets('bez odpovědi není nic vybrané a nejde uložit', (tester) async {
      await open(tester);

      for (final label in ['✓ Přijdu', '? Nevím', '✗ Nepřijdu']) {
        expect(isSelected(tester, label), isFalse, reason: label);
      }
      expect(canSave(tester), isFalse);
      expect(find.text(hint), findsOneWidget);

      // Reset nemá co smazat.
      await tester.tap(find.text('↺'));
      await tester.pumpAndSettle();
      expect(canSave(tester), isFalse);

      await tester.tap(find.text('✗ Nepřijdu'));
      await tester.pumpAndSettle();
      expect(find.text(hint), findsNothing);
      await tester.tap(find.text('Uložit docházku'));
      await tester.pumpAndSettle();

      expect(api.saved?.status, 'no');
      expect(api.deleted, isFalse);
    });

    testWidgets('uloženou odpověď ukáže a reset ji smaže', (tester) async {
      api.myAttendance = Attendance(id: 1, status: 'maybe', lastUpdated: DateTime(2027));
      await open(tester);

      expect(isSelected(tester, '? Nevím'), isTrue);
      expect(canSave(tester), isTrue);

      await tester.tap(find.text('↺'));
      await tester.pumpAndSettle();
      expect(canSave(tester), isTrue);
      await tester.tap(find.text('Uložit docházku'));
      await tester.pumpAndSettle();

      expect(api.deleted, isTrue);
      expect(api.saved, isNull);
    });

    testWidgets('zkouška bez odpovědi zůstává na „Nepřijdu“', (tester) async {
      await open(
        tester,
        screen: EventDetailScreen(eventId: 0, rehearsalDate: DateTime(2027, 1, 15)),
      );

      expect(isSelected(tester, '✗ Nepřijdu'), isTrue);
      expect(canSave(tester), isTrue);
      expect(find.text(hint), findsNothing);
    });
  });
}
