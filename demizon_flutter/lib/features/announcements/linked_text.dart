import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';
import 'package:url_launcher/url_launcher.dart';

import 'package:demizon/core/text_links.dart';
import 'package:demizon/core/theme.dart';

/// Prostý text s odstavci, adresy podle [splitLinks] se otevřou v prohlížeči.
class LinkedText extends StatefulWidget {
  const LinkedText(this.text, {super.key});

  final String text;

  @override
  State<LinkedText> createState() => _LinkedTextState();
}

class _LinkedTextState extends State<LinkedText> {
  final _recognizers = <TapGestureRecognizer>[];
  late List<TextPart> _parts;

  @override
  void initState() {
    super.initState();
    _split();
  }

  @override
  void didUpdateWidget(LinkedText oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.text != widget.text) _split();
  }

  @override
  void dispose() {
    _disposeRecognizers();
    super.dispose();
  }

  void _split() {
    _disposeRecognizers();
    _parts = splitLinks(widget.text);
    for (final part in _parts) {
      final link = part.link;
      if (link != null) _recognizers.add(TapGestureRecognizer()..onTap = () => _open(link));
    }
  }

  void _disposeRecognizers() {
    for (final recognizer in _recognizers) {
      recognizer.dispose();
    }
    _recognizers.clear();
  }

  Future<void> _open(Uri link) async {
    var isOpened = false;
    try {
      isOpened = await launchUrl(link, mode: LaunchMode.externalApplication);
    } catch (e) {
      debugPrint('Odkaz $link se nepodařilo otevřít: $e');
    }
    if (isOpened || !mounted) return;
    ScaffoldMessenger.of(context)
        .showSnackBar(const SnackBar(content: Text('Odkaz se nepodařilo otevřít.')));
  }

  @override
  Widget build(BuildContext context) {
    final palette = context.palette;
    final recognizers = _recognizers.iterator;
    return Text.rich(
      TextSpan(
        style: TextStyle(fontSize: 16, height: 1.4, color: palette.textPrimary),
        children: [
          for (final part in _parts)
            if (part.link == null)
              TextSpan(text: part.text)
            else
              TextSpan(
                text: part.text,
                style: TextStyle(
                  color: palette.accentText,
                  decoration: TextDecoration.underline,
                  decorationColor: palette.accentText,
                ),
                recognizer: (recognizers..moveNext()).current,
              ),
        ],
      ),
    );
  }
}
