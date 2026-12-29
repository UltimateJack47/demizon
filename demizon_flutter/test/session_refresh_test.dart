import 'dart:convert';
import 'dart:typed_data';

import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  String? access = 'old';
  bool cleared = false;

  @override
  bool isExpiringSoon = true;

  @override
  Future<void> initialize() async {}

  @override
  Future<String?> readAccessToken() async => access;

  @override
  Future<String?> readRefreshToken() async => cleared ? null : 'refresh';

  @override
  Future<String?> get login async => 'clen';

  @override
  Future<List<String>> get roles async => const [kLeaderRole];

  @override
  Future<int?> get memberId async => 7;

  @override
  Future<bool> get gcalConnected async => false;

  @override
  Future<void> saveTokens(TokenResponse response, String login) async {
    access = response.token;
    isExpiringSoon = false;
  }

  @override
  Future<void> clear() async {
    access = null;
    cleared = true;
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Server, který data pustí jen s tokenem `fresh`. Obnova tokenu končí podle [refreshStatus],
/// `null` = bez spojení.
class _Server implements HttpClientAdapter {
  int? refreshStatus;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    if (options.path != '/api/auth/refresh') {
      return _json(
        options.headers['Authorization'] == 'Bearer fresh' ? 200 : 401,
        const [],
      );
    }

    final status = refreshStatus;
    if (status == null) {
      throw DioException.connectionError(
        requestOptions: options,
        reason: 'offline',
      );
    }
    return _json(status, {
      'token': 'fresh',
      'refreshToken': 'refresh-2',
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

/// Regrese: každá chyba obnovy tokenu, i výpadek sítě, člena odhlásila.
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

  Future<AuthState> start() => container.read(authControllerProvider.future);

  AuthState current() => container.read(authControllerProvider).requireValue;

  for (final status in [null, 429, 502]) {
    final failure = status == null ? 'bez spojení' : 'odpověď $status';

    test('start appky, $failure: člen zůstane přihlášený s uloženými rolemi',
        () async {
      server.refreshStatus = status;

      final state = await start();

      expect(state, isA<Authenticated>());
      expect((state as Authenticated).canCreateEvents, isTrue);
      expect(tokens.cleared, isFalse);
    });

    test('request, $failure: skončí chybou, ale po návratu spojení projde',
        () async {
      tokens.isExpiringSoon = false;
      await start();
      tokens.isExpiringSoon = true;
      server.refreshStatus = status;
      final api = container.read(apiClientProvider);

      await expectLater(api.getUpcomingEvents(), throwsA(isA<DioException>()));
      await Future<void>.delayed(Duration.zero);
      expect(current(), isA<Authenticated>());
      expect(tokens.cleared, isFalse);

      server.refreshStatus = 200;
      expect(await api.getUpcomingEvents(), isEmpty);
    });
  }

  test('start appky, server token odmítl: odhlášení', () async {
    server.refreshStatus = 401;

    expect(await start(), isA<Unauthenticated>());
    expect(tokens.cleared, isTrue);
  });

  test('request, server token odmítl: odhlášení', () async {
    tokens.isExpiringSoon = false;
    await start();
    tokens.isExpiringSoon = true;
    server.refreshStatus = 401;

    await expectLater(
      container.read(apiClientProvider).getUpcomingEvents(),
      throwsA(isA<DioException>()),
    );
    await Future<void>.delayed(Duration.zero);

    expect(current(), isA<Unauthenticated>());
    expect(tokens.cleared, isTrue);
  });
}
