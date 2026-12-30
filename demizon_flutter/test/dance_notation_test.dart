import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:demizon/app.dart';
import 'package:demizon/core/auth/token_storage.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/notifications/push_notifications.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/router.dart';
import 'package:demizon/core/routes.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/features/dances/dance_detail_screen.dart';
import 'package:demizon/features/dances/dance_notation_screen.dart';
import 'package:demizon/features/dances/sheet_music_view.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:intl/date_symbol_data_local.dart';
import 'package:shared_preferences/shared_preferences.dart';
// Podvržená platforma: jde s `webview_flutter` a jeho veřejné API tyhle třídy nevyváží.
// ignore: depend_on_referenced_packages
import 'package:webview_flutter_platform_interface/webview_flutter_platform_interface.dart';

const _page = 'assets/sheet_music/index.html';
const _notation = 'X:1\nT:Žluťoučký kůň\nK:G\n"G"GABc|\n';

/// Úložiště v paměti: `flutter_secure_storage` potřebuje platformu.
class _Tokens implements TokenStorage {
  @override
  bool get isExpiringSoon => false;

  @override
  Future<void> initialize() async {}

  @override
  Future<String?> readAccessToken() async => 'access';

  @override
  Future<String?> readRefreshToken() async => 'refresh';

  @override
  Future<String?> get login async => 'clen';

  @override
  Future<List<String>> get roles async => const [];

  @override
  Future<int?> get memberId async => 7;

  @override
  Future<bool> get gcalConnected async => false;

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

class _Server implements HttpClientAdapter {
  bool offline = false;
  final requests = <String>[];
  final notations = <int, String?>{5: _notation, 6: 'X:1\nK:C\nCDE|', 7: null, 8: ' \n'};

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    requests.add('${options.method} ${options.path}');
    if (offline) throw DioException.connectionError(requestOptions: options, reason: 'offline');
    if (options.path.endsWith('/unread-count')) return _json(200, {'count': 0});
    final match = RegExp(r'^/api/dances/(\d+)$').firstMatch(options.path);
    if (match == null) return _json(200, const <Object>[]);

    final id = int.parse(match.group(1)!);
    if (!notations.containsKey(id)) return _json(404, null);
    return _json(200, {
      'id': id,
      'name': 'Verbuňk $id',
      'videos': const <Object>[],
      'notation': notations[id],
    });
  }

  static ResponseBody _json(int status, Object? body) => ResponseBody.fromString(
        jsonEncode(body),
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

class _WebViews extends WebViewPlatform {
  final opened = <_WebView>[];

  /// Odpověď stránky na `showNotation`, dostane pořadí volání.
  FutureOr<Object> Function(int call) answer = (_) => true;
  void Function(_Navigation navigation) onLoad = (navigation) => navigation.pageFinished('file:///$_page');

  @override
  PlatformWebViewController createPlatformWebViewController(PlatformWebViewControllerCreationParams params) {
    final view = _WebView(params, this);
    opened.add(view);
    return view;
  }

  @override
  PlatformNavigationDelegate createPlatformNavigationDelegate(PlatformNavigationDelegateCreationParams params) =>
      _Navigation(params);

  @override
  PlatformWebViewWidget createPlatformWebViewWidget(PlatformWebViewWidgetCreationParams params) =>
      _WebViewWidget(params);
}

/// Co tu není, na skutečném WebView nikdo nevolá: výchozí implementace vyhodí `UnimplementedError`.
/// Mimo jiné `enableZoom`, takže přiblížení zůstává zapnuté.
class _WebView extends PlatformWebViewController {
  _WebView(super.params, this.platform) : super.implementation();

  final _WebViews platform;
  final scripts = <String>[];
  late _Navigation navigation;
  String? asset;
  Color? background;
  JavaScriptMode? mode;

  @override
  Future<void> setJavaScriptMode(JavaScriptMode javaScriptMode) async => mode = javaScriptMode;

  @override
  Future<void> setBackgroundColor(Color color) async => background = color;

  @override
  Future<void> setPlatformNavigationDelegate(PlatformNavigationDelegate handler) async =>
      navigation = handler as _Navigation;

  @override
  Future<void> loadFlutterAsset(String key) async {
    asset = key;
    platform.onLoad(navigation);
  }

  @override
  Future<Object> runJavaScriptReturningResult(String javaScript) async {
    scripts.add(javaScript);
    return platform.answer(scripts.length);
  }

  /// Text a posun, které stránka dostala. Literál čte stejně jako JavaScript.
  (String, int) shown(int call) {
    final match = RegExp(r'^showNotation\((".*"), (-?\d+)\)$').firstMatch(scripts[call])!;
    return (jsonDecode(match.group(1)!) as String, int.parse(match.group(2)!));
  }
}

class _Navigation extends PlatformNavigationDelegate {
  _Navigation(super.params) : super.implementation();

  late NavigationRequestCallback request;
  late PageEventCallback pageFinished;
  late WebResourceErrorCallback resourceError;

  @override
  Future<void> setOnNavigationRequest(NavigationRequestCallback onNavigationRequest) async =>
      request = onNavigationRequest;

  @override
  Future<void> setOnPageFinished(PageEventCallback onPageFinished) async => pageFinished = onPageFinished;

  @override
  Future<void> setOnWebResourceError(WebResourceErrorCallback onWebResourceError) async =>
      resourceError = onWebResourceError;
}

class _WebViewWidget extends PlatformWebViewWidget {
  _WebViewWidget(super.params) : super.implementation();

  @override
  Widget build(BuildContext context) => const SizedBox.expand(key: ValueKey('webview'));
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late _Server server;
  late _WebViews web;

  setUpAll(() async => initializeDateFormatting(czechLocale));
  setUp(() {
    SharedPreferences.setMockInitialValues({});
    server = _Server();
    WebViewPlatform.instance = web = _WebViews();
  });

  Future<void> settle(WidgetTester tester) async {
    await tester.pumpAndSettle();
    await tester.pump(const Duration(seconds: 1));
    await tester.pumpAndSettle();
  }

  /// Celá appka otevřená rovnou na cestě, jako z odkazu.
  Future<ProviderContainer> open(
    WidgetTester tester,
    String location, {
    Size size = const Size(400, 900),
    bool wait = true,
  }) async {
    tester.view.devicePixelRatio = 1;
    tester.view.physicalSize = size;
    addTearDown(tester.view.reset);
    final container = ProviderContainer(overrides: [
      tokenStorageProvider.overrideWithValue(_Tokens()),
      pushNotificationsProvider.overrideWithValue(_NoPush()),
    ]);
    addTearDown(container.dispose);
    container.read(dioProvider).httpClientAdapter = server;
    container.read(refreshDioProvider).httpClientAdapter = server;
    await tester.pumpWidget(UncontrolledProviderScope(container: container, child: const DemizonApp()));
    await settle(tester);
    container.read(routerProvider).go(location);
    if (wait) {
      await settle(tester);
    } else {
      // Kolečko se točí, dokud se noty nenakreslí, takže se na klid čekat nedá.
      for (var i = 0; i < 10; i++) {
        await tester.pump(const Duration(milliseconds: 100));
      }
    }
    return container;
  }

  Future<void> tap(WidgetTester tester, Finder finder) async {
    await tester.ensureVisible(finder);
    await tester.tap(finder);
    await settle(tester);
  }

  Finder button(String tooltip) =>
      find.ancestor(of: find.byTooltip(tooltip), matching: find.byType(IconButton));
  final up = find.byTooltip('O půltón výš');
  final down = find.byTooltip('O půltón níž');
  const failed = 'Noty se nepodařilo nakreslit.';

  group('M1 cesta k notám', () {
    test('noty se čtou podle kontraktu', () {
      Map<String, dynamic> json(Object? notation) =>
          {'id': 1, 'name': 'Verbuňk', 'videos': const <Object>[], 'notation': notation};

      expect(Dance.fromJson(json(_notation)).notation, _notation);
      expect(Dance.fromJson(json(null)).notation, isNull);
    });

    testWidgets('z detailu tance se otevřou a zpět vede na tanec', (tester) async {
      await open(tester, AppRoutes.danceDetailFor(5));
      expect(web.opened, isEmpty);

      await tap(tester, find.text('Noty'));
      expect(find.byType(DanceNotationScreen), findsOneWidget);
      expect(find.text('Verbuňk 5'), findsOneWidget);
      expect(find.byType(NavigationBar), findsNothing);
      expect(web.opened.single.asset, _page);
      expect(web.opened.single.shown(0), (_notation, 0));

      await tester.binding.handlePopRoute();
      await settle(tester);
      expect(find.byType(DanceNotationScreen), findsNothing);
      expect(find.byType(DanceDetailScreen), findsOneWidget);
      expect(find.byType(NavigationBar), findsOneWidget);
    });

    for (final id in [7, 8]) {
      testWidgets('tanec $id bez not položku nemá', (tester) async {
        await open(tester, AppRoutes.danceDetailFor(id));

        expect(find.text('Verbuňk $id'), findsOneWidget);
        expect(find.text('Noty'), findsNothing);
      });
    }

    testWidgets('přímo přes cestu, zpět vede na tanec', (tester) async {
      await open(tester, AppRoutes.danceNotationFor(5));
      expect(web.opened.single.shown(0), (_notation, 0));

      await tap(tester, find.byType(BackButton));
      expect(find.byType(DanceDetailScreen), findsOneWidget);
    });

    testWidgets('přechod na noty jiného tance začne znovu', (tester) async {
      final container = await open(tester, AppRoutes.danceNotationFor(5));
      await tap(tester, up);
      expect(find.text('Transpozice +1'), findsOneWidget);

      container.read(routerProvider).go(AppRoutes.danceNotationFor(6));
      await settle(tester);

      expect(find.text('Verbuňk 6'), findsOneWidget);
      expect(find.text('Původní tónina'), findsOneWidget);
      expect(web.opened.last.shown(0), (server.notations[6]!, 0));
    });
  });

  group('M2 kreslení', () {
    /// Obě kopie drží git, konce řádků se liší jen podle nastavení na daném stroji.
    String file(String path) => File(path).readAsStringSync().replaceAll('\r\n', '\n');

    for (final name in ['abcjs-basic-min.js', 'LICENSE']) {
      test('$name je stejný jako na webu', () {
        expect(
          file('assets/sheet_music/abcjs/$name') == file('../Demizon.Mvc/wwwroot/js/vendor/abcjs/$name'),
          isTrue,
          reason: 'Knihovnu vyměňte na webu i v appce.',
        );
      });
    }

    test('stránka i knihovna jsou v balíčku appky', () async {
      for (final name in ['index.html', 'sheet-music.js', 'abcjs/abcjs-basic-min.js', 'abcjs/LICENSE']) {
        expect((await rootBundle.load('assets/sheet_music/$name')).lengthInBytes, greaterThan(0));
      }
    });

    testWidgets('po otočení zůstane stejná stránka na celou šířku', (tester) async {
      await open(tester, AppRoutes.danceNotationFor(5));
      expect(tester.getSize(find.byKey(const ValueKey('webview'))).width, 400);

      tester.view.physicalSize = const Size(900, 400);
      await settle(tester);

      final sheet = tester.getSize(find.byKey(const ValueKey('webview')));
      expect(sheet.width, 900);
      expect(sheet.height, greaterThan(300));
      expect(web.opened, hasLength(1));
      expect(tester.takeException(), isNull);
    });

    testWidgets('na úzkém displeji s velkým písmem se lišta vejde', (tester) async {
      tester.platformDispatcher.textScaleFactorTestValue = 2;
      addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
      await open(tester, AppRoutes.danceNotationFor(5), size: const Size(320, 640));

      expect(tester.takeException(), isNull);
      expect(tester.getTopRight(up).dx, lessThanOrEqualTo(320));
    });
  });

  group('M3 transpozice', () {
    testWidgets('po půltónech od −12 do +12, neukládá se', (tester) async {
      final container = await open(tester, AppRoutes.danceNotationFor(5));
      expect(find.text('Původní tónina'), findsOneWidget);

      for (var i = 0; i < 12; i++) {
        await tap(tester, up);
      }
      expect(find.text('Transpozice +12'), findsOneWidget);
      expect(tester.widget<IconButton>(button('O půltón výš')).onPressed, isNull);
      expect(web.opened.single.shown(12), (_notation, 12));

      for (var i = 0; i < 24; i++) {
        await tap(tester, down);
      }
      expect(find.text('Transpozice −12'), findsOneWidget);
      expect(tester.widget<IconButton>(button('O půltón níž')).onPressed, isNull);
      expect(web.opened.single.scripts, hasLength(37));
      expect(web.opened.single.shown(36), (_notation, -12));

      container.read(routerProvider).go(AppRoutes.dances);
      await settle(tester);
      container.read(routerProvider).go(AppRoutes.danceNotationFor(5));
      await settle(tester);
      expect(find.text('Původní tónina'), findsOneWidget);
      expect(server.requests.where((r) => !r.startsWith('GET')), isEmpty);
    });

    testWidgets('rychlé klepání nakreslí až poslední posun', (tester) async {
      final second = Completer<Object>();
      web.answer = (call) => call == 2 ? second.future : true;
      await open(tester, AppRoutes.danceNotationFor(5));

      for (var i = 0; i < 4; i++) {
        await tap(tester, up);
      }
      expect(web.opened.single.scripts, hasLength(2));
      second.complete(true);
      await settle(tester);

      expect(web.opened.single.scripts, hasLength(3));
      expect(web.opened.single.shown(2), (_notation, 4));
    });
  });

  group('M4 text je jen data', () {
    test('literál nejde ukončit a čte se zpátky beze změny', () {
      const text = 'X:1\nT:"\'); alert(1); (\'\\ </script><img src=x onerror=alert(1)>\u2028\u2029\r\n\\u003c ž 🎻';

      final literal = javaScriptLiteral(text);

      expect(literal, isNot(matches(RegExp('[<\u2028\u2029\r\n]'))));
      expect(jsonDecode(literal), text);
    });

    testWidgets('do stránky jde jen literál', (tester) async {
      server.notations[5] = 'X:1\nT:</script>"); alert(1); ("\u2028';
      await open(tester, AppRoutes.danceNotationFor(5));

      expect(web.opened.single.shown(0), (server.notations[5]!, 0));
      expect(web.opened.single.scripts.single, isNot(contains('</script>')));
      expect(web.opened.single.scripts.single, isNot(contains('\u2028')));
    });

    testWidgets('pryč z přibalené stránky se odejít nedá', (tester) async {
      await open(tester, AppRoutes.danceNotationFor(5));
      Future<NavigationDecision> decide(String url) async =>
          web.opened.single.navigation.request(NavigationRequest(url: url, isMainFrame: true));

      for (final url in [
        'file:///android_asset/flutter_assets/$_page',
        'file:///private/var/Demizon.app/Frameworks/App.framework/flutter_assets/$_page',
      ]) {
        expect(await decide(url), NavigationDecision.navigate, reason: url);
      }
      for (final url in [
        'https://evil.example/',
        'https://evil.example/flutter_assets/$_page',
        'http://evil.example/#/flutter_assets/$_page',
        'file:///data/data/com.demizon.administrace/shared_prefs/a.xml',
        'javascript:alert(1)',
        'data:text/html,x',
        'intent://x#Intent;end',
        'about:blank',
        '::',
      ]) {
        expect(await decide(url), NavigationDecision.prevent, reason: url);
      }
    });
  });

  group('M5 když noty nejsou vidět', () {
    testWidgets('dokud se kreslí, točí se kolečko', (tester) async {
      final result = Completer<Object>();
      web.answer = (_) => result.future;
      await open(tester, AppRoutes.danceNotationFor(5), wait: false);
      expect(find.byType(CircularProgressIndicator), findsOneWidget);

      result.complete(true);
      await settle(tester);
      expect(find.byType(CircularProgressIndicator), findsNothing);
      expect(find.text(failed), findsNothing);
    });

    for (final (name, answer) in <(String, Object Function(int))>[
      ('stránka nic nenakreslila', (_) => false),
      ('stránka vrátila null', (_) => 'null'),
      ('skript spadl', (_) => throw PlatformException(code: 'js')),
    ]) {
      testWidgets(name, (tester) async {
        web.answer = answer;
        await open(tester, AppRoutes.danceNotationFor(5));

        expect(find.text(failed), findsOneWidget);
        expect(tester.takeException(), isNull);
      });
    }

    testWidgets('iOS vrací pravdu jako jedničku', (tester) async {
      web.answer = (_) => 1;
      await open(tester, AppRoutes.danceNotationFor(5));

      expect(find.text(failed), findsNothing);
      expect(find.byType(CircularProgressIndicator), findsNothing);
    });

    for (final (isMainFrame, message) in [(true, findsOneWidget), (false, findsNothing)]) {
      testWidgets('chyba načtení, hlavní rámec: $isMainFrame', (tester) async {
        web.onLoad = (navigation) {
          if (!isMainFrame) navigation.pageFinished('file:///$_page');
          navigation.resourceError(WebResourceError(
            errorCode: -1,
            description: 'net::ERR_FAILED',
            isForMainFrame: isMainFrame,
          ));
        };
        await open(tester, AppRoutes.danceNotationFor(5));

        expect(find.text(failed), message);
      });
    }

    testWidgets('stránka v appce chybí', (tester) async {
      web.onLoad = (_) => throw ArgumentError('Asset not found');
      await open(tester, AppRoutes.danceNotationFor(5));

      expect(find.text(failed), findsOneWidget);
      expect(tester.takeException(), isNull);
    });

    testWidgets('tanec bez not to řekne a netransponuje', (tester) async {
      await open(tester, AppRoutes.danceNotationFor(7));

      expect(find.text('Noty zatím nejsou.'), findsOneWidget);
      expect(up, findsNothing);
      expect(web.opened, isEmpty);
    });

    testWidgets('neexistující tanec', (tester) async {
      await open(tester, AppRoutes.danceNotationFor(404));

      expect(find.text('Tanec neexistuje.'), findsOneWidget);
      expect(find.text('Zkusit znovu'), findsNothing);
      expect(up, findsNothing);
    });

    testWidgets('bez spojení to jde zkusit znovu', (tester) async {
      server.offline = true;
      await open(tester, AppRoutes.danceNotationFor(5));
      expect(find.text('Nepodařilo se spojit se serverem.'), findsOneWidget);

      server.offline = false;
      await tap(tester, find.text('Zkusit znovu'));

      expect(web.opened.single.shown(0), (_notation, 0));
      expect(find.text('Zkusit znovu'), findsNothing);
    });

    for (final (brightness, palette, page) in [
      (Brightness.light, DemizonPalette.light, DemizonColors.pageBackground),
      (Brightness.dark, DemizonPalette.dark, DemizonColors.pageBackgroundDark),
    ]) {
      testWidgets('${brightness.name}: papír je bílý, okolí podle režimu', (tester) async {
        tester.platformDispatcher.platformBrightnessTestValue = brightness;
        addTearDown(tester.platformDispatcher.clearPlatformBrightnessTestValue);
        await open(tester, AppRoutes.danceNotationFor(5));

        expect(web.opened.single.background, Colors.white);
        expect(tester.widget<Text>(find.text('Verbuňk 5')).style!.color, palette.textPrimary);
        expect(tester.widget<Text>(find.text('Původní tónina')).style!.color, palette.textPrimary);
        expect(Theme.of(tester.element(find.text('Verbuňk 5'))).scaffoldBackgroundColor, page);
      });
    }
  });
}
