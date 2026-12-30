import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../features/announcements/announcement_detail_screen.dart';
import '../features/announcements/announcement_editor_screen.dart';
import '../features/announcements/announcement_providers.dart';
import '../features/announcements/announcements_screen.dart';
import '../features/attendance/all_members_attendance_screen.dart';
import '../features/attendance/attendance_controller.dart';
import '../features/attendance/attendance_screen.dart';
import '../features/attendance/attendance_stats_screen.dart';
import '../features/attendance/member_attendance_detail_controller.dart';
import '../features/attendance/member_attendance_detail_screen.dart';
import '../features/auth/login_screen.dart';
import '../features/costumes/costume_handover_screen.dart';
import '../features/costumes/costume_logic.dart';
import '../features/costumes/costume_store_screen.dart';
import '../features/costumes/costume_transfer_screen.dart';
import '../features/costumes/my_costumes_screen.dart';
import '../features/dances/dance_detail_screen.dart';
import '../features/dances/dance_notation_screen.dart';
import '../features/dances/dances_screen.dart';
import '../features/events/create_event_screen.dart';
import '../features/events/edit_event_screen.dart';
import '../features/events/event_detail_screen.dart';
import '../features/events/event_program_controller.dart';
import '../features/events/event_program_screen.dart';
import '../features/events/events_screen.dart';
import '../features/gallery/gallery_screen.dart';
import '../features/gallery/photo_viewer_screen.dart';
import '../features/profile/change_password_screen.dart';
import '../features/profile/edit_profile_screen.dart';
import '../features/profile/profile_screen.dart';
import '../features/shell/main_shell.dart';
import '../features/shell/splash_screen.dart';
import 'auth/auth_controller.dart';
import 'routes.dart';

final _rootKey = GlobalKey<NavigatorState>();

/// Router aplikace — protějšek `Demizon.Maui/AppShell.xaml` + `AppRoutes.cs`.
///
/// Proti MAUI verzi odpadá trojí ruční synchronizace, kterou si tam vynutil Shell:
/// registrace v DI (`MauiProgram.cs:45-78`), konstanta v `AppRoutes.cs` a
/// `Routing.RegisterRoute` v `AppShell.xaml.cs:9-19`. Tady je vše na jednom místě.
final routerProvider = Provider<GoRouter>((ref) {
  // Klíč podle záznamu: go_router při přechodu z jednoho detailu na druhý (klepnutí na notifikaci) nechá
  // stejný stav obrazovky. Potvrzení otevřené nad prvním by pak platilo pro druhý.
  ValueKey<String> recordKey(GoRouterState state) => ValueKey(state.pathParameters['id']!);

  String? announcementManagersOnly(BuildContext context, GoRouterState state) =>
      ref.read(authControllerProvider).session?.canManageAnnouncements ?? false
          ? null
          : AppRoutes.announcements;

  FutureOr<bool> leaveAnnouncementEditor(BuildContext context, GoRouterState state) {
    // Odhlášení se ptát nesmí, úpravy už stejně nejde uložit.
    if (!ref.read(authControllerProvider).isAuthenticated) return true;
    return switch (ref.read(announcementEditorStatusProvider)) {
      AnnouncementEditorStatus.unchanged => true,
      AnnouncementEditorStatus.changed => confirmDiscardAnnouncement(context),
      // Odeslané oznámení už zahodit nejde.
      AnnouncementEditorStatus.saving => false,
    };
  }

  return GoRouter(
    navigatorKey: _rootKey,
    initialLocation: AppRoutes.splash,
    redirect: (context, state) {
      final auth = ref.read(authControllerProvider);
      final location = state.matchedLocation;

      // Dokud se obnovuje uložená session, drž uživatele na splashi —
      // jinak by přihlášenému probleskla přihlašovací obrazovka.
      if (auth.isRestoring) {
        return location == AppRoutes.splash ? null : AppRoutes.splash;
      }

      if (!auth.isAuthenticated) {
        return location == AppRoutes.login ? null : AppRoutes.login;
      }

      // Přihlášen: ze splashe i z loginu pokračuj do aplikace.
      if (location == AppRoutes.login || location == AppRoutes.splash) {
        return AppRoutes.attendance;
      }
      return null;
    },
    refreshListenable: ref.watch(authRefreshListenableProvider),
    routes: [
      GoRoute(
        path: AppRoutes.splash,
        builder: (context, state) => const SplashScreen(),
      ),
      GoRoute(
        path: AppRoutes.login,
        builder: (context, state) => const LoginScreen(),
      ),

      // Galerie je push přes celou obrazovku, mimo taby — stejně jako v MAUI,
      // kde na ni vedla samostatná routa z detailu tance i z profilu.
      GoRoute(
        path: AppRoutes.gallery,
        parentNavigatorKey: _rootKey,
        builder: (context, state) => const GalleryScreen(),
        routes: [
          GoRoute(
            path: 'viewer',
            parentNavigatorKey: _rootKey,
            builder: (context, state) {
              final args = state.extra as PhotoViewerArgs?;
              return PhotoViewerScreen(args: args);
            },
          ),
        ],
      ),

      StatefulShellRoute.indexedStack(
        builder: (context, state, navigationShell) =>
            MainShell(navigationShell: navigationShell),
        branches: [
          // ── Docházka ──────────────────────────────────────────
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: AppRoutes.attendance,
                builder: (context, state) => const AttendanceScreen(),
                routes: [
                  GoRoute(
                    path: 'overview',
                    builder: (context, state) => AllMembersAttendanceScreen(
                      initialMonth:
                          YearMonth.fromQuery(state.uri.queryParameters),
                    ),
                  ),
                  GoRoute(
                    path: 'stats',
                    builder: (context, state) => const AttendanceStatsScreen(),
                  ),
                  GoRoute(
                    path: 'member',
                    // Cíl nese query z `memberAttendanceDetailPath` /
                    // `memberRehearsalDetailPath`. Neúplný odkaz vrať na
                    // přehled místo pádu.
                    redirect: (context, state) => MemberAttendanceTarget
                            .fromQuery(state.uri.queryParameters)
                            .isComplete
                        ? null
                        : AppRoutes.attendanceOverview,
                    builder: (context, state) => MemberAttendanceDetailScreen(
                      target: MemberAttendanceTarget.fromQuery(
                        state.uri.queryParameters,
                      ),
                    ),
                  ),
                ],
              ),
            ],
          ),

          // ── Akce ──────────────────────────────────────────────
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: AppRoutes.events,
                builder: (context, state) => const EventsScreen(),
                routes: [
                  // POŘADÍ JE ZÁVAZNÉ: 'create' musí předcházet ':id',
                  // jinak by se "create" napasovalo jako id.
                  GoRoute(
                    path: 'create',
                    // Server by založení stejně odmítl (403).
                    redirect: (context, state) =>
                        ref.read(authControllerProvider).session?.canManageEvents ?? false
                            ? null
                            : AppRoutes.events,
                    builder: (context, state) => const CreateEventScreen(),
                  ),
                  GoRoute(
                    path: ':id',
                    builder: (context, state) {
                      // Zkouška přichází jako `/events/0?rehearsalDate=…`
                      // (viz rehearsalDetailPath v attendance_controller.dart).
                      final raw = state.uri.queryParameters['rehearsalDate'];
                      final rehearsalDate =
                          raw == null ? null : DateTime.tryParse(raw);
                      return EventDetailScreen(
                        key: ValueKey((state.pathParameters['id'], raw)),
                        eventId: int.parse(state.pathParameters['id']!),
                        rehearsalDate: rehearsalDate,
                      );
                    },
                    routes: [
                      GoRoute(
                        path: 'edit',
                        redirect: (context, state) =>
                            ref.read(authControllerProvider).session?.canManageEvents ?? false
                                ? null
                                : AppRoutes.events,
                        builder: (context, state) => EditEventScreen(
                          key: recordKey(state),
                          eventId: int.parse(state.pathParameters['id']!),
                        ),
                      ),
                      GoRoute(
                        path: 'program',
                        // `PopScope` by nezachytil přepnutí tabu ani klepnutí na notifikaci.
                        onExit: (context, state) {
                          final draft = programDraftProvider(int.parse(state.pathParameters['id']!));
                          // Odhlášení se ptát nesmí, úpravy už stejně nejde uložit.
                          if (!ref.read(authControllerProvider).isAuthenticated) return true;

                          final current = ref.read(draft);
                          if (current == null) return true;
                          if (!current.isChanged) {
                            // Zavře i otevřený dialog položky.
                            ref.read(draft.notifier).state = null;
                            return true;
                          }
                          return confirmDiscardProgram(context).then((discard) {
                            // Po přepnutí tabu zůstává obrazovka naživu i s úpravami.
                            if (discard) ref.read(draft.notifier).state = null;
                            return discard;
                          });
                        },
                        builder: (context, state) => EventProgramScreen(
                          key: recordKey(state),
                          eventId: int.parse(state.pathParameters['id']!),
                        ),
                      ),
                    ],
                  ),
                ],
              ),
            ],
          ),

          // ── Tance ─────────────────────────────────────────────
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: AppRoutes.dances,
                builder: (context, state) => const DancesScreen(),
                routes: [
                  GoRoute(
                    path: ':id',
                    builder: (context, state) => DanceDetailScreen(
                      danceId: int.parse(state.pathParameters['id']!),
                    ),
                    routes: [
                      // Přes celou obrazovku: na šířku by spodní lišta nechala notám málo místa.
                      GoRoute(
                        path: 'notation',
                        parentNavigatorKey: _rootKey,
                        builder: (context, state) => DanceNotationScreen(
                          key: recordKey(state),
                          danceId: int.parse(state.pathParameters['id']!),
                        ),
                      ),
                    ],
                  ),
                ],
              ),
            ],
          ),

          // ── Profil ────────────────────────────────────────────
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: AppRoutes.profile,
                builder: (context, state) => const ProfileScreen(),
                routes: [
                  GoRoute(
                    path: 'edit',
                    builder: (context, state) => const EditProfileScreen(),
                  ),
                  GoRoute(
                    path: 'password',
                    builder: (context, state) => const ChangePasswordScreen(),
                  ),
                  GoRoute(
                    path: 'costumes',
                    builder: (context, state) => const MyCostumesScreen(),
                  ),
                ],
              ),
            ],
          ),

          // ── Krojárka (tab jen pro správce, viz MainShell) ─────
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: AppRoutes.costumeStore,
                builder: (context, state) => const CostumeStoreScreen(),
              ),
            ],
          ),
        ],
      ),

      // Oznámení přes celou obrazovku: vede k nim zvonek z Docházky i Akcí a notifikace.
      GoRoute(
        path: AppRoutes.announcements,
        parentNavigatorKey: _rootKey,
        builder: (context, state) => const AnnouncementsScreen(),
        routes: [
          // POŘADÍ JE ZÁVAZNÉ: 'create' musí předcházet ':id'.
          GoRoute(
            path: 'create',
            parentNavigatorKey: _rootKey,
            redirect: announcementManagersOnly,
            onExit: leaveAnnouncementEditor,
            builder: (context, state) => const AnnouncementEditorScreen(),
          ),
          GoRoute(
            path: ':id',
            parentNavigatorKey: _rootKey,
            builder: (context, state) => AnnouncementDetailScreen(
              key: recordKey(state),
              id: int.parse(state.pathParameters['id']!),
            ),
            routes: [
              GoRoute(
                path: 'edit',
                parentNavigatorKey: _rootKey,
                redirect: announcementManagersOnly,
                onExit: leaveAnnouncementEditor,
                builder: (context, state) => AnnouncementEditorScreen(
                  key: recordKey(state),
                  id: int.parse(state.pathParameters['id']!),
                ),
              ),
            ],
          ),
        ],
      ),

      // Předávka a její detail přes celou obrazovku: otevírá je profil člena,
      // tab správce i notifikace, takže nepatří do žádné větve.
      GoRoute(
        path: AppRoutes.costumeHandover,
        parentNavigatorKey: _rootKey,
        builder: (context, state) => CostumeHandoverScreen(
          mode: HandoverMode.fromQuery(state.uri.queryParameters['mode']),
          transferId: int.tryParse(state.uri.queryParameters['transfer'] ?? ''),
        ),
      ),
      GoRoute(
        path: AppRoutes.costumeTransfer,
        parentNavigatorKey: _rootKey,
        builder: (context, state) => CostumeTransferScreen(
          key: recordKey(state),
          transferId: int.parse(state.pathParameters['id']!),
        ),
      ),
    ],
  );
});
