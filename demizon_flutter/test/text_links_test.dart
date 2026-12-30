import 'package:demizon/core/text_links.dart';
import 'package:flutter_test/flutter_test.dart';

List<String> _links(String text) => [
      for (final part in splitLinks(text))
        if (part.link != null) part.text,
    ];

/// Web má stejné pravidlo, změna tady patří i tam.
void main() {
  for (final (text, links) in [
    ('bez odkazu', <String>[]),
    ('https://demizon.cz', ['https://demizon.cz']),
    ('Přihláška: http://a.cz/x?y=1&z=2#c do pátku', ['http://a.cz/x?y=1&z=2#c']),
    ('HTTPS://A.cz', ['HTTPS://A.cz']),
    ('Koukni na https://a.cz/x.', ['https://a.cz/x']),
    ('Opravdu https://a.cz/x?!', ['https://a.cz/x']),
    ('(viz https://a.cz/x)', ['https://a.cz/x']),
    ('(viz https://a.cz/x).', ['https://a.cz/x']),
    ('[https://a.cz/x], „https://b.cz“', ['https://a.cz/x', 'https://b.cz']),
    ('https://cs.wikipedia.org/wiki/Verbuňk_(tanec)', ['https://cs.wikipedia.org/wiki/Verbuňk_(tanec)']),
    ('(https://cs.wikipedia.org/wiki/Verbuňk_(tanec))', ['https://cs.wikipedia.org/wiki/Verbuňk_(tanec)']),
    ('https://a.cz\nhttps://b.cz', ['https://a.cz', 'https://b.cz']),
    ('<a href="https://a.cz">x</a>', ['https://a.cz']),
    ('https:// a http://. nic', <String>[]),
    ('javascript:alert(1) ftp://a.cz mailto:a@b.cz www.a.cz tel:123 xhttps://a.cz', <String>[]),
  ]) {
    test('odkazy v „$text“', () {
      expect(_links(text), links);
      expect(splitLinks(text).map((p) => p.text).join(), text, reason: 'text se nesmí změnit');
    });
  }
}
