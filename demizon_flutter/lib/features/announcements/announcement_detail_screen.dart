import 'package:dio/dio.dart';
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
import 'linked_text.dart';

/// Detail oznámení. Sem vede i klepnutí na upozornění, oznámení už mezitím může být smazané.
class AnnouncementDetailScreen extends ConsumerStatefulWidget {
  const AnnouncementDetailScreen({super.key, required this.id});

  final int id;

  @override
  ConsumerState<AnnouncementDetailScreen> createState() => _AnnouncementDetailScreenState();
}

class _AnnouncementDetailScreenState extends ConsumerState<AnnouncementDetailScreen> {
  bool _isBusy = false;

  Future<void> _refresh() async {
    ref.invalidate(announcementProvider(widget.id));
    ref.invalidate(announcementReadersProvider(widget.id));
    try {
      await ref.read(announcementProvider(widget.id).future);
    } catch (_) {
      // Chybu ukáže obrazovka ze stavu provideru.
    }
  }

  Future<void> _delete() async {
    final confirmed = await confirmAnnouncementAction(
      context,
      title: 'Smazat oznámení?',
      message: 'Zmizí všem členům a nejde obnovit.',
      confirmText: 'Smazat',
      cancelText: 'Zrušit',
    );
    if (!confirmed || !mounted) return;

    setState(() => _isBusy = true);
    final messenger = ScaffoldMessenger.of(context);
    try {
      await ref.read(apiClientProvider).deleteAnnouncement(widget.id);
      messenger.showSnackBar(const SnackBar(content: Text('Oznámení smazáno.')));
      if (!mounted) return;
      invalidateAnnouncementViews(ref.invalidate);
      context.pop();
    } catch (e) {
      messenger.showSnackBar(
        SnackBar(content: Text(apiErrorText(e, 'Oznámení se nepodařilo smazat.'))),
      );
      // Smazal ho mezitím někdo jiný.
      if (mounted && e is DioException && e.response?.statusCode == 404) {
        ref.invalidate(announcementProvider(widget.id));
      }
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final value = ref.watch(announcementProvider(widget.id));
    final canManage = ref.watch(authControllerProvider).session?.canManageAnnouncements ?? false;

    return Scaffold(
      appBar: AppBar(
        title: const Text('Oznámení'),
        actions: [
          if (canManage && value.hasValue && !value.hasError) ...[
            IconButton(
              icon: const Icon(Icons.edit_outlined),
              tooltip: 'Upravit oznámení',
              onPressed: _isBusy ? null : () => context.push(AppRoutes.announcementEditFor(widget.id)),
            ),
            IconButton(
              icon: const Icon(Icons.delete_outline),
              tooltip: 'Smazat oznámení',
              onPressed: _isBusy ? null : _delete,
            ),
          ],
        ],
      ),
      body: AnnouncementLoadView(
        value: value,
        onRefresh: _refresh,
        failure: 'Nepodařilo se načíst oznámení.',
        children: (announcement) => [
          _Content(announcement: announcement),
          const ReadTrackingNotice(),
          if (canManage) _Readers(id: widget.id),
        ],
      ),
    );
  }
}

class _Content extends StatelessWidget {
  const _Content({required this.announcement});

  final Announcement announcement;

  @override
  Widget build(BuildContext context) {
    final palette = context.palette;
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 4, 16, 16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            announcement.title,
            style: TextStyle(fontSize: 22, fontWeight: FontWeight.bold, color: palette.textPrimary),
          ),
          const SizedBox(height: 4),
          Text(
            announcementMeta(announcement.authorName, announcement.createdAt, announcement.updatedAt),
            style: TextStyle(fontSize: 13, color: palette.textSecondary),
          ),
          if (announcement.isPinned) ...[
            const SizedBox(height: 4),
            Row(
              children: [
                Icon(Icons.push_pin, size: 16, color: palette.accentText),
                const SizedBox(width: 4),
                Text('Připnuté', style: TextStyle(fontSize: 13, color: palette.accentText)),
              ],
            ),
          ],
          const SizedBox(height: 16),
          LinkedText(announcement.body),
        ],
      ),
    );
  }
}

/// Kdo oznámení neotevřel, jen pro admina a vůdce. Chyba tady nesmí zakrýt text.
class _Readers extends ConsumerWidget {
  const _Readers({required this.id});

  final int id;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final palette = context.palette;
    final value = ref.watch(announcementReadersProvider(id));
    final readers = value.hasError ? null : value.valueOrNull;

    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            if (value.hasError)
              Text(
                apiErrorText(value.error!, 'Nepodařilo se načíst, kdo oznámení otevřel.'),
                style: const TextStyle(color: DemizonColors.error),
              )
            else if (readers == null)
              const Center(child: CircularProgressIndicator())
            else ...[
              Text(
                'Otevřelo: ${readers.readCount}',
                style: TextStyle(fontWeight: FontWeight.w600, color: palette.textPrimary),
              ),
              const SizedBox(height: 8),
              Text(
                readers.unread.isEmpty ? 'Otevřeli všichni.' : 'Neotevřelo: ${readers.unread.length}',
                style: TextStyle(fontWeight: FontWeight.w600, color: palette.textPrimary),
              ),
              for (final member in readers.unread)
                Padding(
                  padding: const EdgeInsets.only(top: 4),
                  child: Text(member.fullName, style: TextStyle(color: palette.textPrimary)),
                ),
            ],
          ],
        ),
      ),
    );
  }
}
