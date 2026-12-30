import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'package:demizon/core/api_errors.dart';
import 'package:demizon/core/invalidation.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/models/models.dart';

import 'announcement_providers.dart';
import 'announcement_widgets.dart';

// Stejné hranice jako `DemizonContext.AnnouncementTitleMaxLength` a `AnnouncementBodyMaxLength`.
const _maxTitle = 100;
const _maxBody = 4000;

Future<bool> confirmDiscardAnnouncement(BuildContext context) => confirmAnnouncementAction(
      context,
      title: 'Neuložené změny',
      message: 'Oznámení není uložené. Zahodit změny?',
      confirmText: 'Zahodit',
      cancelText: 'Pokračovat v úpravách',
    );

/// Nové oznámení, nebo úprava toho s [id]. Odchod s neuloženými změnami hlídá `onExit` v `core/router.dart`.
class AnnouncementEditorScreen extends ConsumerWidget {
  const AnnouncementEditorScreen({super.key, this.id});

  final int? id;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final id = this.id;
    final Widget body;
    if (id == null) {
      body = const _EditorForm();
    } else {
      final value = ref.watch(announcementForEditProvider(id));
      final original = value.valueOrNull;
      body = original != null
          ? _EditorForm(original: original)
          : AnnouncementLoadView(
              value: value,
              onRefresh: () async => ref.invalidate(announcementForEditProvider(id)),
              failure: 'Nepodařilo se načíst oznámení.',
              children: (_) => const [],
            );
    }

    return Scaffold(
      appBar: AppBar(title: Text(id == null ? 'Nové oznámení' : 'Upravit oznámení')),
      body: body,
    );
  }
}

class _EditorForm extends ConsumerStatefulWidget {
  const _EditorForm({this.original});

  final Announcement? original;

  @override
  ConsumerState<_EditorForm> createState() => _EditorFormState();
}

class _EditorFormState extends ConsumerState<_EditorForm> {
  final _form = GlobalKey<FormState>();
  late final _title = TextEditingController(text: widget.original?.title);
  late final _body = TextEditingController(text: widget.original?.body);
  late bool _isPinned = widget.original?.isPinned ?? false;
  bool _notify = true;

  StateController<AnnouncementEditorStatus> get _status =>
      ref.read(announcementEditorStatusProvider.notifier);

  @override
  void initState() {
    super.initState();
    _title.addListener(_updateStatus);
    _body.addListener(_updateStatus);
  }

  @override
  void dispose() {
    _title.dispose();
    _body.dispose();
    super.dispose();
  }

  void _updateStatus() {
    if (_status.state == AnnouncementEditorStatus.saving) return;
    final original = widget.original;
    final isChanged = _title.text != (original?.title ?? '') ||
        _body.text != (original?.body ?? '') ||
        _isPinned != (original?.isPinned ?? false);
    _status.state = isChanged ? AnnouncementEditorStatus.changed : AnnouncementEditorStatus.unchanged;
  }

  /// Délku měří jako server (UTF-16), počítadlo pole bere emoji za jeden znak.
  String? _validate(String? value, int max, String empty) {
    final length = value?.trim().length ?? 0;
    if (length == 0) return empty;
    return length > max ? 'Nejvýš $max znaků, emoji se počítá za víc.' : null;
  }

  Future<void> _save() async {
    if (_status.state == AnnouncementEditorStatus.saving || !_form.currentState!.validate()) return;

    final original = widget.original;
    final title = _title.text.trim();
    final body = _body.text.trim();
    final messenger = ScaffoldMessenger.of(context);
    FocusScope.of(context).unfocus();
    _status.state = AnnouncementEditorStatus.saving;
    try {
      final api = ref.read(apiClientProvider);
      if (original == null) {
        await api.createAnnouncement(
          CreateAnnouncementRequest(title: title, body: body, isPinned: _isPinned, notify: _notify),
        );
      } else {
        await api.updateAnnouncement(
          original.id,
          UpdateAnnouncementRequest(title: title, body: body, isPinned: _isPinned),
        );
      }
    } catch (e) {
      debugPrint('Uložení oznámení selhalo: $e');
      if (!mounted) return;
      _status.state = AnnouncementEditorStatus.changed;
      await _showError(e);
      return;
    }

    messenger.showSnackBar(
      SnackBar(content: Text(original == null ? 'Oznámení zveřejněno.' : 'Oznámení uloženo.')),
    );
    if (!mounted) return;
    invalidateAnnouncementViews(ref.invalidate);
    if (original != null) ref.invalidate(announcementProvider(original.id));
    _status.state = AnnouncementEditorStatus.unchanged;
    context.pop();
  }

  Future<void> _showError(Object error) {
    // Odpověď se mohla ztratit až po uložení, druhé odeslání by oznámení založilo znovu.
    final mayExist = widget.original == null && error is DioException && isConnectionFailure(error);
    return showDialog<void>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Chyba'),
        content: Text([
          apiErrorText(error, 'Oznámení se nepodařilo uložit.'),
          if (mayExist) 'Než ho odešlete znovu, podívejte se do seznamu, jestli se přece jen neuložilo.',
        ].join('\n\n')),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('OK')),
        ],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final isSaving = ref.watch(announcementEditorStatusProvider) == AnnouncementEditorStatus.saving;
    final secondary = TextStyle(color: context.palette.textSecondary);

    return Form(
      key: _form,
      child: SingleChildScrollView(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            TextFormField(
              controller: _title,
              enabled: !isSaving,
              maxLength: _maxTitle,
              // Oříznutí by potichu zahodilo konec textu, délku hlídá validátor.
              maxLengthEnforcement: MaxLengthEnforcement.none,
              textCapitalization: TextCapitalization.sentences,
              decoration: const InputDecoration(labelText: 'Nadpis'),
              validator: (value) => _validate(value, _maxTitle, 'Vyplňte nadpis.'),
            ),
            const SizedBox(height: 8),
            TextFormField(
              controller: _body,
              enabled: !isSaving,
              maxLength: _maxBody,
              maxLengthEnforcement: MaxLengthEnforcement.none,
              minLines: 8,
              maxLines: null,
              keyboardType: TextInputType.multiline,
              textCapitalization: TextCapitalization.sentences,
              decoration: const InputDecoration(labelText: 'Text', alignLabelWithHint: true),
              validator: (value) => _validate(value, _maxBody, 'Vyplňte text.'),
            ),
            SwitchListTile(
              contentPadding: EdgeInsets.zero,
              title: const Text('Připnout nahoru'),
              value: _isPinned,
              onChanged: isSaving
                  ? null
                  : (value) {
                      setState(() => _isPinned = value);
                      _updateStatus();
                    },
            ),
            if (widget.original == null)
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('Poslat upozornění'),
                subtitle: Text('Všem kromě vás a externistů.', style: secondary),
                value: _notify,
                onChanged: isSaving ? null : (value) => setState(() => _notify = value),
              )
            else
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 8),
                child: Text('Úprava neposílá upozornění a nemění, kdo oznámení otevřel.', style: secondary),
              ),
            const SizedBox(height: 16),
            FilledButton(
              onPressed: isSaving ? null : _save,
              child: isSaving
                  ? const SizedBox.square(dimension: 20, child: CircularProgressIndicator(strokeWidth: 2))
                  : Text(widget.original == null ? 'Zveřejnit' : 'Uložit'),
            ),
          ],
        ),
      ),
    );
  }
}
