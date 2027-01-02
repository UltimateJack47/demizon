import 'dart:async';
import 'dart:convert';

import 'package:demizon/app.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/notifications/notification_navigation.dart';
import 'package:demizon/core/notifications/push_notifications.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/router.dart';
import 'package:demizon/core/routes.dart';
import 'package:demizon/features/announcements/announcement_detail_screen.dart';
import 'package:demizon/features/announcements/announcements_screen.dart';
import 'package:demizon/features/attendance/attendance_screen.dart';
import 'package:demizon/features/costumes/costume_logic.dart';
import 'package:demizon/features/costumes/costume_store_screen.dart';
import 'package:demizon/features/costumes/costume_transfer_screen.dart';
import 'package:demizon/features/costumes/my_costumes_screen.dart';
import 'package:demizon/features/events/event_detail_screen.dart';
import 'package:demizon/features/events/event_program_screen.dart';
import 'package:demizon/features/events/events_screen.dart';
import 'package:demizon/features/gallery/gallery_screen.dart';
import 'package:demizon/features/profile/profile_screen.dart';
import 'package:dio/dio.dart';
import 'package:firebase_messaging/firebase_messaging.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:intl/date_symbol_data_local.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Každý cíl notifikace se skutečným routerem: otevře se správná obrazovka a dá se z ní dojít
/// zpátky až k tabům. Cesty na telefonu jsou tři: notifikace aplikaci spustí, přivede ji
/// z pozadí, nebo přijde do otevřené.
class _Tokens implements TokenStorage {
  _Tokens(this.memberRoles);

  final List<String> memberRoles;

  @override
  bool isExpiringSoon = false;

  @override
  Future<void> initialize() async {}

  @override
  Future<String?> readAccessToken() async => 'access';

  @override
  Future<String?> readRefreshToken() async => 'refresh';

  @override
  Future<String?> get login async => 'clen';

  @override
  Future<List<String>> get roles async => memberRoles;

  @override
  Future<int?> get memberId async => 7;

  @override
  Future<bool> get gcalConnected async => false;

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Zná jen předávku. Ostatní obrazovky ukážou prázdno nebo chybu, cesta zpět na datech nezávisí.
class _Server implements HttpClientAdapter {
  @override
  Future<ResponseBody> fetch(RequestOptions options, Stream<Uint8List>? requestStream, Future<void>? cancelFuture) async {
    if (options.path == '/api/costumes/me/qr') return ResponseBody.fromBytes(_qr, 200);
    final body = switch (options.path) {
      '/api/costumes/transfers/5' => {
          'id': 5,
          'status': 'Pending',
          'from': {'memberId': 1, 'fullName': 'Petr Adam', 'isDeleted': false},
          'to': {'memberId': 7, 'fullName': 'Jana Nová', 'isDeleted': false},
          'createdBy': {'memberId': 1, 'fullName': 'Petr Adam', 'isDeleted': false},
          'createdAt': '2027-01-02T10:00:00Z',
          'lines': const <Object>[],
        },
      '/api/costumes/me' => {'holdings': const <Object>[], 'incoming': const <Object>[], 'outgoing': const <Object>[]},
      '/api/announcements/unread-count' => {'count': 0},
      _ => const <Object>[],
    };
    return ResponseBody.fromString(jsonEncode(body), 200, headers: {
      Headers.contentTypeHeader: [Headers.jsonContentType],
    });
  }

  @override
  void close({bool force = false}) {}
}

/// Nejmenší platné PNG místo QR kódu.
final _qr = base64Decode(
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==');

const _channel = MethodChannel('dexterous.com/flutter/local_notifications');
const _permissions = MethodChannel('flutter.baseflow.com/permissions/methods');

typedef _Target = ({String name, Map<String, String> data, List<String> roles, List<Type> wayBack});

/// `wayBack`: otevřená obrazovka a pak kam vede každé další „zpět“. Poslední má pod sebou taby.
const _targets = <_Target>[
  (name: 'akce', data: {'eventId': '5'}, roles: [], wayBack: [EventDetailScreen, EventsScreen]),
  (
    name: 'program akce',
    data: {'eventId': '5', 'program': 'true'},
    roles: [],
    wayBack: [EventProgramScreen, EventDetailScreen, EventsScreen],
  ),
  (name: 'zkouška', data: {'rehearsalDate': '2027-01-08'}, roles: [], wayBack: [EventDetailScreen, EventsScreen]),
  (
    name: 'předávka krojů, člen',
    data: {'costumeTransferId': '5'},
    roles: [],
    wayBack: [CostumeTransferScreen, MyCostumesScreen, ProfileScreen],
  ),
  (
    name: 'předávka krojů, správce krojárky',
    data: {'costumeTransferId': '5'},
    roles: [kCostumeKeeperRole],
    wayBack: [CostumeTransferScreen, CostumeStoreScreen],
  ),
  (
    name: 'předávka, kterou nejde načíst',
    data: {'costumeTransferId': '77'},
    roles: [],
    wayBack: [CostumeTransferScreen, MyCostumesScreen, ProfileScreen],
  ),
  (name: 'připomínka vrácení', data: {'costumes': 'mine'}, roles: [], wayBack: [MyCostumesScreen, ProfileScreen]),
  (
    name: 'oznámení',
    data: {'announcementId': '5'},
    roles: [],
    wayBack: [AnnouncementDetailScreen, AnnouncementsScreen, AttendanceScreen],
  ),
];

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final messenger = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;

  /// Payload notifikace, která aplikaci spustila.
  String? launchPayload;
  String? shownPayload;

  setUpAll(() async => initializeDateFormatting(czechLocale));
  setUp(() {
    SharedPreferences.setMockInitialValues({});
    launchPayload = null;
    shownPayload = null;
    // Profil se ptá na stav povolení, bez odpovědi by se nenačetl.
    messenger.setMockMethodCallHandler(_permissions, (_) async => 0);
    messenger.setMockMethodCallHandler(_channel, (call) async {
      switch (call.method) {
        case 'initialize':
          return true;
        case 'show':
          shownPayload = (call.arguments as Map)['payload'] as String?;
        case 'getNotificationAppLaunchDetails':
          return {
            'notificationLaunchedApp': launchPayload != null,
            'notificationResponse': {'notificationResponseType': 0, 'payload': launchPayload},
          };
      }
      return null;
    });
  });
  tearDown(() {
    messenger.setMockMethodCallHandler(_channel, null);
    messenger.setMockMethodCallHandler(_permissions, null);
  });

  /// Načítání na pozadí nic neanimuje, samotné `pumpAndSettle` na odpověď nečeká.
  Future<void> settle(WidgetTester tester) async {
    await tester.pumpAndSettle();
    await tester.pump(const Duration(seconds: 1));
    await tester.pumpAndSettle();
  }

  ProviderContainer newApp(_Target target) {
    final container = ProviderContainer(overrides: [
      tokenStorageProvider.overrideWithValue(_Tokens(target.roles)),
    ]);
    addTearDown(container.dispose);
    final server = _Server();
    container.read(dioProvider).httpClientAdapter = server;
    container.read(refreshDioProvider).httpClientAdapter = server;
    return container;
  }

  Future<void> run(WidgetTester tester, ProviderContainer container) async {
    tester.view.devicePixelRatio = 1;
    tester.view.physicalSize = const Size(400, 1200);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(UncontrolledProviderScope(container: container, child: const DemizonApp()));
    await settle(tester);
  }

  /// Aplikace běží a je v ní otevřená obrazovka přes taby.
  Future<void> runInGallery(WidgetTester tester, ProviderContainer container) async {
    await run(tester, container);
    unawaited(container.read(routerProvider).push(AppRoutes.gallery));
    await settle(tester);
    expect(find.byType(GalleryScreen), findsOneWidget);
  }

  Future<void> expectWayBack(WidgetTester tester, _Target target, Future<void> Function() goBack) async {
    for (final (index, screen) in target.wayBack.indexed) {
      if (index > 0) {
        await goBack();
        await settle(tester);
        expect(find.byType(target.wayBack[index - 1]), findsNothing);
      }
      expect(find.byType(screen), findsOneWidget);
    }
    expect(find.byType(NavigationBar).hitTestable(), findsOneWidget);
  }

  for (final target in _targets) {
    group(target.name, () {
      testWidgets('spustí aplikaci, zpět vede šipka', (tester) async {
        final container = newApp(target);
        // `getInitialMessage` z FCM předává data stejně, jen dřív, než je kam navigovat.
        container.read(notificationNavigationProvider).handle(target.data);
        await run(tester, container);
        await expectWayBack(tester, target, () => tester.tap(find.byType(BackButton).hitTestable()));
      });

      testWidgets('přivede aplikaci z pozadí, zpět vede systémové tlačítko', (tester) async {
        final container = newApp(target);
        await runInGallery(tester, container);
        container.read(notificationNavigationProvider).handle(target.data);
        await settle(tester);
        await expectWayBack(tester, target, tester.binding.handlePopRoute);
      });

      testWidgets('přijde do otevřené aplikace, i když na ni člen klepne až po jejím ukončení', (tester) async {
        var container = newApp(target);
        await runInGallery(tester, container);
        await container.read(pushNotificationsProvider).handleForegroundMessage(RemoteMessage(data: target.data));
        final payload = shownPayload;
        expect(payload, isNotNull);

        await messenger.handlePlatformMessage(
          _channel.name,
          _channel.codec.encodeMethodCall(MethodCall('didReceiveNotificationResponse', {
            'notificationResponseType': 0,
            'payload': payload,
          })),
          (_) {},
        );
        await settle(tester);
        await expectWayBack(tester, target, () => tester.tap(find.byType(BackButton).hitTestable()));

        await tester.pumpWidget(const SizedBox());
        launchPayload = payload;
        container = newApp(target);
        await run(tester, container);
        await expectWayBack(tester, target, tester.binding.handlePopRoute);
      });
    });
  }

  testWidgets('předávka otevřená ze seznamu se vrátí na něj', (tester) async {
    final container = newApp(_targets.firstWhere((t) => t.roles.contains(kCostumeKeeperRole)));
    await run(tester, container);
    container.read(routerProvider).go(AppRoutes.myCostumes);
    await settle(tester);
    unawaited(container.read(routerProvider).push(AppRoutes.costumeTransferFor(5)));
    await settle(tester);
    await tester.tap(find.byType(BackButton).hitTestable());
    await settle(tester);
    expect(find.byType(MyCostumesScreen), findsOneWidget);
  });
}
