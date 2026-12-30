import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'package:demizon/core/routes.dart';
import 'package:demizon/core/theme.dart';

import 'announcement_providers.dart';

/// Zvonek s počtem nepřečtených oznámení. Při nule a při nenačteném počtu je bez čísla.
class AnnouncementBell extends ConsumerWidget {
  const AnnouncementBell({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final count = ref.watch(unreadAnnouncementsProvider).valueOrNull ?? 0;

    return IconButton(
      onPressed: () => context.push(AppRoutes.announcements),
      tooltip: count > 0 ? 'Oznámení, nepřečtených: $count' : 'Oznámení',
      icon: Badge(
        isLabelVisible: count > 0,
        backgroundColor: DemizonColors.error,
        textColor: Colors.white,
        label: Text(count > 99 ? '99+' : '$count'),
        child: const Icon(Icons.notifications_outlined),
      ),
    );
  }
}
