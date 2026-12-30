import 'dart:async';
import 'dart:convert';

import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/notifications/device_registration.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  String? access = 'access-1';
  String? refresh = 'refresh-1';

  /// Ukládání se zastaví mezi zápisem access a refresh tokenu.
  Completer<void>? holdSave;
  final saving = Completer<void>();

  @override
  bool isExpiringSoon = false;

  @override
  Future<void> initialize() async {}

  @override
  Future<String?> readAccessToken() async => access;

  @override
  Future<String?> readRefreshToken() async => refresh;

  @override
  Future<String?> get login async => access == null ? null : 'clen';

  @override
  Future<List<String>> get roles async => const [];

  @override
  Future<int?> get memberId async => 7;

  @override
  Future<bool> get gcalConnected async => false;

  @override
  Future<void> saveTokens(TokenResponse response, String login) async {
    access = response.token;
    if (!saving.isCompleted) saving.complete();
    await holdSave?.future;
    refresh = response.refreshToken;
    isExpiringSoon = false;
  }

  @override
  Future<void> clear() async {
    access = null;
    refresh = null;
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Server, který si pamatuje platné refresh tokeny.
class _Server implements HttpClientAdapter {
  final valid = {'refresh-1'};
  bool offline = false;

  /// Odpověď na odhlášení dorazí až po dokončení.
  Completer<void>? holdLogout;

  /// Obnova se na serveru provede hned, ale odpověď dorazí až po dokončení.
  Completer<void>? holdRefresh;
  final refreshed = Completer<void>();

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    if (offline) {
      throw DioException.connectionError(
        requestOptions: options,
        reason: 'offline',
      );
    }

    if (options.path == '/api/auth/logout') {
      valid.remove((options.data as Map<String, dynamic>)['refreshToken']);
      await holdLogout?.future;
      return ResponseBody.fromString('', 204);
    }

    if (options.path == '/api/auth/refresh') {
      valid
        ..remove((options.data as Map<String, dynamic>)['refreshToken'])
        ..add('refresh-2');
      refreshed.complete();
      await holdRefresh?.future;
      return _json({
        'token': 'access-2',
        'refreshToken': 'refresh-2',
        'expiresIn': 3600,
        'roles': <String>[],
        'memberId': 7,
      });
    }

    return _json(const []);
  }

  static ResponseBody _json(Object body) => ResponseBody.fromString(
        jsonEncode(body),
        200,
        headers: {
          Headers.contentTypeHeader: [Headers.jsonContentType],
        },
      );

  @override
  void close({bool force = false}) {}
}

void main() {
  late _Tokens tokens;
  late _Server server;
  late ProviderContainer container;

  setUp(() async {
    SharedPreferences.setMockInitialValues({});
    tokens = _Tokens();
    server = _Server();
    container = ProviderContainer(
      overrides: [tokenStorageProvider.overrideWithValue(tokens)],
    );
    container.read(dioProvider).httpClientAdapter = server;
    container.read(refreshDioProvider).httpClientAdapter = server;
    await container.read(authControllerProvider.future);
  });

  tearDown(() => container.dispose());

  Future<void> logout() =>
      container.read(authControllerProvider.notifier).logout();

  /// Request, který si vynutí obnovu tokenu a po odhlášení nesmí projít.
  Future<void> requestThatRefreshes() {
    tokens.isExpiringSoon = true;
    return expectLater(
      container.read(apiClientProvider).getUpcomingEvents(),
      throwsA(isA<DioException>()),
    );
  }

  void expectSignedOut() {
    expect(
      container.read(authControllerProvider).requireValue,
      isA<Unauthenticated>(),
    );
    expect(tokens.access, isNull);
    expect(tokens.refresh, isNull);
  }

  test('odhlášení zruší refresh token i na serveru', () async {
    await logout();

    expectSignedOut();
    expect(server.valid, isEmpty);
  });

  test('bez připojení se člen odhlásí taky a selhání je v logu', () async {
    final logged = <String?>[];
    final original = debugPrint;
    debugPrint = (message, {wrapWidth}) => logged.add(message);
    addTearDown(() => debugPrint = original);
    server.offline = true;

    await logout();

    expectSignedOut();
    expect(logged.single, contains('nepodařilo zrušit'));
  });

  test('bez Firebase si odhlášení nic nepoznamená', () async {
    await logout();
    await pumpEventQueue();

    expectSignedOut();
    final prefs = await SharedPreferences.getInstance();
    expect(prefs.getBool(kRevokeDeviceTokenPrefKey), isNull);
  });

  test('na odpověď serveru se nečeká', () async {
    server.holdLogout = Completer<void>();

    final finished = logout();
    await pumpEventQueue();

    expect(server.valid, isEmpty);
    expectSignedOut();
    server.holdLogout!.complete();
    await finished;
  });

  test('token, který vydala obnova rozběhlá před odhlášením, se zruší taky',
      () async {
    server.holdRefresh = Completer<void>();
    final request = requestThatRefreshes();
    await server.refreshed.future;

    await logout();
    server.holdRefresh!.complete();
    await request;
    await pumpEventQueue();

    expectSignedOut();
    expect(server.valid, isEmpty);
  });

  test('odhlášení uprostřed ukládání obnovených tokenů po sobě nic nenechá',
      () async {
    tokens.holdSave = Completer<void>();
    final request = requestThatRefreshes();
    await tokens.saving.future;

    final finished = logout();
    await pumpEventQueue();
    tokens.holdSave!.complete();
    await finished;
    await request;
    await pumpEventQueue();

    expectSignedOut();
    expect(server.valid, isEmpty);
  });
}
