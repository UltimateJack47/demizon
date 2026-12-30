import 'dart:async';
import 'dart:convert';

import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/notifications/device_registration.dart';
import 'package:demizon/core/notifications/push_notifications.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:firebase_core/firebase_core.dart';
// ignore: depend_on_referenced_packages
import 'package:firebase_core_platform_interface/test.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  String? access = 'clen';
  String? refresh = 'refresh';

  @override
  bool isExpiringSoon = false;

  @override
  Future<void> initialize() async {}

  @override
  Future<String?> readAccessToken() async => access;

  @override
  Future<String?> readRefreshToken() async => refresh;

  @override
  Future<String?> get login async => access;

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
    isExpiringSoon = false;
  }

  /// Značka v úložišti ve chvíli, kdy se tokeny mazaly.
  bool? markedOnClear;

  @override
  Future<void> clear() async {
    markedOnClear = await _isMarked();
    access = null;
    refresh = null;
    isExpiringSoon = true;
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Server s registracemi zařízení. Access token je rovnou login člena.
class _Server implements HttpClientAdapter {
  /// Kdo dostává upozornění na který token.
  final devices = <String, String>{};
  final registrations = <String>{};
  bool rejectsTokens = false;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    final body = options.data;
    switch (options.path) {
      case '/api/auth/token':
        final login = (body as Map<String, dynamic>)['login'];
        return _json(200, {
          'token': login,
          'refreshToken': 'refresh',
          'expiresIn': 3600,
          'roles': <String>[],
          'memberId': 7,
        });
      case '/api/auth/logout':
        return ResponseBody.fromString('', 204);
    }

    final bearer = options.headers['Authorization'] as String?;
    if (rejectsTokens || bearer == null) return _json(401, const {});

    if (options.path == '/api/notifications/device') {
      expect(options.method, 'POST');
      final token = (body as Map<String, dynamic>)['token'] as String;
      registrations.add(token);
      devices[token] = bearer.substring('Bearer '.length);
      return ResponseBody.fromString('', 204);
    }
    return _json(200, const []);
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

/// Nativní Firebase: zrušený token nahradí až další dotaz na token.
class _Firebase {
  int _issued = 1;
  String? token = 'fcm-1';
  bool offline = false;
  int attempts = 0;

  /// Rušení se zastaví, dokud test nedovolí pokračovat.
  Completer<void>? hold;

  /// Značka v úložišti ve chvíli, kdy rušení začalo.
  bool? markedOnAttempt;

  Future<Object?> handle(MethodCall call) async {
    switch (call.method) {
      case 'Messaging#getToken':
        return {'token': token ??= 'fcm-${++_issued}'};
      case 'Messaging#deleteToken':
        attempts++;
        markedOnAttempt = await _isMarked();
        await hold?.future;
        if (offline) throw PlatformException(code: 'unavailable');
        token = null;
    }
    return null;
  }
}

Future<bool> _isMarked() async =>
    (await SharedPreferences.getInstance()).getBool(kRevokeDeviceTokenPrefKey) ?? false;

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final messenger = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
  const messaging = MethodChannel('plugins.flutter.io/firebase_messaging');
  const permissions = MethodChannel('flutter.baseflow.com/permissions/methods');
  const local = MethodChannel('dexterous.com/flutter/local_notifications');

  late _Tokens tokens;
  late _Server server;
  late _Firebase firebase;
  late ProviderContainer container;

  setUpAll(() async {
    setupFirebaseCoreMocks();
    await Firebase.initializeApp();
  });

  /// Nový proces aplikace nad stejným úložištěm.
  Future<void> startApp() async {
    container = ProviderContainer(
      overrides: [tokenStorageProvider.overrideWithValue(tokens)],
    );
    addTearDown(container.dispose);
    container.read(dioProvider).httpClientAdapter = server;
    container.read(refreshDioProvider).httpClientAdapter = server;
    await container.read(authControllerProvider.future);
    await pumpEventQueue();
  }

  setUp(() async {
    SharedPreferences.setMockInitialValues({kNotificationsPrefKey: true});
    tokens = _Tokens();
    server = _Server()..devices['fcm-1'] = 'clen';
    firebase = _Firebase();
    messenger.setMockMethodCallHandler(messaging, firebase.handle);
    messenger.setMockMethodCallHandler(
      local,
      (call) async => call.method == 'initialize' ? true : null,
    );
    // 1 = PermissionStatus.granted
    messenger.setMockMethodCallHandler(permissions, (_) async => 1);
  });

  tearDown(() async {
    // Fronta rušení a registrací je společná pro celý proces.
    if (firebase.hold?.isCompleted == false) firebase.hold!.complete();
    await pumpEventQueue();
    for (final channel in [messaging, permissions, local]) {
      messenger.setMockMethodCallHandler(channel, null);
    }
  });

  AuthController auth() => container.read(authControllerProvider.notifier);

  /// Přihlášení a registrace, kterou po něm pouští `MainShell`.
  Future<void> login(String login) async {
    await auth().login(login, 'heslo');
    unawaited(syncDeviceRegistration(container.read(apiClientProvider)));
    await pumpEventQueue();
  }

  bool signedOut() => container.read(authControllerProvider).requireValue is Unauthenticated;

  Future<void> expectRevoked() async {
    expect(signedOut(), isTrue);
    // Telefon mezitím mohl dostat nový token, server ale zná jen ten zrušený.
    expect(server.devices.keys, isNot(contains(firebase.token)));
    expect(server.registrations, isEmpty);
    expect(await _isMarked(), isFalse);
    final prefs = await SharedPreferences.getInstance();
    expect(prefs.getBool(kNotificationsPrefKey), isTrue);
  }

  test('odhlášení zruší token zařízení a volbu upozornění nechá zapnutou', () async {
    await startApp();
    expect(firebase.attempts, 0);

    await auth().logout();
    await pumpEventQueue();

    await expectRevoked();
    expect(firebase.attempts, 1);
  });

  test('odhlášení na Firebase nečeká a zrušení si předem poznamená', () async {
    await startApp();
    firebase.hold = Completer<void>();

    await auth().logout().timeout(const Duration(seconds: 5));
    expect(signedOut(), isTrue);
    await pumpEventQueue();

    expect(firebase.token, 'fcm-1');
    expect(tokens.markedOnClear, isTrue);
    expect(firebase.markedOnAttempt, isTrue);
    expect(await _isMarked(), isTrue);
  });

  test('bez signálu se zrušení dokončí při dalším startu', () async {
    await startApp();
    firebase.offline = true;
    await auth().logout();
    await pumpEventQueue();
    expect(signedOut(), isTrue);
    expect(firebase.token, 'fcm-1');
    expect(await _isMarked(), isTrue);

    firebase.offline = false;
    await startApp();

    await expectRevoked();
  });

  test('start s přihlášeným členem token vymění až při registraci', () async {
    SharedPreferences.setMockInitialValues({
      kNotificationsPrefKey: true,
      kRevokeDeviceTokenPrefKey: true,
    });
    await startApp();
    expect(firebase.attempts, 0);

    await syncDeviceRegistration(container.read(apiClientProvider));

    expect(server.registrations, {'fcm-2'});
    expect(await _isMarked(), isFalse);
  });

  test('start bez přihlášení a bez odhlášení nic neruší', () async {
    await tokens.clear();

    await startApp();

    expect(signedOut(), isTrue);
    expect(firebase.attempts, 0);
  });

  for (final next in ['clen', 'jiny']) {
    test('rychlé přihlášení ($next) počká na zrušení a zaregistruje nový token', () async {
      await startApp();
      final revocation = firebase.hold = Completer<void>();
      await auth().logout();
      await pumpEventQueue();
      firebase.hold = null;
      await login(next);
      expect(signedOut(), isFalse);
      expect(server.registrations, isEmpty);

      revocation.complete();
      await pumpEventQueue();

      expect(server.registrations, {'fcm-2'});
      expect(server.devices['fcm-2'], next);
      expect(firebase.token, 'fcm-2');
      expect(await _isMarked(), isFalse);
    });
  }

  test('událost s tokenem, který se právě ruší, ho nezaregistruje', () async {
    await startApp();
    unawaited(container.read(pushNotificationsProvider).start());
    await pumpEventQueue();
    firebase.hold = Completer<void>();
    await auth().logout();
    await auth().login('jiny', 'heslo');

    await messenger.handlePlatformMessage(
      messaging.name,
      messaging.codec.encodeMethodCall(
        const MethodCall('Messaging#onTokenRefresh', 'fcm-1'),
      ),
      (_) {},
    );
    await pumpEventQueue();
    expect(server.registrations, isEmpty);

    firebase.hold!.complete();
    await pumpEventQueue();
    expect(server.registrations, {'fcm-2'});
    expect(server.devices['fcm-2'], 'jiny');
  });

  test('odhlášení během předchozího rušení se nezapomene', () async {
    await startApp();
    final first = firebase.hold = Completer<void>();
    await auth().logout();
    await auth().login('jiny', 'heslo');
    await auth().logout();
    await pumpEventQueue();

    final second = firebase.hold = Completer<void>();
    first.complete();
    await pumpEventQueue();
    expect(firebase.attempts, 2);
    expect(await _isMarked(), isTrue);

    second.complete();
    await pumpEventQueue();
    await expectRevoked();
  });

  test('když se zrušení nepovede ani po přihlášení, token přejde na přihlášeného člena', () async {
    await startApp();
    firebase.offline = true;
    await auth().logout();
    await login('jiny');

    expect(server.devices, {'fcm-1': 'jiny'});
    expect(await _isMarked(), isTrue);

    firebase.offline = false;
    await syncDeviceRegistration(container.read(apiClientProvider));

    expect(server.registrations, {'fcm-1', 'fcm-2'});
    expect(await _isMarked(), isFalse);
  });

  test('konec session ze strany serveru zruší token taky', () async {
    await startApp();
    container.read(sessionExpiredProvider).fire();
    await pumpEventQueue();

    await expectRevoked();
  });

  test('session odmítnutá při startu zruší token taky', () async {
    tokens.isExpiringSoon = true;
    server.rejectsTokens = true;

    await startApp();

    await expectRevoked();
    expect(tokens.access, isNull);
  });
}
