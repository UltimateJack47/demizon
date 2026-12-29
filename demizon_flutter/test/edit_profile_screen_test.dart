import 'package:demizon/api/api_client.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/features/profile/edit_profile_screen.dart';
import 'package:demizon/models/models.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';

class _Api implements ApiClient {
  bool profileFails = false;
  UpdateProfileRequest? updated;

  @override
  Future<MemberProfile> getMyProfile() async {
    if (profileFails) throw DioException(requestOptions: RequestOptions());
    return const MemberProfile(
      id: 1,
      name: 'Jana',
      surname: 'Nováková',
      login: 'jana',
      email: 'jana@example.com',
      gender: 'Female',
    );
  }

  @override
  Future<void> updateMyProfile(UpdateProfileRequest request) async =>
      updated = request;

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

void main() {
  late _Api api;

  setUp(() => api = _Api());

  /// Formulář se po uložení zavírá, takže pod ním musí být obrazovka.
  Future<void> open(WidgetTester tester) async {
    final router = GoRouter(routes: [
      GoRoute(
        path: '/',
        builder: (_, _) => const Scaffold(body: Text('pod formulářem')),
        routes: [
          GoRoute(path: 'form', builder: (_, _) => const EditProfileScreen()),
        ],
      ),
    ]);
    addTearDown(router.dispose);
    await tester.pumpWidget(ProviderScope(
      overrides: [apiClientProvider.overrideWithValue(api)],
      child: MaterialApp.router(routerConfig: router),
    ));
    router.go('/form');
    await tester.pumpAndSettle();
  }

  /// Regrese: po chybě načtení stačilo dopsat jméno a uložení smazalo e-mail.
  testWidgets('nenačtený profil nejde uložit, potažení ho načte znovu', (tester) async {
    api.profileFails = true;
    await open(tester);

    expect(find.text('Nepodařilo se načíst profil.'), findsOneWidget);
    expect(find.byType(TextField), findsNothing);
    expect(find.text('Uložit'), findsNothing);

    Future<void> pull() async {
      await tester.fling(find.byType(ListView), const Offset(0, 400), 1000);
      await tester.pumpAndSettle();
    }

    await pull();
    expect(find.text('Nepodařilo se načíst profil.'), findsOneWidget);

    api.profileFails = false;
    await pull();
    expect(find.text('Nepodařilo se načíst profil.'), findsNothing);
    expect(find.widgetWithText(TextField, 'jana@example.com'), findsOneWidget);
  });

  testWidgets('uložení načteného profilu zachová e-mail', (tester) async {
    await open(tester);

    await tester.enterText(find.widgetWithText(TextField, 'Jana'), 'Eva');
    await tester.tap(find.text('Uložit'));
    await tester.pumpAndSettle();

    expect(api.updated!.name, 'Eva');
    expect(api.updated!.email, 'jana@example.com');
    expect(find.text('pod formulářem'), findsOneWidget);
  });
}
