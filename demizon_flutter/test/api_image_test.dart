import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';

import 'package:demizon/api/api_client.dart';
import 'package:demizon/core/api_config.dart';
import 'package:demizon/core/api_image.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/features/dances/dance_detail_screen.dart';
import 'package:demizon/features/gallery/photo_viewer_screen.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:retrofit/retrofit.dart' show HttpResponse;

/// Průhledné PNG 1×1.
final _png = base64Decode(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
);

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  _Tokens({required this.access, required this.isExpiringSoon});

  String access;

  @override
  bool isExpiringSoon;

  @override
  Future<String?> readAccessToken() async => access;

  @override
  Future<String?> readRefreshToken() async => 'refresh';

  @override
  Future<String?> get login async => 'clen';

  @override
  Future<void> saveTokens(TokenResponse response, String login) async {
    access = response.token;
    isExpiringSoon = false;
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

/// Server, který na fotku pustí jen s tokenem `fresh`.
class _Server implements HttpClientAdapter {
  final requests = <RequestOptions>[];

  List<Object?> get imageAuthorizations => requests
      .where((r) => r.uri.path.endsWith('/image'))
      .map((r) => r.headers['Authorization'])
      .toList();

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    // Kopie: interceptor při opakování přepisuje hlavičky téhož objektu.
    requests.add(options.copyWith(headers: Map.of(options.headers)));
    if (options.path == '/api/auth/refresh') {
      return ResponseBody.fromString(
        jsonEncode({
          'token': 'fresh',
          'refreshToken': 'refresh-2',
          'expiresIn': 3600,
          'roles': <String>[],
          'memberId': 7,
        }),
        200,
        headers: {
          Headers.contentTypeHeader: [Headers.jsonContentType],
        },
      );
    }
    return options.headers['Authorization'] == 'Bearer fresh'
        ? ResponseBody.fromBytes(_png, 200)
        : ResponseBody.fromBytes(const [], 401);
  }

  @override
  void close({bool force = false}) {}
}

class _PhotoApi implements ApiClient {
  final requested = <(int, String)>[];

  @override
  Future<Dance> getDance(int id) async =>
      Dance(id: id, name: 'Verbuňk', videos: const []);

  @override
  Future<List<GalleryPhoto>> getDancePhotos(int id) async =>
      const [GalleryPhoto(id: 42)];

  @override
  Future<List<DanceDocument>> getDanceDocuments(int id) async => const [];

  @override
  Future<HttpResponse<List<int>>> getFileImage(int id, String size) async {
    requested.add((id, size));
    throw DioException(requestOptions: RequestOptions(path: '/api/files/$id/image'));
  }

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

Future<ImageInfo> _load(ImageProvider image) {
  final result = Completer<ImageInfo>();
  image.resolve(ImageConfiguration.empty).addListener(
        ImageStreamListener(
          (info, _) => result.complete(info),
          onError: (error, _) => result.completeError(error),
        ),
      );
  return result.future;
}

/// Regrese: `Image.network` token neposílal, takže neveřejné fotky tance skončily na 404.
void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  setUp(() => PaintingBinding.instance.imageCache
    ..clear()
    ..clearLiveImages());

  group('ApiImage', () {
    late _Server server;

    ApiClient apiWith(_Tokens tokens) {
      final container = ProviderContainer(
        overrides: [tokenStorageProvider.overrideWithValue(tokens)],
      );
      addTearDown(container.dispose);
      server = _Server();
      container.read(dioProvider).httpClientAdapter = server;
      container.read(refreshDioProvider).httpClientAdapter = server;
      return container.read(apiClientProvider);
    }

    test('s prošlým tokenem ho nejdřív obnoví a fotku načte', () async {
      final api = apiWith(_Tokens(access: 'old', isExpiringSoon: true));

      final info = await _load(ApiImage(api, 42));

      expect(info.image.width, 1);
      expect(server.imageAuthorizations, ['Bearer fresh']);
    });

    test('po 401 token obnoví a fotku zopakuje', () async {
      final api = apiWith(_Tokens(access: 'revoked', isExpiringSoon: false));

      final info = await _load(ApiImage(api, 42, thumbnail: true));

      expect(info.image.width, 1);
      expect(server.imageAuthorizations, ['Bearer revoked', 'Bearer fresh']);
    });

    test('ptá se jen API, ve správné velikosti', () async {
      final api = apiWith(_Tokens(access: 'fresh', isExpiringSoon: false));

      await _load(ApiImage(api, 42));
      await _load(ApiImage(api, 42, thumbnail: true));

      expect(server.requests.map((r) => r.uri.toString()), [
        '${ApiConfig.baseUrl}/api/files/42/image?size=full',
        '${ApiConfig.baseUrl}/api/files/42/image?size=thumb',
      ]);
    });

    test('neúspěch nezůstane v cache', () async {
      final api = _PhotoApi();

      await expectLater(_load(ApiImage(api, 42)), throwsA(isA<DioException>()));
      await Future<void>.delayed(Duration.zero);
      await expectLater(_load(ApiImage(api, 42)), throwsA(isA<DioException>()));

      expect(api.requested, hasLength(2));
    });
  });

  group('obrazovky berou fotky přes API', () {
    late _PhotoApi api;

    setUp(() => api = _PhotoApi());

    Widget app(Widget home) => ProviderScope(
          overrides: [apiClientProvider.overrideWithValue(api)],
          child: MaterialApp(home: home),
        );

    testWidgets('detail tance náhled', (tester) async {
      await tester.pumpWidget(app(const DanceDetailScreen(danceId: 5)));
      await tester.pumpAndSettle();

      expect(api.requested, [(42, 'thumb')]);
      expect(find.byIcon(Icons.broken_image_outlined), findsOneWidget);
    });

    testWidgets('prohlížeč plnou velikost', (tester) async {
      await tester.pumpWidget(app(const PhotoViewerScreen(
        args: PhotoViewerArgs(photos: [GalleryPhoto(id: 42)], initialIndex: 0),
      )));
      await tester.pumpAndSettle();

      expect(api.requested, [(42, 'full')]);
      expect(find.byIcon(Icons.broken_image_outlined), findsOneWidget);
    });
  });
}
