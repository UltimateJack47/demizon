import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'package:demizon/core/api_errors.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/theme.dart';

/// Načtený obsah, čekání nebo chyba. Obsah zůstane vidět i po výpadku spojení, jen se to napíše;
/// po odpovědi serveru (smazáno, odmítnuto) by už neplatil.
class AnnouncementLoadView<T> extends StatelessWidget {
  const AnnouncementLoadView({
    super.key,
    required this.value,
    required this.onRefresh,
    required this.failure,
    required this.children,
  });

  final AsyncValue<T> value;

  /// Chybu nevyhazuje, ukáže ji [value].
  final Future<void> Function() onRefresh;
  final String failure;
  final List<Widget> Function(T data) children;

  @override
  Widget build(BuildContext context) {
    final error = value.error;
    final isOffline = value.hasValue && error is DioException && isConnectionFailure(error);
    final secondary = TextStyle(color: context.palette.textSecondary);

    final List<Widget> content;
    if (error != null && !isOffline) {
      content = [
        Padding(
          padding: const EdgeInsets.all(20),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                error is DioException && error.response?.statusCode == 404
                    ? 'Oznámení už neexistuje.'
                    : apiErrorText(error, failure),
                style: const TextStyle(color: DemizonColors.error),
              ),
              const SizedBox(height: 8),
              Text('Potažením dolů to zkusíte znovu.', style: secondary),
            ],
          ),
        ),
      ];
    } else if (value.hasValue) {
      content = [
        if (isOffline)
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
            child: Text('Bez připojení. Obsah nemusí být aktuální.', style: secondary),
          ),
        ...children(value.requireValue),
      ];
    } else {
      return const Center(child: CircularProgressIndicator());
    }

    return RefreshIndicator(
      onRefresh: onRefresh,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        // Ať poslední položku nezakryje tlačítko pro nové oznámení.
        padding: const EdgeInsets.only(top: 4, bottom: 88),
        children: content,
      ),
    );
  }
}

/// Členové to mají vědět dřív, než oznámení otevřou, i když přijdou rovnou z upozornění.
class ReadTrackingNotice extends StatelessWidget {
  const ReadTrackingNotice({super.key});

  @override
  Widget build(BuildContext context) => Padding(
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
        child: Text(
          'Vedení souboru vidí, kdo oznámení otevřel.',
          style: TextStyle(fontSize: 13, color: context.palette.textSecondary),
        ),
      );
}

String announcementMeta(String? authorName, DateTime createdAt, DateTime? updatedAt) => [
      if (authorName != null) authorName,
      formatDateTimeLong(createdAt),
      if (updatedAt != null) 'upraveno',
    ].join(' · ');

Future<bool> confirmAnnouncementAction(
  BuildContext context, {
  required String title,
  required String message,
  required String confirmText,
  required String cancelText,
}) async {
  final result = await showDialog<bool>(
    context: context,
    builder: (context) => AlertDialog(
      title: Text(title),
      content: Text(message),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context, false), child: Text(cancelText)),
        TextButton(onPressed: () => Navigator.pop(context, true), child: Text(confirmText)),
      ],
    ),
  );
  return result ?? false;
}
