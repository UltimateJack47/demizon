import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'package:demizon/core/api_errors.dart';
import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/invalidation.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/routes.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/models/models.dart';

import 'announcement_providers.dart';
import 'announcement_widgets.dart';

/// Oznámení souboru: připnutá nahoře, pak od nejnovějšího. Pořadí určuje server.
class AnnouncementsScreen extends ConsumerStatefulWidget {
  const AnnouncementsScreen({super.key});

  @override
  ConsumerState<AnnouncementsScreen> createState() => _AnnouncementsScreenState();
}

class _AnnouncementsScreenState extends ConsumerState<AnnouncementsScreen> {
  bool _isBusy = false;

  Future<void> _refresh() async {
    invalidateAnnouncementViews(ref.invalidate);
    try {
      await ref.read(announcementsProvider.future);
    } catch (_) {
      // Chybu ukáže obrazovka ze stavu provideru.
    }
  }

  Future<void> _markAllRead() async {
    setState(() => _isBusy = true);
    try {
      await ref.read(apiClientProvider).markAllAnnouncementsRead();
      if (mounted) invalidateAnnouncementViews(ref.invalidate);
    } catch (e) {
      if (!mounted) return;
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(content: Text(apiErrorText(e, 'Oznámení se nepodařilo označit jako přečtená.'))),
      );
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final list = ref.watch(announcementsProvider);
    final canManage = ref.watch(authControllerProvider).session?.canManageAnnouncements ?? false;
    final hasUnread = list.valueOrNull?.any((a) => !a.isRead) ?? false;
    // Z notifikace se otevře jen seznam s detailem, taby pod ním nejsou.
    final isFirst = ModalRoute.of(context)?.isFirst ?? false;

    return PopScope(
      canPop: !isFirst,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop) context.go(AppRoutes.attendance);
      },
      child: Scaffold(
        appBar: AppBar(
          leading: isFirst ? BackButton(onPressed: () => context.go(AppRoutes.attendance)) : null,
          title: const Text('Oznámení'),
          actions: [
            if (hasUnread)
              IconButton(
                icon: const Icon(Icons.done_all),
                tooltip: 'Označit vše jako přečtené',
                onPressed: _isBusy ? null : _markAllRead,
              ),
          ],
        ),
        floatingActionButton: canManage
            ? FloatingActionButton(
                onPressed: () => context.push(AppRoutes.announcementCreate),
                tooltip: 'Nové oznámení',
                backgroundColor: DemizonColors.primary,
                foregroundColor: DemizonColors.textOnPrimary,
                child: const Icon(Icons.add),
              )
            : null,
        body: AnnouncementLoadView(
          value: list,
          onRefresh: _refresh,
          failure: 'Nepodařilo se načíst oznámení.',
          children: (items) => [
            const ReadTrackingNotice(),
            if (items.isEmpty)
              Padding(
                padding: const EdgeInsets.all(16),
                child: Text(
                  'Zatím tu není žádné oznámení.',
                  style: TextStyle(color: context.palette.textSecondary),
                ),
              ),
            for (final item in items) _AnnouncementCard(key: ValueKey(item.id), item: item),
          ],
        ),
      ),
    );
  }
}

class _AnnouncementCard extends StatelessWidget {
  const _AnnouncementCard({super.key, required this.item});

  final AnnouncementListItem item;

  @override
  Widget build(BuildContext context) {
    final palette = context.palette;
    return Card(
      child: InkWell(
        borderRadius: BorderRadius.circular(12),
        onTap: () => context.push(AppRoutes.announcementFor(item.id)),
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Expanded(
                    child: Text(
                      item.title,
                      style: TextStyle(
                        fontSize: 17,
                        fontWeight: item.isRead ? FontWeight.w500 : FontWeight.bold,
                        color: palette.textPrimary,
                      ),
                    ),
                  ),
                  if (item.isPinned)
                    Padding(
                      padding: const EdgeInsets.only(left: 8),
                      child: Icon(
                        Icons.push_pin,
                        size: 18,
                        color: palette.accentText,
                        semanticLabel: 'Připnuté',
                      ),
                    ),
                  if (!item.isRead)
                    const Padding(
                      padding: EdgeInsets.only(left: 8, top: 4),
                      child: Icon(
                        Icons.circle,
                        size: 12,
                        color: DemizonColors.error,
                        semanticLabel: 'Nepřečtené',
                      ),
                    ),
                ],
              ),
              const SizedBox(height: 4),
              Text(
                // Dva řádky náhledu nemá spotřebovat prázdný řádek mezi odstavci.
                item.preview.replaceAll(RegExp(r'\s+'), ' '),
                maxLines: 2,
                overflow: TextOverflow.ellipsis,
                style: TextStyle(color: palette.textPrimary),
              ),
              const SizedBox(height: 6),
              Text(
                announcementMeta(item.authorName, item.createdAt, item.updatedAt),
                style: TextStyle(fontSize: 13, color: palette.textSecondary),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
