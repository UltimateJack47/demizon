/// Kus textu; [link] je vyplněný jen u klikací adresy.
typedef TextPart = ({String text, Uri? link});

final _address = RegExp(r'\bhttps?://[^\s<>"„“”]+', caseSensitive: false);
const _trailing = '.,;:!?…\'’»)]}';

/// Jediné místo, které rozhoduje, co je v prostém textu odkaz. Web má stejné pravidlo:
///
/// - jen `http://` a `https://`, adresa končí mezerou, uvozovkou nebo `<` `>`,
/// - interpunkce a závorky na konci k ní nepatří. Výjimka je `)`, která má v adrese
///   svou otevírací (`…/Verbuňk_(tanec)`).
List<TextPart> splitLinks(String text) {
  final parts = <TextPart>[];
  var end = 0;
  for (final match in _address.allMatches(text)) {
    final address = _trimEnd(match[0]!);
    final uri = Uri.tryParse(address);
    if (uri == null || uri.host.isEmpty) continue;

    if (match.start > end) parts.add((text: text.substring(end, match.start), link: null));
    parts.add((text: address, link: uri));
    end = match.start + address.length;
  }
  if (end < text.length) parts.add((text: text.substring(end), link: null));
  return parts;
}

String _trimEnd(String address) {
  var result = address;
  while (result.isNotEmpty && _trailing.contains(result[result.length - 1])) {
    if (result.endsWith(')') && ')'.allMatches(result).length <= '('.allMatches(result).length) break;
    result = result.substring(0, result.length - 1);
  }
  return result;
}
