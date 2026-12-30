import 'dart:async';
import 'dart:convert';

import 'package:demizon/core/theme.dart';
import 'package:flutter/material.dart';
import 'package:webview_flutter/webview_flutter.dart';

const _page = 'assets/sheet_music/index.html';

/// Text jako literál pro JavaScript. Samotný JSON nestačí: U+2028 a U+2029 ve starším WebView ukončí řádek
/// a `</script>` by ukončilo skript, kdyby se kód někdy vkládal do HTML.
@visibleForTesting
String javaScriptLiteral(String text) => jsonEncode(text)
    .replaceAll('<', r'\u003c')
    .replaceAll('\u2028', r'\u2028')
    .replaceAll('\u2029', r'\u2029');

/// Noty kreslené knihovnou abcjs v přibalené stránce. Protějšek `SheetMusic.razor` na webu.
class SheetMusicView extends StatefulWidget {
  const SheetMusicView({super.key, required this.notation, this.transpose = 0});

  final String notation;

  /// Posun v půltónech, platí jen pro obraz.
  final int transpose;

  @override
  State<SheetMusicView> createState() => _SheetMusicViewState();
}

enum _Status { loading, drawn, failed }

class _SheetMusicViewState extends State<SheetMusicView> {
  final _controller = WebViewController();
  bool _pageLoaded = false;
  bool _isDrawing = false;
  _Status _status = _Status.loading;

  @override
  void initState() {
    super.initState();
    unawaited(_open());
  }

  @override
  void didUpdateWidget(SheetMusicView oldWidget) {
    super.didUpdateWidget(oldWidget);
    unawaited(_draw());
  }

  Future<void> _open() async {
    try {
      await _controller.setJavaScriptMode(JavaScriptMode.unrestricted);
      await _controller.setBackgroundColor(Colors.white);
      await _controller.setNavigationDelegate(
        NavigationDelegate(
          onNavigationRequest: (request) =>
              _isBundledPage(request.url) ? NavigationDecision.navigate : NavigationDecision.prevent,
          onPageFinished: (_) {
            _pageLoaded = true;
            unawaited(_draw());
          },
          onWebResourceError: (error) {
            if (error.isForMainFrame ?? true) _setStatus(_Status.failed);
          },
        ),
      );
      await _controller.loadFlutterAsset(_page);
    } catch (e) {
      debugPrint('Stránka s notami se neotevřela: $e');
      _setStatus(_Status.failed);
    }
  }

  /// iOS se ptá i na první načtení, takže přibalená stránka projít musí.
  static bool _isBundledPage(String url) {
    final uri = Uri.tryParse(url);
    return uri != null && uri.isScheme('file') && uri.path.endsWith('/flutter_assets/$_page');
  }

  /// Dlouhý zápis se kreslí i několik sekund. Co se mezitím změní, nakreslí se jednou na konci.
  Future<void> _draw() async {
    if (!_pageLoaded || _isDrawing) return;
    _isDrawing = true;
    (String, int)? shown;
    var isDrawn = false;
    while (mounted && shown != (widget.notation, widget.transpose)) {
      shown = (widget.notation, widget.transpose);
      isDrawn = await _show(widget.notation, widget.transpose);
    }
    _isDrawing = false;
    _setStatus(isDrawn ? _Status.drawn : _Status.failed);
  }

  Future<bool> _show(String notation, int transpose) async {
    try {
      final result = await _controller.runJavaScriptReturningResult(
        'showNotation(${javaScriptLiteral(notation)}, $transpose)',
      );
      // iOS vrací pravdivostní hodnotu jako číslo.
      return result == true || result == 1;
    } catch (e) {
      debugPrint('Noty se nenakreslily: $e');
      return false;
    }
  }

  void _setStatus(_Status status) {
    if (mounted && status != _status) setState(() => _status = status);
  }

  @override
  Widget build(BuildContext context) {
    return Stack(
      fit: StackFit.expand,
      children: [
        WebViewWidget(controller: _controller),
        if (_status != _Status.drawn)
          ColoredBox(
            color: Theme.of(context).scaffoldBackgroundColor,
            child: Center(
              child: _status == _Status.loading
                  ? const CircularProgressIndicator()
                  : const Padding(
                      padding: EdgeInsets.all(20),
                      child: Text(
                        'Noty se nepodařilo nakreslit.',
                        style: TextStyle(color: DemizonColors.error),
                      ),
                    ),
            ),
          ),
      ],
    );
  }
}
