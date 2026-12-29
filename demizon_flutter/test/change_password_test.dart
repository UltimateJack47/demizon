import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';

import 'package:demizon/api/api_client.dart';
import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/notifications/device_registration.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/router.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/features/auth/login_screen.dart';
import 'package:demizon/features/profile/change_password_screen.dart';
import 'package:demizon/features/shell/main_shell.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:firebase_core/firebase_core.dart';
// ignore: depend_on_referenced_packages
import 'package:firebase_core_platform_interface/test.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:intl/date_symbol_data_local.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  String? access = 'access-1';
  String? refresh = 'refresh-1';
  String? savedLogin = 'clen';

  @override
  bool isExpiringSoon = false;

  @override
  Future<void> initialize() async {}

  @override
  Future<String?> readAccessToken() async => access;

  @override
  Future<String?> readRefreshToken() async => refresh;

  @override
  Future<String?> get login async => savedLogin;

  @override
  Future<List<String>> get roles async => const [];

  @override
  Future<int?> get memberId async => 7;

  @override
  Future<bool> get gcalConnected async => false;

  @override
  Future<void> saveTokens(TokenResponse response, String login) async {
    access = response.token;
    refresh = response.refreshToken;
    savedLogin = login;
    isExpiringSoon = false;
  }

  @override
  Future<void> clear() async {
    access = null;
    refresh = null;
    savedLogin = null;
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Server, na kterém platí vždy jen poslední vydaná dvojice tokenů.
class _Server implements HttpClientAdapter {
  int _issued = 1;
  final log = <String>[];

  /// Refresh tokeny zrušené přes `/api/auth/logout`.
  final revoked = <String>[];

  /// Když je nastavené, změna hesla se na serveru provede hned, ale odpověď dorazí až po dokončení.
  Completer<void>? holdPasswordResponse;
  Completer<void>? holdRefreshResponse;

  /// Token datového requestu se ověří až po dokončení.
  Completer<void>? holdData;
  final passwordChanged = Completer<void>();
  final refreshed = Completer<void>();
  int passwordStatus = 200;
  String? passwordError;

  /// Token, se kterým prošla registrace zařízení.
  final registeredWith = <Object?>[];
  int deviceStatus = 204;

  /// Odpověď na změnu hesla se ztratí.
  DioExceptionType? passwordFailure;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    log.add(options.path);

    if (options.path == '/api/auth/refresh') {
      final token = (options.data as Map<String, dynamic>)['refreshToken'];
      final response =
          token == 'refresh-$_issued' ? _issue() : _json(401, const {});
      if (!refreshed.isCompleted) refreshed.complete();
      await holdRefreshResponse?.future;
      return response;
    }

    if (options.path == '/api/auth/token') return _issue();

    if (options.path == '/api/auth/logout') {
      final body = options.data as Map<String, dynamic>;
      revoked.add(body['refreshToken'] as String);
      return ResponseBody.fromString('', 204);
    }

    if (options.path != changePasswordPath) await holdData?.future;

    if (options.headers['Authorization'] != 'Bearer access-$_issued') {
      return _json(401, const {});
    }

    if (options.path == _devicePath) {
      if (deviceStatus == 204) {
        registeredWith.add((options.data as Map<String, dynamic>)['token']);
      }
      return ResponseBody.fromString('', deviceStatus);
    }

    if (options.path == changePasswordPath) {
      if (passwordFailure case final type?) {
        throw DioException(requestOptions: options, type: type);
      }
      if (passwordStatus != 200) {
        return _json(passwordStatus, {'error': passwordError});
      }
      final response = _issue();
      passwordChanged.complete();
      await holdPasswordResponse?.future;
      return response;
    }

    return _json(200, const []);
  }

  ResponseBody _issue() {
    _issued++;
    return _json(200, {
      'token': 'access-$_issued',
      'refreshToken': 'refresh-$_issued',
      'expiresIn': 3600,
      'roles': <String>[],
      'memberId': 7,
    });
  }

  static ResponseBody _json(int status, Object body) => ResponseBody.fromString(
        jsonEncode(body),
        status,
        headers: {
          Headers.contentTypeHeader: [Headers.jsonContentType],
        },
      );

  @override
  void close({bool force = false}) {}
}

const _devicePath = '/api/notifications/device';

const _request = ChangePasswordRequest(
  currentPassword: 'stare-heslo',
  newPassword: 'nove-heslo',
);

void main() {
  late _Tokens tokens;
  late _Server server;
  late ProviderContainer container;

  setUp(() {
    tokens = _Tokens();
    server = _Server();
    container = ProviderContainer(
      overrides: [tokenStorageProvider.overrideWithValue(tokens)],
    );
    container.read(dioProvider).httpClientAdapter = server;
    container.read(refreshDioProvider).httpClientAdapter = server;
  });

  tearDown(() => container.dispose());

  Future<void> changePassword() =>
      container.read(authControllerProvider.notifier).changePassword(_request);

  void expectSignedInWith(int issued) {
    expect(
      container.read(authControllerProvider).requireValue,
      isA<Authenticated>(),
    );
    expect(tokens.access, 'access-$issued');
    expect(tokens.refresh, 'refresh-$issued');
  }

  test('po změně hesla se uloží nové tokeny a další request s nimi projde',
      () async {
    await container.read(authControllerProvider.future);

    await changePassword();

    expectSignedInWith(2);
    await container.read(apiClientProvider).getUpcomingEvents();
    expect(server.log, isNot(contains('/api/auth/refresh')));
  });

  test('request se starým tokenem během změny hesla člena neodhlásí', () async {
    await container.read(authControllerProvider.future);
    server.holdPasswordResponse = Completer<void>();
    server.holdData = Completer<void>();
    final api = container.read(apiClientProvider);

    final sentBefore = api.getUpcomingEvents();
    await pumpEventQueue();
    expect(server.log, ['/api/events/upcoming']);
    final change = changePassword();
    await server.passwordChanged.future;
    // Server už zná nové heslo, takže starý token dostane 401 dřív, než dorazí nové tokeny.
    server.holdData!.complete();
    final sentDuring = api.getUpcomingEvents();
    await pumpEventQueue();
    server.holdPasswordResponse!.complete();

    await change;
    expect(await sentBefore, isEmpty);
    expect(await sentDuring, isEmpty);
    await pumpEventQueue();
    expectSignedInWith(2);
    expect(server.log, isNot(contains('/api/auth/refresh')));
  });

  test('obnova rozběhlá před změnou hesla nové tokeny nepřepíše', () async {
    await container.read(authControllerProvider.future);
    tokens.isExpiringSoon = true;
    server.holdRefreshResponse = Completer<void>();

    final events = container.read(apiClientProvider).getUpcomingEvents();
    await server.refreshed.future;
    final change = changePassword();
    await pumpEventQueue();
    expect(server.log, isNot(contains(changePasswordPath)));
    server.holdRefreshResponse!.complete();

    await Future.wait([events, change]);
    expectSignedInWith(3);
  });

  test('token před vypršením se obnoví a změna hesla projde', () async {
    await container.read(authControllerProvider.future);
    tokens.isExpiringSoon = true;

    await changePassword().timeout(const Duration(seconds: 5));

    expectSignedInWith(3);
  });

  test('neúspěšná změna hesla nechá tokeny a další requesty neblokuje',
      () async {
    await container.read(authControllerProvider.future);
    server.passwordStatus = 400;

    await expectLater(changePassword(), throwsA(isA<DioException>()));

    expectSignedInWith(1);
    expect(
      await container.read(apiClientProvider).getUpcomingEvents(),
      isEmpty,
    );
  });

  group('upozornění zapnutá v tomhle zařízení', () {
    TestWidgetsFlutterBinding.ensureInitialized();
    final messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    const messaging = MethodChannel('plugins.flutter.io/firebase_messaging');
    const permissions =
        MethodChannel('flutter.baseflow.com/permissions/methods');

    setUpAll(() async {
      setupFirebaseCoreMocks();
      await Firebase.initializeApp();
      await initializeDateFormatting('cs');
    });

    setUp(() {
      SharedPreferences.setMockInitialValues({kNotificationsPrefKey: true});
      messenger.setMockMethodCallHandler(
        messaging,
        (call) async =>
            call.method == 'Messaging#getToken' ? {'token': 'fcm-1'} : null,
      );
      // 1 = PermissionStatus.granted
      messenger.setMockMethodCallHandler(permissions, (_) async => 1);
    });

    tearDown(() {
      messenger.setMockMethodCallHandler(messaging, null);
      messenger.setMockMethodCallHandler(permissions, null);
    });

    test('se po změně hesla zaregistrují znovu s novým tokenem', () async {
      await container.read(authControllerProvider.future);

      await changePassword().timeout(const Duration(seconds: 5));
      await pumpEventQueue();

      expect(server.registeredWith, ['fcm-1']);
      expect(server.log, [changePasswordPath, _devicePath]);
      expectSignedInWith(2);
    });

    test('selhání registrace změnu hesla nepokazí', () async {
      await container.read(authControllerProvider.future);
      server.deviceStatus = 500;

      await changePassword();
      await pumpEventQueue();

      expect(server.log, contains(_devicePath));
      expect(server.registeredWith, isEmpty);
      expectSignedInWith(2);
    });

    test('se po neúspěšné změně hesla neregistrují', () async {
      await container.read(authControllerProvider.future);
      server.passwordStatus = 400;

      await expectLater(changePassword(), throwsA(isA<DioException>()));
      await pumpEventQueue();

      expect(server.log, isNot(contains(_devicePath)));
    });

    test('se po odhlášení během změny hesla neregistrují', () async {
      await container.read(authControllerProvider.future);
      server.holdPasswordResponse = Completer<void>();
      final change = changePassword();
      await server.passwordChanged.future;

      await container.read(authControllerProvider.notifier).logout();
      server.holdPasswordResponse!.complete();
      await change;
      await pumpEventQueue();

      expect(server.log, isNot(contains(_devicePath)));
    });

    testWidgets('se v odhlášeném zařízení zaregistrují po novém přihlášení',
        (tester) async {
      Future<void> settle() async {
        for (var i = 0; i < 20; i++) {
          await tester.pump(const Duration(milliseconds: 50));
          // Interceptor vznikl v setUp, mimo falešný čas testu.
          await tester.runAsync(pumpEventQueue);
        }
      }

      await tester.pumpWidget(
        UncontrolledProviderScope(
          container: container,
          child: MaterialApp.router(
            theme: DemizonTheme.light,
            routerConfig: container.read(routerProvider),
          ),
        ),
      );
      await settle();
      expect(find.byType(MainShell), findsOneWidget);
      expect(server.registeredWith, hasLength(1));

      // Heslo se změnilo jinde: server odmítne access i refresh token.
      server._issue();
      unawaited(
        expectLater(
          container.read(apiClientProvider).getUpcomingEvents(),
          throwsA(isA<DioException>()),
        ),
      );
      await settle();
      expect(find.byType(LoginScreen), findsOneWidget);
      server.log.clear();
      server.registeredWith.clear();

      unawaited(
        container
            .read(authControllerProvider.notifier)
            .login('clen', 'nove-heslo'),
      );
      await settle();
      expect(find.byType(MainShell), findsOneWidget);
      expect(server.registeredWith, isNotEmpty);
    });
  });

  group('odpověď dorazí až po', () {
    const events = '/api/events/upcoming';

    for (final nextLogin in [null, 'jiny']) {
      final when = nextLogin == null ? 'odhlášení' : 'přihlášení jiného člena';

      Future<void> endSession() async {
        final auth = container.read(authControllerProvider.notifier);
        await auth.logout();
        if (nextLogin != null) await auth.login(nextLogin, 'heslo');
      }

      void expectSessionOf(int issued) {
        final state = container.read(authControllerProvider).requireValue;
        if (nextLogin == null) {
          expect(state, isA<Unauthenticated>());
          expect(tokens.access, isNull);
          expect(tokens.refresh, isNull);
        } else {
          expectSignedInWith(issued);
          expect((state as Authenticated).login, nextLogin);
          expect(tokens.savedLogin, nextLogin);
        }
      }

      test('$when: změna hesla tokeny nepřepíše a čekající request neodejde',
          () async {
        await container.read(authControllerProvider.future);
        server.holdPasswordResponse = Completer<void>();
        final change = changePassword();
        await server.passwordChanged.future;
        final waiting = expectLater(
          container.read(apiClientProvider).getUpcomingEvents(),
          throwsA(isA<DioException>()),
        );
        await pumpEventQueue();

        await endSession();
        server.holdPasswordResponse!.complete();
        await change;
        await waiting;

        expectSessionOf(3);
        expect(server.log, isNot(contains(events)));
        // Token ze změny hesla vznikl až po odhlášení, nikdo jiný by ho nezrušil.
        await pumpEventQueue();
        expect(server.revoked, ['refresh-1', 'refresh-2']);
      });

      test('$when: obnova tokeny nepřepíše a její request neodejde', () async {
        await container.read(authControllerProvider.future);
        tokens.isExpiringSoon = true;
        server.holdRefreshResponse = Completer<void>();
        final waiting = expectLater(
          container.read(apiClientProvider).getUpcomingEvents(),
          throwsA(isA<DioException>()),
        );
        await server.refreshed.future;

        await endSession();
        server.holdRefreshResponse!.complete();
        await waiting;

        expectSessionOf(3);
        expect(server.log, isNot(contains(events)));
        await pumpEventQueue();
        expect(server.revoked, ['refresh-1', 'refresh-2']);
      });
    }

    test('přihlášení jiného člena: odmítnutá obnova ho neodhlásí', () async {
      await container.read(authControllerProvider.future);
      tokens
        ..refresh = 'neplatny'
        ..isExpiringSoon = true;
      server.holdRefreshResponse = Completer<void>();
      final waiting = expectLater(
        container.read(apiClientProvider).getUpcomingEvents(),
        throwsA(isA<DioException>()),
      );
      await server.refreshed.future;

      final auth = container.read(authControllerProvider.notifier);
      await auth.logout();
      await auth.login('jiny', 'heslo');
      server.holdRefreshResponse!.complete();
      await waiting;
      await pumpEventQueue();

      expectSignedInWith(2);
    });

    test('přihlášení jiného člena: 401 se s jeho tokenem nezopakuje', () async {
      await container.read(authControllerProvider.future);
      server.holdData = Completer<void>();
      final sent = expectLater(
        container.read(apiClientProvider).getUpcomingEvents(),
        throwsA(isA<DioException>()),
      );
      await pumpEventQueue();

      final auth = container.read(authControllerProvider.notifier);
      await auth.logout();
      await auth.login('jiny', 'heslo');
      server.holdData!.complete();
      await sent;

      expect(server.log.where((path) => path == events), hasLength(1));
      expectSignedInWith(2);
    });
  });

  Future<void> submitForm(WidgetTester tester, String newPassword) async {
    await container.read(authControllerProvider.future);
    await tester.pumpWidget(
      UncontrolledProviderScope(
        container: container,
        child: MaterialApp(
          theme: DemizonTheme.light,
          home: const ChangePasswordScreen(),
        ),
      ),
    );

    final fields = find.byType(TextField);
    await tester.enterText(fields.at(0), 'stare-heslo');
    await tester.enterText(fields.at(1), newPassword);
    await tester.enterText(fields.at(2), newPassword);
    await tester.tap(find.byType(FilledButton));
    await tester.pumpAndSettle();
  }

  const maybeChanged =
      'Server neodpověděl, heslo se ale mohlo změnit. Zkuste se přihlásit novým heslem.';

  for (final type in [
    DioExceptionType.receiveTimeout,
    DioExceptionType.connectionError,
  ]) {
    testWidgets('ztracená odpověď (${type.name}): heslo se možná změnilo',
        (tester) async {
      server.passwordFailure = type;

      await submitForm(tester, 'nove-heslo');

      expect(find.text(maybeChanged), findsOneWidget);
    });
  }

  for (final (status, error, message) in [
    (400, 'Aktuální heslo je nesprávné.', 'Aktuální heslo je nesprávné.'),
    (400, 'Heslo musí mít alespoň 8 znaků.', 'Heslo musí mít alespoň 8 znaků.'),
    (429, null, 'Nepodařilo se změnit heslo.'),
    (504, null, maybeChanged),
  ]) {
    testWidgets('odpověď $status s chybou $error', (tester) async {
      server
        ..passwordStatus = status
        ..passwordError = error;

      await submitForm(tester, 'nove-heslo');

      expect(find.text(message), findsOneWidget);
    });
  }

  testWidgets('heslo pod 8 znaků se na server nepošle', (tester) async {
    await submitForm(tester, '1234567');

    expect(
      find.text('Nové heslo musí mít alespoň 8 znaků.'),
      findsOneWidget,
    );
    expect(server.log, isEmpty);
  });
}
