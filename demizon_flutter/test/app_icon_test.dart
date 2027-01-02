import 'dart:convert';
import 'dart:io';

import 'package:demizon/core/theme.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

/// APK se při testech nestaví, tak ať rozejití ikon a úvodní obrazovky s aplikací chytí aspoň tohle.
/// Obrázky vyrábí `tool/app_icon/render.dart`.
const _res = 'android/app/src/main/res';
const _assets = 'ios/Runner/Assets.xcassets';

/// Šířka a výška z hlavičky PNG.
(int, int) _pngSize(String path) {
  final header = File(path).readAsBytesSync().buffer.asByteData();
  return (header.getUint32(16), header.getUint32(20));
}

String _hex(Color color) => '#${(color.toARGB32() & 0xFFFFFF).toRadixString(16).padLeft(6, '0').toUpperCase()}';

String? _androidColor(String folder, String name) =>
    RegExp('<color name="$name">(.*?)</color>').firstMatch(File('$_res/$folder/colors.xml').readAsStringSync())?[1];

List<Map<String, dynamic>> _contents(String set, String key) =>
    (jsonDecode(File('$_assets/$set/Contents.json').readAsStringSync())[key] as List).cast<Map<String, dynamic>>();

void main() {
  test('úvodní obrazovka má v obou režimech pozadí aplikace', () {
    expect(_androidColor('values', 'launch_background'), _hex(DemizonColors.pageBackground));
    expect(_androidColor('values-night', 'launch_background'), _hex(DemizonColors.pageBackgroundDark));

    final ios = [
      for (final entry in _contents('LaunchBackground.colorset', 'colors'))
        if (entry['color']['components'] case {'red': String r, 'green': String g, 'blue': String b})
          '#$r$g$b'.replaceAll('0x', ''),
    ];
    expect(ios, [_hex(DemizonColors.pageBackground), _hex(DemizonColors.pageBackgroundDark)]);
  });

  test('Android má všechny velikosti ikony i úvodní obrazovky', () {
    for (final (density, scale) in [('mdpi', 1.0), ('hdpi', 1.5), ('xhdpi', 2.0), ('xxhdpi', 3.0), ('xxxhdpi', 4.0)]) {
      for (final (file, dp) in [
        ('mipmap-$density/ic_launcher.png', 48),
        ('mipmap-$density/ic_launcher_foreground.png', 108),
        ('drawable-$density/launch_logo.png', 288),
      ]) {
        final size = (dp * scale).round();
        expect(_pngSize('$_res/$file'), (size, size), reason: file);
      }
    }
  });

  test('iOS má všechny obrázky, které vyjmenovává', () {
    for (final image in _contents('AppIcon.appiconset', 'images')) {
      final points = double.parse((image['size'] as String).split('x').first);
      final size = (points * int.parse((image['scale'] as String)[0])).round();
      expect(_pngSize('$_assets/AppIcon.appiconset/${image['filename']}'), (size, size), reason: '${image['filename']}');
    }
    final launch = _contents('LaunchImage.imageset', 'images');
    expect(launch, hasLength(6));
    for (final image in launch) {
      final size = 288 * int.parse((image['scale'] as String)[0]);
      expect(_pngSize('$_assets/LaunchImage.imageset/${image['filename']}'), (size, size), reason: '${image['filename']}');
    }
  });
}
