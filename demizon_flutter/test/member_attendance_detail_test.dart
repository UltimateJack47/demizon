import 'package:demizon/api/api_client.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/features/attendance/member_attendance_detail_controller.dart';
import 'package:demizon/features/attendance/member_attendance_detail_screen.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/date_symbol_data_local.dart';

class _RehearsalApi implements ApiClient {
  _RehearsalApi({this.loadFails = false, this.saveFails = false});

  final bool loadFails;
  final bool saveFails;
  int loads = 0;

  static DioException _serverError() => DioException(
    requestOptions: RequestOptions(path: '/api/attendances'),
    response: Response(
      requestOptions: RequestOptions(path: '/api/attendances'),
      statusCode: 500,
    ),
  );

  @override
  Future<Attendance> getMemberRehearsalAttendance(
    int memberId,
    DateTime date,
  ) async {
    loads++;
    if (loadFails) throw _serverError();
    return Attendance(
      id: 7,
      status: 'yes',
      comment: 'přijdu',
      lastUpdated: DateTime(2026, 10, 1),
    );
  }

  @override
  Future<Attendance> upsertMemberRehearsalAttendance(
    int memberId,
    DateTime date,
    UpsertAttendanceRequest request,
  ) async {
    if (saveFails) throw _serverError();
    return Attendance(id: 7, status: request.status, lastUpdated: date);
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Server chybějící odpověď vrací jako "no" s nulovým id, u akce i u zkoušky.
class _AnswerApi implements ApiClient {
  _AnswerApi({required this.id});

  final int id;
  UpsertAttendanceRequest? saved;

  Attendance get _stored =>
      Attendance(id: id, status: 'no', lastUpdated: DateTime(2026, 10, 1));

  @override
  Future<Event> getEvent(int id) async => Event(
        id: id,
        name: 'Hody',
        dateFrom: DateTime(2027, 1, 8, 18),
        dateTo: DateTime(2027, 1, 8, 21),
        isCancelled: false,
        recurrence: 'None',
      );

  @override
  Future<Attendance> getMemberAttendance(int eventId, int memberId) async =>
      _stored;

  @override
  Future<Attendance> getMemberRehearsalAttendance(
    int memberId,
    DateTime date,
  ) async =>
      _stored;

  @override
  Future<Attendance> upsertMemberAttendance(
    int eventId,
    int memberId,
    UpsertAttendanceRequest request,
  ) async {
    saved = request;
    return _stored;
  }

  @override
  Future<Attendance> upsertMemberRehearsalAttendance(
    int memberId,
    DateTime date,
    UpsertAttendanceRequest request,
  ) async {
    saved = request;
    return _stored;
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

const _eventTarget = MemberAttendanceTarget(
  eventId: 5,
  memberId: 3,
  memberName: 'Anna',
);

final _target = MemberAttendanceTarget(
  rehearsalDate: DateTime(2026, 10, 16),
  memberId: 3,
  memberName: 'Anna',
);

ProviderContainer _container(ApiClient api) {
  final container = ProviderContainer(
    overrides: [apiClientProvider.overrideWithValue(api)],
  );
  addTearDown(container.dispose);
  container.listen(memberAttendanceDetailProvider(_target), (_, __) {});
  return container;
}

void main() {
  test('načte docházku člena na zkoušku', () async {
    final container = _container(_RehearsalApi());

    final state = await container.read(
      memberAttendanceDetailProvider(_target).future,
    );

    expect(state.status, 'yes');
    expect(state.comment, 'přijdu');
  });

  /// Regrese: chyba načtení se dřív tvářila jako "no" a admin by uložením
  /// přepsal skutečnou odpověď člena.
  test('chyba načtení zkoušky je chyba, ne "no"', () async {
    final container = _container(_RehearsalApi(loadFails: true));

    await expectLater(
      container.read(memberAttendanceDetailProvider(_target).future),
      throwsA(isA<DioException>()),
    );
  });

  test('neúspěšné uložení vrátí false a uvolní formulář', () async {
    final container = _container(_RehearsalApi(saveFails: true));
    await container.read(memberAttendanceDetailProvider(_target).future);

    final saved = await container
        .read(memberAttendanceDetailProvider(_target).notifier)
        .save();

    expect(saved, isFalse);
    expect(
      container
          .read(memberAttendanceDetailProvider(_target))
          .requireValue
          .isSaving,
      isFalse,
    );
  });

  test('znovuotevřený formulář se načte ze serveru, ne z cache', () async {
    final api = _RehearsalApi();
    final container = ProviderContainer(
      overrides: [apiClientProvider.overrideWithValue(api)],
    );
    addTearDown(container.dispose);

    final screen = container.listen(
      memberAttendanceDetailProvider(_target),
      (_, __) {},
    );
    await container.read(memberAttendanceDetailProvider(_target).future);
    screen.close();
    await Future<void>.delayed(Duration.zero);

    container.listen(memberAttendanceDetailProvider(_target), (_, __) {});
    await container.read(memberAttendanceDetailProvider(_target).future);

    expect(api.loads, 2);
  });

  test('chybějící odpověď na akci se bez výběru neuloží', () async {
    final api = _AnswerApi(id: 0);
    final container = ProviderContainer(
      overrides: [apiClientProvider.overrideWithValue(api)],
    );
    addTearDown(container.dispose);
    final provider = memberAttendanceDetailProvider(_eventTarget);
    container.listen(provider, (_, __) {});
    await container.read(provider.future);

    expect(await container.read(provider.notifier).save(), isFalse);
    expect(api.saved, isNull);
  });

  group('obrazovka', () {
    const labels = ['✓ Přijde', '? Nevím', '✗ Nepřijde'];

    setUpAll(() => initializeDateFormatting('cs'));

    Future<void> open(
      WidgetTester tester,
      ApiClient api,
      MemberAttendanceTarget target,
    ) async {
      final router = GoRouter(
        initialLocation: '/list/detail',
        routes: [
          GoRoute(
            path: '/list',
            builder: (_, __) => const Text('Seznam'),
            routes: [
              GoRoute(
                path: 'detail',
                builder: (_, __) => MemberAttendanceDetailScreen(target: target),
              ),
            ],
          ),
        ],
      );
      addTearDown(router.dispose);
      await tester.pumpWidget(
        ProviderScope(
          overrides: [apiClientProvider.overrideWithValue(api)],
          child: MaterialApp.router(
            theme: DemizonTheme.light,
            routerConfig: router,
          ),
        ),
      );
      await tester.pumpAndSettle();
    }

    /// Vybrané tlačítko má bílý text na barevném podkladu.
    List<String> selected(WidgetTester tester) => [
          for (final label in labels)
            if (tester
                    .widget<OutlinedButton>(
                      find.widgetWithText(OutlinedButton, label),
                    )
                    .style!
                    .foregroundColor!
                    .resolve({}) ==
                Colors.white)
              label,
        ];

    bool canSave(WidgetTester tester) => tester
        .widget<FilledButton>(
          find.widgetWithText(FilledButton, 'Uložit docházku'),
        )
        .enabled;

    testWidgets('akce bez odpovědi: nic vybrané, uložit jde až po výběru',
        (tester) async {
      final api = _AnswerApi(id: 0);
      await open(tester, api, _eventTarget);

      expect(selected(tester), isEmpty);
      expect(find.textContaining('Bez odpovědi'), findsOneWidget);
      expect(canSave(tester), isFalse);

      await tester.tap(find.text('✗ Nepřijde'));
      await tester.pumpAndSettle();
      expect(find.textContaining('Bez odpovědi'), findsNothing);
      await tester.tap(find.text('Uložit docházku'));
      await tester.pumpAndSettle();

      expect(api.saved?.status, 'no');
      expect(find.text('Seznam'), findsOneWidget);
    });

    for (final (name, id, target) in [
      ('skutečné „ne“ na akci', 7, _eventTarget),
      ('zkouška bez odpovědi', 0, _target),
    ]) {
      testWidgets('$name zůstává „Nepřijde“', (tester) async {
        final api = _AnswerApi(id: id);
        await open(tester, api, target);

        expect(selected(tester), ['✗ Nepřijde']);
        expect(find.textContaining('Bez odpovědi'), findsNothing);
        await tester.tap(find.text('Uložit docházku'));
        await tester.pumpAndSettle();

        expect(api.saved?.status, 'no');
      });
    }
  });
}
