import 'dart:async';
import 'dart:convert';

import 'package:demizon/app.dart';
import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/invalidation.dart';
import 'package:demizon/core/notifications/notification_navigation.dart';
import 'package:demizon/core/notifications/push_notifications.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/router.dart';
import 'package:demizon/core/routes.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/features/announcements/announcement_bell.dart';
import 'package:demizon/features/announcements/announcement_detail_screen.dart';
import 'package:demizon/features/announcements/announcement_editor_screen.dart';
import 'package:demizon/features/announcements/announcement_providers.dart';
import 'package:demizon/features/announcements/announcements_screen.dart';
import 'package:demizon/features/attendance/attendance_screen.dart';
import 'package:demizon/features/auth/login_screen.dart';
import 'package:demizon/features/costumes/costume_transfer_screen.dart';
import 'package:demizon/features/events/event_detail_screen.dart';
import 'package:demizon/features/events/event_program_screen.dart';
import 'package:demizon/features/events/events_screen.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:firebase_messaging/firebase_messaging.dart';
import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:intl/date_symbol_data_local.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  String? member = 'clen';
  List<String> memberRoles = const [];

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
  Future<void> clear() async => member = null;

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

const _base = '/api/announcements';
const _count = 'GET $_base/unread-count';

/// Server s oznámeními v paměti. Kdo je přečetl, si pamatuje jen pro přihlášeného.
class _Server implements HttpClientAdapter {
  bool offline = false;

  /// Status místo odpovědi, klíč je `METODA cesta`.
  final failures = <String, (int, Object?)>{};

  /// Odpověď na daný request dorazí až po dokončení.
  final holds = <String, Completer<void>>{};
  final requests = <String>[];
  final bodies = <String, Map<String, dynamic>>{};

  final items = <int, Map<String, dynamic>>{
    2: _item(2, 'Klíče od zkušebny', 'Nový kód je 1234.', isPinned: true, isRead: true),
    5: _item(5, 'Sraz na hody', 'První odstavec.\n\nPřihláška (https://a.cz/x).', authorName: 'Jana Nová'),
    4: _item(4, 'Fotky', 'Jsou na webu.', updatedAt: '2027-01-04T10:00:00Z'),
  };

  static Map<String, dynamic> _item(
    int id,
    String title,
    String body, {
    bool isPinned = false,
    bool isRead = false,
    String? authorName,
    String? updatedAt,
  }) =>
      {
        'id': id,
        'title': title,
        'body': body,
        'preview': body,
        'isPinned': isPinned,
        'authorName': authorName,
        'createdAt': '2027-01-03T17:05:00Z',
        'updatedAt': updatedAt,
        'isRead': isRead,
      };

  int count(String request) => requests.where((r) => r == request).length;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    final request = '${options.method} ${options.path}';
    requests.add(request);
    if (options.data case final Map<String, dynamic> body) bodies[request] = body;
    final isOffline = offline;
    await holds[request]?.future;
    if (isOffline) {
      throw DioException.connectionError(requestOptions: options, reason: 'offline');
    }
    if (failures[request] case (final status, final body)) return _json(status, body);
    if (!options.path.startsWith(_base)) return _json(200, const <Object>[]);

    final rest = options.path.substring(_base.length).split('/').skip(1).toList();
    final item = rest.isEmpty ? null : items[int.tryParse(rest.first)];
    switch ((options.method, rest)) {
      case ('GET', []):
        return _json(200, items.values.toList());
      case ('GET', ['unread-count']):
        return _json(200, {'count': items.values.where((i) => i['isRead'] == false).length});
      case ('POST', ['read-all']):
        for (final i in items.values) {
          i['isRead'] = true;
        }
        return _json(204, null);
      case ('POST', []):
        final body = options.data as Map<String, dynamic>;
        items[9] = _item(9, body['title'] as String, body['body'] as String, isRead: true);
        return _json(201, items[9]);
    }
    if (item == null) return _json(404, {'error': 'Oznámení nebylo nalezeno.'});
    switch ((options.method, rest)) {
      case ('POST', [_, 'read']):
        item['isRead'] = true;
        return _json(204, null);
      case ('GET', [_, 'readers']):
        return _json(200, {
          'readCount': item['isRead'] == true ? 12 : 11,
          'unread': [
            {'memberId': 1, 'fullName': 'Petr Adam'},
            {'memberId': 3, 'fullName': 'Eva Žáková'},
          ],
        });
      case ('PUT', [_]):
        item.addAll(options.data as Map<String, dynamic>);
        return _json(200, item);
      case ('DELETE', [_]):
        items.remove(item['id']);
        return _json(204, null);
    }
    return _json(200, item);
  }

  static ResponseBody _json(int status, Object? body) => ResponseBody.fromString(
        status == 204 ? '' : jsonEncode(body),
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

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late _Tokens tokens;
  late _Server server;

  setUpAll(() async => initializeDateFormatting(czechLocale));
  setUp(() {
    SharedPreferences.setMockInitialValues({});
    tokens = _Tokens();
    server = _Server();
  });

  /// Načítání na pozadí nic neanimuje, samotné `pumpAndSettle` na odpověď nečeká.
  Future<void> settle(WidgetTester tester) async {
    await tester.pumpAndSettle();
    await tester.pump(const Duration(seconds: 1));
    await tester.pumpAndSettle();
  }

  ProviderContainer newApp({bool realPush = false}) {
    final container = ProviderContainer(overrides: [
      tokenStorageProvider.overrideWithValue(tokens),
      if (!realPush) pushNotificationsProvider.overrideWithValue(_NoPush()),
    ]);
    addTearDown(container.dispose);
    container.read(dioProvider).httpClientAdapter = server;
    container.read(refreshDioProvider).httpClientAdapter = server;
    return container;
  }

  Future<ProviderContainer> start(
    WidgetTester tester, {
    String? location,
    Size size = const Size(400, 1200),
  }) async {
    tester.view.devicePixelRatio = 1;
    tester.view.physicalSize = size;
    addTearDown(tester.view.reset);
    final container = newApp();
    await tester.pumpWidget(
      UncontrolledProviderScope(container: container, child: const DemizonApp()),
    );
    await settle(tester);
    if (location != null) {
      unawaited(container.read(routerProvider).push(location));
      await settle(tester);
    }
    return container;
  }

  Future<void> tap(WidgetTester tester, Finder finder) async {
    await tester.tap(finder);
    await settle(tester);
  }

  Future<void> back(WidgetTester tester) async {
    await tester.binding.handlePopRoute();
    await settle(tester);
  }

  Finder bell(Type screen) =>
      find.descendant(of: find.byType(screen), matching: find.byType(AnnouncementBell));

  /// Číslo na zvonku, `null` = zvonek bez čísla.
  String? badge(WidgetTester tester, Type screen) {
    final widget = tester.widget<Badge>(
      find.descendant(of: bell(screen), matching: find.byType(Badge)),
    );
    return widget.isLabelVisible ? (widget.label! as Text).data : null;
  }

  Future<void> openTab(WidgetTester tester, String label) => tap(
        tester,
        find.descendant(of: find.byType(NavigationBar), matching: find.text(label)),
      );

  Future<void> returnFromBackground(WidgetTester tester) async {
    for (final state in [
      AppLifecycleState.inactive,
      AppLifecycleState.hidden,
      AppLifecycleState.paused,
      AppLifecycleState.hidden,
      AppLifecycleState.inactive,
      AppLifecycleState.resumed,
    ]) {
      tester.binding.handleAppLifecycleStateChanged(state);
    }
    await settle(tester);
  }

  Future<void> tapPush(WidgetTester tester, ProviderContainer container, Map<String, String> data) async {
    container.read(notificationNavigationProvider).handle(data);
    await settle(tester);
  }

  group('C1 zvonek', () {
    testWidgets('na Docházce i Akcích je stejné číslo z jednoho dotazu', (tester) async {
      await start(tester);
      expect(badge(tester, AttendanceScreen), '2');

      await openTab(tester, 'Akce');
      expect(badge(tester, EventsScreen), '2');
      expect(server.count(_count), 1);
    });

    testWidgets('po přečtení klesne na obou, bez nepřečtených je bez čísla', (tester) async {
      await start(tester);
      await openTab(tester, 'Akce');
      await tap(tester, bell(EventsScreen));
      await tap(tester, find.text('Sraz na hody'));
      await back(tester);
      await back(tester);
      expect(badge(tester, EventsScreen), '1');

      await openTab(tester, 'Docházka');
      expect(badge(tester, AttendanceScreen), '1');

      await tap(tester, bell(AttendanceScreen));
      await tap(tester, find.byTooltip('Označit vše jako přečtené'));
      expect(find.byTooltip('Označit vše jako přečtené'), findsNothing);
      expect(find.bySemanticsLabel('Nepřečtené'), findsNothing);
      await back(tester);
      expect(badge(tester, AttendanceScreen), isNull);
    });

    testWidgets('po smazání oznámení se srovná', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      server.failures['POST $_base/5/read'] = (500, null);
      await start(tester);
      await tap(tester, bell(AttendanceScreen));
      await tap(tester, find.text('Sraz na hody'));
      await tap(tester, find.byTooltip('Smazat oznámení'));
      await tap(tester, find.text('Smazat'));
      await back(tester);
      expect(badge(tester, AttendanceScreen), '1');
    });

    testWidgets('po návratu do aplikace se načte znovu, jinak se neptá', (tester) async {
      await start(tester);
      server.items[4]!['isRead'] = true;
      await tester.pump(const Duration(minutes: 30));
      expect(server.count(_count), 1);

      await returnFromBackground(tester);
      expect(badge(tester, AttendanceScreen), '1');
      expect(server.count(_count), 2);
    });

    test('po přijetí upozornění v otevřené aplikaci se načte znovu', () async {
      final messenger = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
      final shown = <MethodCall>[];
      const channel = MethodChannel('dexterous.com/flutter/local_notifications');
      messenger.setMockMethodCallHandler(channel, (call) async {
        shown.add(call);
        return null;
      });
      addTearDown(() => messenger.setMockMethodCallHandler(channel, null));

      final container = newApp(realPush: true);
      container.listen(unreadAnnouncementsProvider, (_, __) {});
      expect(await container.read(unreadAnnouncementsProvider.future), 2);
      final push = container.read(pushNotificationsProvider);

      await push.handleForegroundMessage(const RemoteMessage(data: {'eventId': '1'}));
      await container.read(unreadAnnouncementsProvider.future);
      expect(server.count(_count), 1);

      server.items[9] = _Server._item(9, 'Nové', 'Text');
      await push.handleForegroundMessage(const RemoteMessage(data: {'announcementId': '9'}));
      expect(await container.read(unreadAnnouncementsProvider.future), 3);
      expect((shown.last.arguments as Map)['payload'], '{"announcementId":"9"}');
    });

    for (final (reason, fail) in [
      ('chyba serveru', (_Server s) => s.failures[_count] = (500, {'error': 'Spadlo to.'})),
      ('starý server', (_Server s) => s.failures[_count] = (404, null)),
      ('bez signálu', (_Server s) => s.offline = true),
    ]) {
      testWidgets('nenačtený počet: $reason, zvonek je bez čísla a bez hlášky', (tester) async {
        fail(server);
        await start(tester);
        expect(badge(tester, AttendanceScreen), isNull);
        expect(find.byType(SnackBar), findsNothing);
        expect(find.byType(AlertDialog), findsNothing);

        await openTab(tester, 'Akce');
        expect(badge(tester, EventsScreen), isNull);
        await tap(tester, bell(EventsScreen));
        expect(find.byType(AnnouncementsScreen), findsOneWidget);
      });
    }

    testWidgets('když se počet po návratu nenačte, staré číslo zmizí', (tester) async {
      await start(tester);
      expect(badge(tester, AttendanceScreen), '2');
      server.offline = true;
      await returnFromBackground(tester);
      expect(badge(tester, AttendanceScreen), isNull);
    });

    testWidgets('vejde se na úzký telefon i s velkým písmem', (tester) async {
      tester.platformDispatcher.textScaleFactorTestValue = 1.6;
      addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
      await start(tester, size: const Size(320, 900));
      await openTab(tester, 'Akce');
      expect(bell(EventsScreen), findsOneWidget);
      expect(tester.takeException(), isNull);
    });
  });

  group('C2 seznam a detail', () {
    testWidgets('seznam drží pořadí serveru a odlišuje připnutá a nepřečtená', (tester) async {
      await start(tester, location: AppRoutes.announcements);

      final tops = [
        for (final title in ['Klíče od zkušebny', 'Sraz na hody', 'Fotky'])
          tester.getTopLeft(find.text(title)).dy,
      ];
      expect(tops, [...tops]..sort());
      expect(find.byIcon(Icons.push_pin), findsOneWidget);
      expect(find.byIcon(Icons.circle), findsNWidgets(2));
      expect(tester.widget<Text>(find.text('Sraz na hody')).style!.fontWeight, FontWeight.bold);
      expect(tester.widget<Text>(find.text('Klíče od zkušebny')).style!.fontWeight, FontWeight.w500);

      final created = formatDateTimeLong(DateTime.utc(2027, 1, 3, 17, 5).toLocal());
      expect(find.text('První odstavec. Přihláška (https://a.cz/x).'), findsOneWidget);
      expect(find.text('Jana Nová · $created'), findsOneWidget);
      expect(find.text('$created · upraveno'), findsOneWidget);
      expect(find.text('Vedení souboru vidí, kdo oznámení otevřel.'), findsOneWidget);
      expect(server.requests.where((r) => r.startsWith('POST')), isEmpty, reason: 'seznam nic neoznačuje');
    });

    test('časy ze serveru jsou v místním čase telefonu', () {
      final item = AnnouncementListItem.fromJson(server.items[4]!);
      final detail = Announcement.fromJson(server.items[4]!);
      for (final time in [item.createdAt, item.updatedAt!, detail.createdAt, detail.updatedAt!]) {
        expect(time.isUtc, isFalse);
      }
      expect(detail.createdAt.isAtSameMomentAs(DateTime.utc(2027, 1, 3, 17, 5)), isTrue);
    });

    testWidgets('přečtení se odešle až po načtení detailu', (tester) async {
      final hold = server.holds['GET $_base/5'] = Completer<void>();
      await start(tester, location: AppRoutes.announcements);
      await tester.tap(find.text('Sraz na hody'));
      for (var i = 0; i < 5; i++) {
        await tester.pump(const Duration(milliseconds: 200));
      }
      expect(server.count('GET $_base/5'), 1);
      expect(server.count('POST $_base/5/read'), 0);

      hold.complete();
      await settle(tester);
      expect(server.count('POST $_base/5/read'), 1);
      expect(find.textContaining('První odstavec.\n\nPřihláška', findRichText: true), findsOneWidget);
      expect(find.text('Vedení souboru vidí, kdo oznámení otevřel.'), findsOneWidget);
    });

    testWidgets('přečtené se znovu neoznačuje', (tester) async {
      await start(tester, location: AppRoutes.announcementFor(2));
      expect(find.text('Klíče od zkušebny'), findsOneWidget);
      expect(server.count('POST $_base/2/read'), 0);
    });

    testWidgets('selhání přečtení nezakryje text a nic nehlásí', (tester) async {
      server.failures['POST $_base/5/read'] = (500, {'error': 'Spadlo to.'});
      await start(tester, location: AppRoutes.announcementFor(5));
      expect(server.count('POST $_base/5/read'), 1);
      expect(find.text('Sraz na hody'), findsOneWidget);
      expect(find.text('Spadlo to.'), findsNothing);
      expect(find.byType(SnackBar), findsNothing);
    });

    testWidgets('výpadek po návratu do aplikace nechá text, smazané zmizí', (tester) async {
      await start(tester, location: AppRoutes.announcementFor(5));
      server.offline = true;
      await returnFromBackground(tester);
      expect(find.text('Sraz na hody'), findsOneWidget);
      expect(find.textContaining('Bez připojení'), findsOneWidget);

      server.offline = false;
      server.items.remove(5);
      await returnFromBackground(tester);
      expect(find.text('Sraz na hody'), findsNothing);
      expect(find.text('Oznámení už neexistuje.'), findsOneWidget);
    });

    testWidgets('v tmavém režimu má text i odkaz světlou barvu', (tester) async {
      tester.platformDispatcher.platformBrightnessTestValue = Brightness.dark;
      addTearDown(tester.platformDispatcher.clearPlatformBrightnessTestValue);
      await start(tester, location: AppRoutes.announcements);
      expect(tester.widget<Text>(find.text('Sraz na hody')).style!.color, DemizonPalette.dark.textPrimary);

      await tap(tester, find.text('Sraz na hody'));
      expect(tester.widget<Text>(find.text('Sraz na hody')).style!.color, DemizonPalette.dark.textPrimary);
      final colors = <String, Color?>{};
      tester
          .widget<RichText>(find.textContaining('První odstavec', findRichText: true))
          .text
          .visitChildren((span) {
        if (span is TextSpan && span.text != null) colors[span.text!] = span.style?.color;
        return true;
      });
      expect(colors['https://a.cz/x'], DemizonPalette.dark.accentText);
    });

    for (final isOpened in [true, false]) {
      testWidgets('odkaz se otevře v prohlížeči, povedlo se: $isOpened', (tester) async {
        final calls = <MethodCall>[];
        const channel = MethodChannel('plugins.flutter.io/url_launcher');
        tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(channel, (call) async {
          calls.add(call);
          return isOpened;
        });
        addTearDown(() => tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(channel, null));
        await start(tester, location: AppRoutes.announcementFor(5));

        final links = <TapGestureRecognizer>[];
        tester
            .widget<RichText>(find.textContaining('První odstavec', findRichText: true))
            .text
            .visitChildren((span) {
          if (span is TextSpan && span.recognizer != null) {
            expect(span.text, 'https://a.cz/x');
            links.add(span.recognizer! as TapGestureRecognizer);
          }
          return true;
        });
        links.single.onTap!();
        await settle(tester);

        final arguments = calls.single.arguments as Map;
        expect(calls.single.method, 'launch');
        expect(arguments['url'], 'https://a.cz/x');
        expect(arguments['useWebView'], isFalse);
        expect(find.text('Odkaz se nepodařilo otevřít.'), isOpened ? findsNothing : findsOneWidget);
      });
    }

    testWidgets('prázdný seznam a chyba načtení mají vlastní text', (tester) async {
      server.items.clear();
      await start(tester, location: AppRoutes.announcements);
      expect(find.text('Zatím tu není žádné oznámení.'), findsOneWidget);

      server.failures['GET $_base'] = (500, null);
      await returnFromBackground(tester);
      expect(find.text('Nepodařilo se načíst oznámení.'), findsOneWidget);
    });
  });

  group('C3 správa', () {
    const create = 'POST $_base';
    Finder field(String label) => find.widgetWithText(TextFormField, label);

    Future<void> fill(WidgetTester tester, String title, String body) async {
      await tester.enterText(field('Nadpis'), title);
      await tester.enterText(field('Text'), body);
      await settle(tester);
    }

    for (final (roles, allowed) in [
      (<String>[], false),
      (['ContentManager', 'CostumeKeeper'], false),
      ([kLeaderRole], true),
      ([kAdminRole], true),
    ]) {
      testWidgets('role $roles: ${allowed ? 'smí' : 'nesmí'}', (tester) async {
        tokens.memberRoles = roles;
        final container = await start(tester, location: AppRoutes.announcements);
        final matcher = allowed ? findsOneWidget : findsNothing;
        expect(find.byTooltip('Nové oznámení'), matcher);

        await tap(tester, find.text('Sraz na hody'));
        expect(find.byTooltip('Upravit oznámení'), matcher);
        expect(find.byTooltip('Smazat oznámení'), matcher);
        expect(find.text('Eva Žáková'), matcher);
        expect(server.count('GET $_base/5/readers'), allowed ? greaterThan(0) : 0);

        for (final location in [AppRoutes.announcementCreate, AppRoutes.announcementEditFor(5)]) {
          container.read(routerProvider).go(location);
          await settle(tester);
          expect(find.byType(AnnouncementEditorScreen), matcher);
        }
      });
    }

    testWidgets('kdo nečetl: počet zahrne i právě přečtené, chyba nezakryje text', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      await start(tester, location: AppRoutes.announcementFor(5));
      expect(find.text('Otevřelo: 12'), findsOneWidget);
      expect(find.text('Neotevřelo: 2'), findsOneWidget);

      server.failures['GET $_base/5/readers'] = (500, null);
      await returnFromBackground(tester);
      expect(find.text('Nepodařilo se načíst, kdo oznámení otevřel.'), findsOneWidget);
      expect(find.text('Sraz na hody'), findsOneWidget);
    });

    for (final notify in [true, false]) {
      testWidgets('nové oznámení, upozornění: $notify', (tester) async {
        tokens.memberRoles = [kLeaderRole];
        await start(tester, location: AppRoutes.announcements);
        await tap(tester, find.byTooltip('Nové oznámení'));
        final toggle = find.widgetWithText(SwitchListTile, 'Poslat upozornění');
        expect(tester.widget<SwitchListTile>(toggle).value, isTrue);
        if (!notify) await tap(tester, toggle);

        await fill(tester, ' Zájezd ', ' Odjezd v 7.\n\nPrší. ');
        await tap(tester, find.text('Připnout nahoru'));
        await tap(tester, find.text('Zveřejnit'));

        expect(server.bodies[create], {
          'title': 'Zájezd',
          'body': 'Odjezd v 7.\n\nPrší.',
          'isPinned': true,
          'notify': notify,
        });
        expect(find.byType(AnnouncementEditorScreen), findsNothing);
        expect(find.text('Zájezd'), findsOneWidget);
      });
    }

    testWidgets('prázdné a příliš dlouhé pole se neodešle', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      await start(tester, location: AppRoutes.announcementCreate);
      await fill(tester, '  ', '');
      await tap(tester, find.text('Zveřejnit'));
      expect(find.text('Vyplňte nadpis.'), findsOneWidget);
      expect(find.text('Vyplňte text.'), findsOneWidget);

      await fill(tester, '🎻' * 60, 'x');
      await tap(tester, find.text('Zveřejnit'));
      expect(find.textContaining('Nejvýš 100 znaků'), findsOneWidget);
      expect(server.count(create), 0);
    });

    testWidgets('delší text se neořízne, ale ohlásí', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      await start(tester, location: AppRoutes.announcementCreate);
      final body = '${'a' * 4100} konec';
      await fill(tester, 'Nadpis', body);
      expect(tester.widget<TextFormField>(field('Text')).controller!.text, body);

      await tester.ensureVisible(find.text('Zveřejnit'));
      await tap(tester, find.text('Zveřejnit'));
      expect(find.textContaining('Nejvýš 4000 znaků'), findsOneWidget);
      expect(server.count(create), 0);
    });

    testWidgets('během ukládání nejde odeslat podruhé ani odejít', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      final hold = server.holds[create] = Completer<void>();
      await start(tester, location: AppRoutes.announcementCreate);
      await fill(tester, 'A', 'B');
      final send = tester.widget<FilledButton>(find.byType(FilledButton)).onPressed!;
      send();
      send();
      await tester.pump(const Duration(milliseconds: 100));
      expect(tester.widget<FilledButton>(find.byType(FilledButton)).onPressed, isNull);

      await tester.binding.handlePopRoute();
      await tester.pump(const Duration(milliseconds: 500));
      expect(find.byType(AnnouncementEditorScreen), findsOneWidget);
      expect(find.text('Neuložené změny'), findsNothing);

      hold.complete();
      await settle(tester);
      expect(server.count(create), 1);
      expect(find.byType(AnnouncementEditorScreen), findsNothing);
    });

    testWidgets('neúspěch nechá rozepsaný text, výpadek varuje před druhým odesláním', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      await start(tester, location: AppRoutes.announcementCreate);
      await fill(tester, 'A', 'Rozepsaný text');
      server.failures[create] = (400, {'error': 'Nadpis je moc dlouhý.'});
      await tap(tester, find.text('Zveřejnit'));
      expect(find.text('Nadpis je moc dlouhý.'), findsOneWidget);
      await tap(tester, find.text('OK'));

      server.offline = true;
      await tap(tester, find.text('Zveřejnit'));
      expect(find.textContaining('podívejte se do seznamu'), findsOneWidget);
      await tap(tester, find.text('OK'));
      expect(find.text('Rozepsaný text'), findsOneWidget);
    });

    testWidgets('úprava začíná od čerstvého textu, upozornění nenabízí', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      await start(tester, location: AppRoutes.announcements);
      await tap(tester, find.text('Sraz na hody'));
      server.items[5]!['body'] = 'Mezitím změněno';
      await tap(tester, find.byTooltip('Upravit oznámení'));
      expect(find.text('Mezitím změněno'), findsOneWidget);
      expect(find.text('Poslat upozornění'), findsNothing);

      await tester.enterText(field('Nadpis'), 'Sraz jinde');
      await tap(tester, find.text('Uložit'));
      expect(server.bodies['PUT $_base/5'], {
        'title': 'Sraz jinde',
        'body': 'Mezitím změněno',
        'isPinned': false,
      });
      expect(find.byType(AnnouncementDetailScreen), findsOneWidget);
      expect(find.text('Sraz jinde'), findsOneWidget);
      await back(tester);
      expect(find.text('Sraz jinde'), findsOneWidget);
    });

    testWidgets('mazání se ptá', (tester) async {
      tokens.memberRoles = [kAdminRole];
      await start(tester, location: AppRoutes.announcements);
      await tap(tester, find.text('Sraz na hody'));
      await tap(tester, find.byTooltip('Smazat oznámení'));
      await tap(tester, find.text('Zrušit'));
      expect(server.count('DELETE $_base/5'), 0);

      await tap(tester, find.byTooltip('Smazat oznámení'));
      await tap(tester, find.text('Smazat'));
      expect(server.count('DELETE $_base/5'), 1);
      expect(find.byType(AnnouncementDetailScreen), findsNothing);
      expect(find.text('Fotky'), findsOneWidget);
      expect(find.text('Sraz na hody'), findsNothing);
    });

    testWidgets('odchod s neuloženými změnami se ptá, i po klepnutí na upozornění', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      final container = await start(tester, location: AppRoutes.announcementEditFor(5));
      await tester.enterText(field('Text'), 'Rozepsáno');
      await settle(tester);

      await back(tester);
      expect(find.text('Neuložené změny'), findsOneWidget);
      await tap(tester, find.text('Pokračovat v úpravách'));
      expect(find.text('Rozepsáno'), findsOneWidget);

      await tapPush(tester, container, {'announcementId': '4'});
      await tap(tester, find.text('Zahodit'));
      expect(find.byType(AnnouncementEditorScreen), findsNothing);
      expect(find.text('Fotky'), findsOneWidget);
      expect(server.count('PUT $_base/5'), 0);
    });

    testWidgets('beze změny ani při odhlášení se odchod neptá', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      final container = await start(tester, location: AppRoutes.announcementCreate);
      await back(tester);
      expect(find.byType(AttendanceScreen), findsOneWidget);

      unawaited(container.read(routerProvider).push(AppRoutes.announcementCreate));
      await settle(tester);
      await fill(tester, 'A', 'B');
      unawaited(container.read(authControllerProvider.notifier).logout());
      await settle(tester);
      expect(find.text('Neuložené změny'), findsNothing);
      expect(find.byType(LoginScreen), findsOneWidget);
    });
  });

  group('C4 klepnutí na upozornění', () {
    testWidgets('otevře detail a zpět vede přes seznam na Docházku', (tester) async {
      final container = await start(tester);
      await tapPush(tester, container, {'announcementId': '5'});
      expect(find.byType(AnnouncementDetailScreen), findsOneWidget);
      expect(find.text('Sraz na hody'), findsOneWidget);

      await back(tester);
      expect(find.byType(AnnouncementsScreen), findsOneWidget);
      await back(tester);
      expect(badge(tester, AttendanceScreen), '1');

      await tapPush(tester, container, {'announcementId': '5'});
      await tap(tester, find.byType(BackButton));
      await tap(tester, find.byType(BackButton));
      expect(find.byType(AttendanceScreen), findsOneWidget);
    });

    testWidgets('smazané oznámení to řekne', (tester) async {
      final container = await start(tester);
      await tapPush(tester, container, {'announcementId': '77'});
      expect(find.text('Oznámení už neexistuje.'), findsOneWidget);
      expect(find.byTooltip('Upravit oznámení'), findsNothing);
    });

    testWidgets('potvrzení mazání neplatí pro oznámení otevřené z dalšího upozornění', (tester) async {
      tokens.memberRoles = [kLeaderRole];
      final container = await start(tester);
      await tapPush(tester, container, {'announcementId': '5'});
      await tap(tester, find.byTooltip('Smazat oznámení'));
      await tapPush(tester, container, {'announcementId': '4'});
      if (find.text('Smazat').evaluate().isNotEmpty) await tap(tester, find.text('Smazat'));

      expect(server.requests.where((r) => r.startsWith('DELETE')), isEmpty);
      expect(find.text('Jsou na webu.'), findsOneWidget);
    });

    for (final (screen, first, second) in [
      (EventDetailScreen, {'eventId': '5'}, {'eventId': '6'}),
      (EventProgramScreen, {'eventId': '5', 'program': 'true'}, {'eventId': '6', 'program': 'true'}),
      (CostumeTransferScreen, {'costumeTransferId': '5'}, {'costumeTransferId': '6'}),
    ]) {
      testWidgets('$screen: další upozornění otevře nový stav, ne předchozí záznam', (tester) async {
        final container = await start(tester);
        await tapPush(tester, container, first);
        final previous = tester.state(find.byType(screen));
        await tapPush(tester, container, second);
        expect(tester.state(find.byType(screen)), isNot(same(previous)));
        expect(previous.mounted, isFalse);
      });
    }

    testWidgets('už otevřený detail se načte znovu', (tester) async {
      final container = await start(tester);
      server.failures['GET $_base/5'] = (500, null);
      await tapPush(tester, container, {'announcementId': '5'});
      expect(find.text('Nepodařilo se načíst oznámení.'), findsOneWidget);

      server.failures.clear();
      await tapPush(tester, container, {'announcementId': '5'});
      expect(find.text('Sraz na hody'), findsOneWidget);
    });
  });

  test('C5 nová session zahodí data minulého člena', () async {
    final container = newApp();
    container.listen(unreadAnnouncementsProvider, (_, __) {});
    container.listen(announcementsProvider, (_, __) {});
    container.listen(announcementProvider(2), (_, __) {});
    container.listen(announcementReadersProvider(2), (_, __) {});
    Future<void> load() => Future.wait([
          container.read(unreadAnnouncementsProvider.future),
          container.read(announcementsProvider.future),
          container.read(announcementProvider(2).future),
          container.read(announcementReadersProvider(2).future),
        ]);
    await load();

    invalidateSessionData(container.invalidate);

    await load();
    for (final request in [_count, 'GET $_base', 'GET $_base/2', 'GET $_base/2/readers']) {
      expect(server.count(request), 2, reason: request);
    }
  });
}
