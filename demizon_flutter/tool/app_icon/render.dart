import 'dart:io';

/// Vyrobí z `appicon.svg` ikony a obrázky úvodní obrazovky pro Android a iOS.
///
/// Spouští se ručně ze složky `demizon_flutter`, výsledky se commitují:
///
///     dart run tool/app_icon/render.dart <chromium>
///
/// `<chromium>` je prohlížeč, který si stahuje Playwright, na Windows
/// `%LOCALAPPDATA%/ms-playwright/chromium_headless_shell-*/chrome-win/headless_shell.exe`.
///
/// Barvy, které se liší ve světlém a tmavém režimu, na Androidu do obrázků nepatří: logo je jen
/// průhledná kresba a obarví ho `res/values*/colors.xml`.
const _androidRes = 'android/app/src/main/res';
const _iosAssets = 'ios/Runner/Assets.xcassets';

const _densities = {'mdpi': 1.0, 'hdpi': 1.5, 'xhdpi': 2.0, 'xxhdpi': 3.0, 'xxxhdpi': 4.0};

/// Plátno z MAUI má kolem kresby okraj přesně pro adaptivní ikonu: kresba se vejde do kruhu
/// o průměru 66 ze 108 dp, který žádná maska neořízne. Pro úvodní obrazovku Androidu 12
/// (kruh 192 z 288 dp) stačí taky.
const _paddedCanvas = '-40 -40 230 230';

/// Těsnější výřez se stejným středem jako kresba, pro ikony bez masky.
const _tightCanvas = '-4.3 -5.8 160 160';

/// Stejné jako `launch_logo` v `values-night/colors.xml`. iOS obrázek obarvit neumí.
const _darkLogo = '#FBF6EE';

late final String _chromium;
late final String _svg;
late final Directory _temp;

Future<void> main(List<String> args) async {
  if (args.length != 1) {
    stderr.writeln('Použití: dart run tool/app_icon/render.dart <chromium>');
    exitCode = 64;
    return;
  }
  _chromium = args.single;
  _svg = File('tool/app_icon/appicon.svg').readAsStringSync();
  _temp = Directory.systemTemp.createTempSync('app_icon');
  try {
    await _renderAndroid();
    await _renderIos();
  } finally {
    _temp.deleteSync(recursive: true);
  }
}

Future<void> _renderAndroid() async {
  for (final MapEntry(key: density, value: scale) in _densities.entries) {
    await _render('$_androidRes/mipmap-$density/ic_launcher_foreground.png', (108 * scale).round(), _paddedCanvas);
    await _render('$_androidRes/drawable-$density/launch_logo.png', (288 * scale).round(), _paddedCanvas);
    // Android 7 adaptivní ikony neumí, kruh si musí nést obrázek sám.
    await _render('$_androidRes/mipmap-$density/ic_launcher.png', (48 * scale).round(), _tightCanvas, circle: true);
  }
}

Future<void> _renderIos() async {
  // Velikosti určuje Contents.json, ten zůstal z šablony Flutteru.
  final icon = RegExp(r'Icon-App-([\d.]+)x[\d.]+@(\d)x\.png');
  final contents = File('$_iosAssets/AppIcon.appiconset/Contents.json').readAsStringSync();
  for (final name in icon.allMatches(contents).map((m) => m[0]!).toSet()) {
    final match = icon.firstMatch(name)!;
    final size = (double.parse(match[1]!) * int.parse(match[2]!)).round();
    // App Store ikonu s průhledností odmítne.
    await _render('$_iosAssets/AppIcon.appiconset/$name', size, _tightCanvas, background: '#FFFFFF');
  }

  for (final (scale, suffix) in [(1, ''), (2, '@2x'), (3, '@3x')]) {
    const folder = '$_iosAssets/LaunchImage.imageset';
    await _render('$folder/LaunchImage$suffix.png', 288 * scale, _paddedCanvas);
    await _render('$folder/LaunchImageDark$suffix.png', 288 * scale, _paddedCanvas, color: _darkLogo);
  }
}

Future<void> _render(
  String path,
  int size,
  String canvas, {
  String color = '#000000',
  String? background,
  bool circle = false,
}) async {
  final svg = _svg
      .substring(_svg.indexOf('<svg'))
      .replaceFirst(RegExp(r'width="\d+" height="\d+" viewBox="[^"]+"'), 'width="$size" height="$size" viewBox="$canvas"')
      .replaceFirst('fill="#000000"', 'fill="$color"');
  // Kruh má průměr 44 ze 48 dp podle předlohy ikon Androidu.
  final plate = circle
      ? '<div style="position:absolute;inset:4.1667%;border-radius:50%;background:#FFFFFF"></div>'
      : '';
  final page = File('${_temp.path}/icon.html')
    ..writeAsStringSync('<!DOCTYPE html><style>html,body{margin:0;background:${background ?? 'transparent'}}'
        'svg{position:absolute;inset:0}</style>$plate$svg');

  final output = File(path)..parent.createSync(recursive: true);
  final result = await Process.run(_chromium, [
    '--headless',
    '--hide-scrollbars',
    '--force-device-scale-factor=1',
    '--window-size=$size,$size',
    if (background == null) '--default-background-color=00000000',
    '--screenshot=${output.absolute.path}',
    page.uri.toString(),
  ]);
  if (result.exitCode != 0) throw ProcessException(_chromium, const [], '${result.stderr}', result.exitCode);
  stdout.writeln('$path ($size px)');
}
