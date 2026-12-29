import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';

import 'package:demizon/api/api_client.dart';
import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/features/profile/change_password_screen.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  String? access = 'access-1';
  String? refresh = 'refresh-1';

  @override
  bool isExpiringSoon = false;

  @override
  Future<void> initialize() async {}

  @override
  Future<String?> readAccessToken() async => access;

  @override
  Future<String?> readRefreshToken() async => refresh;

  @override
  Future<String?> get login async => 'clen';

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

  @override
  Future<void> clear() async {
    access = null;
    refresh = null;
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Server, na kterém platí vždy jen poslední vydaná dvojice tokenů.
class _Server implements HttpClientAdapter {
  int _issued = 1;
  final log = <String>[];

  /// Když je nastavené, změna hesla se na serveru provede hned, ale odpověď dorazí až po dokončení.
  Completer<void>? holdPasswordResponse;
  Completer<void>? holdRefreshResponse;

  /// Token datového requestu se ověří až po dokončení.
  Completer<void>? holdData;
  final passwordChanged = Completer<void>();
  final refreshed = Completer<void>();
  int passwordStatus = 200;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    log.add(options.path);

    if (options.path == '/api/auth/refresh') {
      final token = (options.data as Map<String, dynamic>)['refreshToken'];
      if (token != 'refresh-$_issued') return _json(401, const {});
      final response = _issue();
      if (!refreshed.isCompleted) refreshed.complete();
      await holdRefreshResponse?.future;
      return response;
    }

    if (options.path != changePasswordPath) await holdData?.future;

    if (options.headers['Authorization'] != 'Bearer access-$_issued') {
      return _json(401, const {});
    }

    if (options.path == changePasswordPath) {
      if (passwordStatus != 200) return _json(passwordStatus, const {});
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

  testWidgets('heslo pod 8 znaků se na server nepošle', (tester) async {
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
    await tester.enterText(fields.at(1), '1234567');
    await tester.enterText(fields.at(2), '1234567');
    await tester.tap(find.byType(FilledButton));
    await tester.pump();

    expect(
      find.text('Nové heslo musí mít alespoň 8 znaků.'),
      findsOneWidget,
    );
    expect(server.log, isEmpty);
  });
}
