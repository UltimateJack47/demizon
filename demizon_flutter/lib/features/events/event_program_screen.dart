import 'dart:async';

import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'package:demizon/core/api_errors.dart';
import 'package:demizon/core/auth/auth_controller.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/routes.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/features/dances/dances_controller.dart';
import 'package:demizon/models/models.dart';

import 'event_program_controller.dart';
import 'saved_programs.dart';

/// Program vystoupení: pořadí tanců a dalších čísel, pro admina a vůdce i úpravy.
///
/// Odchod s neuloženými změnami hlídá `onExit` v `core/router.dart`.
class EventProgramScreen extends ConsumerStatefulWidget {
  const EventProgramScreen({super.key, required this.eventId});

  final int eventId;

  @override
  ConsumerState<EventProgramScreen> createState() => _EventProgramScreenState();
}

class _EventProgramScreenState extends ConsumerState<EventProgramScreen> {
  bool _isBusy = false;
  late final AppLifecycleListener _lifecycle;

  @override
  void initState() {
    super.initState();
    _lifecycle = AppLifecycleListener(onShow: _reloadAfterReturn);
  }

  @override
  void dispose() {
    _lifecycle.dispose();
    super.dispose();
  }

  /// Appka se vrátila z pozadí, program mezitím mohl někdo změnit.
  void _reloadAfterReturn() {
    if (ref.read(_draft) == null) unawaited(_controller.refresh());
  }

  AutoDisposeStateProvider<ProgramDraft?> get _draft => programDraftProvider(widget.eventId);

  EventProgramController get _controller =>
      ref.read(eventProgramProvider(widget.eventId).notifier);

  void _setDraft(ProgramDraft? draft) => ref.read(_draft.notifier).state = draft;

  @override
  Widget build(BuildContext context) {
    final async = ref.watch(eventProgramProvider(widget.eventId));
    final draft = ref.watch(_draft);
    ref.listen(_draft, (_, draft) {
      if (draft == null) unawaited(_controller.refreshOutdated());
    });
    if (draft != null) return _editor(draft);

    final state = async.hasError ? null : async.valueOrNull;
    final canManage = ref.watch(authControllerProvider).session?.canManageEvents ?? false;

    return Scaffold(
      appBar: AppBar(
        title: const Text('Program'),
        actions: [
          if (canManage && state != null && !state.isOffline) ...[
            if (state.program.items.isNotEmpty)
              IconButton(
                icon: const Icon(Icons.notifications_outlined),
                tooltip: 'Upozornit členy',
                onPressed: _isBusy ? null : _notifyMembers,
              ),
            IconButton(
              icon: const Icon(Icons.edit_outlined),
              tooltip: 'Upravit program',
              onPressed: _isBusy ? null : () => _setDraft(ProgramDraft.of(state.program)),
            ),
          ],
        ],
      ),
      body: RefreshIndicator(
        onRefresh: () => _controller.refresh(),
        child: async.when(
          data: _program,
          loading: () => const Center(child: CircularProgressIndicator()),
          error: (e, _) => ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.all(20),
            children: [
              Text(
                e is DioException && e.response?.statusCode == 404
                    ? 'Akce už neexistuje.'
                    : apiErrorText(e, 'Nepodařilo se načíst program.'),
                style: const TextStyle(color: DemizonColors.error),
              ),
              const SizedBox(height: 8),
              Text(
                'Potažením dolů to zkusíte znovu.',
                style: TextStyle(color: context.palette.textSecondary),
              ),
            ],
          ),
        ),
      ),
    );
  }

  // ── Zobrazení ───────────────────────────────────────────────────────────

  Widget _program(EventProgramState state) {
    final program = state.program;
    final numbers = programNumbers(program.items);
    final secondary = TextStyle(color: context.palette.textSecondary);

    return ListView(
      physics: const AlwaysScrollableScrollPhysics(),
      padding: const EdgeInsets.symmetric(vertical: 12),
      children: [
        if (state.isOffline) _offlineNotice(state.saved.loadedAt),
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 4, 16, 12),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                state.saved.eventName,
                style: TextStyle(
                  fontSize: 22,
                  fontWeight: FontWeight.bold,
                  color: context.palette.textPrimary,
                ),
              ),
              const SizedBox(height: 4),
              Text(formatDateTimeLong(state.saved.eventDate), style: secondary),
              if (program.totalMinutes > 0) ...[
                const SizedBox(height: 4),
                Text(
                  [
                    'Celkem ${program.totalMinutes} min',
                    if (program.itemsWithoutMinutes > 0)
                      'položek bez minut: ${program.itemsWithoutMinutes}',
                  ].join(', '),
                  style: secondary,
                ),
              ],
              if (!state.isOffline) ...[
                const SizedBox(height: 4),
                Text('Načteno ${formatDateTimeLong(state.saved.loadedAt)}', style: secondary),
              ],
            ],
          ),
        ),
        if (program.items.isEmpty)
          Padding(
            padding: const EdgeInsets.all(16),
            child: Text('Program zatím není sestavený.', style: secondary),
          ),
        for (final (i, item) in program.items.indexed)
          _ProgramTile(
            item: item,
            number: numbers[i],
            trailing: item.danceId == null
                ? null
                : Icon(Icons.chevron_right, color: context.palette.textSecondary),
            onTap: item.danceId == null
                ? null
                : () => context.push(AppRoutes.danceDetailFor(item.danceId!)),
          ),
      ],
    );
  }

  Widget _offlineNotice(DateTime loadedAt) {
    return Container(
      margin: const EdgeInsets.fromLTRB(16, 0, 16, 12),
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(
        color: context.palette.warmBeige,
        borderRadius: BorderRadius.circular(8),
      ),
      child: Text(
        'Bez připojení. Uložený program, načtený ${formatDateTimeLong(loadedAt)}.',
        style: TextStyle(color: context.palette.textPrimary),
      ),
    );
  }

  Future<void> _notifyMembers() async {
    final confirmed = await _confirm(
      context,
      title: 'Upozornit členy',
      message: 'Odeslat upozornění na program všem kromě těch, kdo odpověděli „nepřijdu“?',
      confirmText: 'Odeslat',
      cancelText: 'Zrušit',
    );
    if (!confirmed || !mounted) return;

    setState(() => _isBusy = true);
    try {
      await _controller.notifyMembers();
      if (!mounted) return;
      _snack('Upozornění odesláno.');
    } catch (e) {
      if (!mounted) return;
      await _alert(apiErrorText(e, 'Upozornění se nepodařilo odeslat.'));
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  // ── Úpravy ──────────────────────────────────────────────────────────────

  Widget _editor(ProgramDraft draft) {
    final items = draft.items;
    final numbers = programNumbers(items);

    return Scaffold(
      appBar: AppBar(
        title: const Text('Upravit program'),
        actions: [
          TextButton(
            onPressed: _isBusy ? null : _cancelEditing,
            child: const Text('Zrušit'),
          ),
        ],
      ),
      body: AbsorbPointer(
        absorbing: _isBusy,
        child: items.isEmpty
            ? Center(
                child: Text(
                  'Program je prázdný. Přidejte první položku.',
                  style: TextStyle(color: context.palette.textSecondary),
                ),
              )
            : ReorderableListView.builder(
                buildDefaultDragHandles: false,
                padding: const EdgeInsets.symmetric(vertical: 12),
                itemCount: items.length,
                onReorderItem: (from, to) {
                  final moved = [...items];
                  moved.insert(to, moved.removeAt(from));
                  _setDraft(draft.withItems(moved));
                },
                itemBuilder: (context, i) => _ProgramTile(
                  key: ObjectKey(items[i]),
                  item: items[i],
                  number: numbers[i],
                  dragHandle: ReorderableDragStartListener(
                    index: i,
                    child: Padding(
                      padding: const EdgeInsets.symmetric(vertical: 12),
                      child: Icon(Icons.drag_handle, color: context.palette.textSecondary),
                    ),
                  ),
                  trailing: IconButton(
                    icon: const Icon(Icons.delete_outline),
                    tooltip: 'Smazat položku',
                    onPressed: () => _setDraft(draft.withItems([...items]..removeAt(i))),
                  ),
                  onTap: () => _editItem(items[i]),
                ),
              ),
      ),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Row(
            children: [
              OutlinedButton.icon(
                style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)),
                onPressed: _isBusy ? null : _addItem,
                icon: const Icon(Icons.add),
                label: const Text('Přidat'),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: FilledButton(
                  style: FilledButton.styleFrom(minimumSize: const Size(0, 48)),
                  onPressed: _isBusy ? null : _save,
                  child: const Text('Uložit program'),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }

  Future<void> _addItem() async {
    final kind = await showModalBottomSheet<String>(
      context: context,
      showDragHandle: true,
      builder: (context) => SafeArea(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            for (final (kind, icon, label) in const [
              ('dance', Icons.music_note_outlined, 'Tanec z katalogu'),
              ('text', Icons.notes, 'Text'),
              ('heading', Icons.title, 'Nadpis'),
            ])
              ListTile(
                leading: Icon(icon),
                title: Text(label),
                onTap: () => Navigator.pop(context, kind),
              ),
          ],
        ),
      ),
    );
    if (kind == null || !mounted) return;

    final EventProgramItem? added;
    if (kind == 'dance') {
      final dance = await showModalBottomSheet<Dance>(
        context: context,
        isScrollControlled: true,
        showDragHandle: true,
        builder: (context) => const _DancePicker(),
      );
      added = dance == null
          ? null
          : EventProgramItem(kind: kind, danceId: dance.id, title: dance.name);
    } else {
      added = await _showItemDialog(EventProgramItem(kind: kind, title: ''));
    }

    final draft = mounted ? ref.read(_draft) : null;
    if (added == null || draft == null) return;
    _setDraft(draft.withItems([...draft.items, added]));
  }

  Future<void> _editItem(EventProgramItem item) async {
    final edited = await _showItemDialog(item);
    final draft = mounted ? ref.read(_draft) : null;
    if (edited == null || draft == null) return;
    _setDraft(draft.withItems([
      for (final i in draft.items) identical(i, item) ? edited : i,
    ]));
  }

  Future<EventProgramItem?> _showItemDialog(EventProgramItem item) async {
    final eventId = widget.eventId;
    final result = await showDialog<EventProgramItem>(
      context: context,
      // Klepnutí vedle by zahodilo rozepsaný text.
      barrierDismissible: false,
      builder: (context) => _ItemDialog(eventId: eventId, item: item),
    );
    final draft = mounted ? ref.read(_draft) : null;
    if (draft != null && draft.isItemChanged) _setDraft(draft.withItemChanged(false));
    return result;
  }

  Future<void> _cancelEditing() async {
    if (ref.read(_draft)?.isChanged ?? false) {
      if (!await confirmDiscardProgram(context) || !mounted) return;
    }
    _setDraft(null);
  }

  Future<void> _save() async {
    final draft = ref.read(_draft);
    if (draft == null) return;

    setState(() => _isBusy = true);
    try {
      await _controller.save(draft);
      if (!mounted) return;
      _setDraft(null);
      _snack('Program uložen.');
    } on DioException catch (e) {
      if (!mounted) return;
      if (e.response?.statusCode == 409) {
        await _resolveConflict(e);
      } else {
        await _alert(apiErrorText(e, 'Program se nepodařilo uložit.'));
      }
    } catch (e) {
      debugPrint('Uložení programu selhalo: $e');
      if (!mounted) return;
      await _alert('Program se nepodařilo uložit.');
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  /// Rozepsané změny se zahodí, až když je nový program opravdu načtený.
  Future<void> _resolveConflict(DioException conflict) async {
    final load = await _confirm(
      context,
      title: 'Program se mezitím změnil',
      message: '${apiErrorText(conflict, 'Program mezitím změnil někdo jiný.')}\n\n'
          'Načtením nového programu o své úpravy přijdete.',
      confirmText: 'Načíst nový',
      cancelText: 'Nechat moje úpravy',
    );
    if (!load || !mounted) return;

    try {
      await _controller.reloadFromServer();
      if (mounted) _setDraft(null);
    } catch (e) {
      if (!mounted) return;
      await _alert(apiErrorText(e, 'Nepodařilo se načíst program.'));
    }
  }

  void _snack(String text) =>
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(text)));

  Future<void> _alert(String message) {
    return showDialog<void>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Chyba'),
        content: Text(message),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(context).pop(),
            child: const Text('OK'),
          ),
        ],
      ),
    );
  }
}

Future<bool> confirmDiscardProgram(BuildContext context) => _confirm(
      context,
      title: 'Neuložené změny',
      message: 'Změny v programu nejsou uložené. Zahodit je?',
      confirmText: 'Zahodit',
      cancelText: 'Pokračovat v úpravách',
    );

Future<bool> _confirm(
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
        TextButton(
          onPressed: () => Navigator.of(context).pop(false),
          child: Text(cancelText),
        ),
        TextButton(
          onPressed: () => Navigator.of(context).pop(true),
          child: Text(confirmText),
        ),
      ],
    ),
  );
  return result ?? false;
}

class _ProgramTile extends StatelessWidget {
  const _ProgramTile({
    super.key,
    required this.item,
    required this.number,
    this.dragHandle,
    this.trailing,
    this.onTap,
  });

  final EventProgramItem item;
  final int? number;
  final Widget? dragHandle;
  final Widget? trailing;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final palette = context.palette;
    final note = item.note;
    final minutes = item.minutes;

    return InkWell(
      onTap: onTap,
      child: Padding(
        padding: EdgeInsets.fromLTRB(16, item.isHeading ? 16 : 8, 16, 8),
        child: Row(
          children: [
            if (dragHandle != null) ...[dragHandle!, const SizedBox(width: 12)],
            if (number != null)
              SizedBox(
                width: 36,
                child: Text(
                  '$number.',
                  style: TextStyle(fontSize: 17, color: palette.textSecondary),
                ),
              ),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    item.title,
                    style: TextStyle(
                      fontSize: item.isHeading ? 18 : 17,
                      fontWeight: item.isHeading ? FontWeight.bold : FontWeight.w600,
                      color: item.isHeading ? palette.accentText : palette.textPrimary,
                    ),
                  ),
                  if (note != null && note.isNotEmpty)
                    Text(note, style: TextStyle(color: palette.textSecondary)),
                ],
              ),
            ),
            if (minutes != null) ...[
              const SizedBox(width: 8),
              Text('$minutes min', style: TextStyle(color: palette.textSecondary)),
            ],
            if (trailing != null) trailing!,
          ],
        ),
      ),
    );
  }
}

/// Název (kromě tance), poznámka a minuty (kromě nadpisu). Vrací `null` při zrušení i beze změny.
///
/// Rozepsanou změnu hlásí do [ProgramDraft], aby se na ni zeptal i odchod z obrazovky. Když úpravy
/// skončí, zavře se: leží nad celou appkou a zůstal by viset nad jinou obrazovkou.
class _ItemDialog extends ConsumerStatefulWidget {
  const _ItemDialog({required this.eventId, required this.item});

  final int eventId;
  final EventProgramItem item;

  @override
  ConsumerState<_ItemDialog> createState() => _ItemDialogState();
}

class _ItemDialogState extends ConsumerState<_ItemDialog> {
  final _form = GlobalKey<FormState>();
  late final _title = TextEditingController(text: widget.item.title);
  late final _note = TextEditingController(text: widget.item.note);
  late final _minutes = TextEditingController(text: widget.item.minutes?.toString());
  bool _isChanged = false;

  @override
  void initState() {
    super.initState();
    for (final field in [_title, _note, _minutes]) {
      field.addListener(_onTextChanged);
    }
  }

  @override
  void dispose() {
    _title.dispose();
    _note.dispose();
    _minutes.dispose();
    super.dispose();
  }

  void _onTextChanged() {
    final item = widget.item;
    final isChanged = _title.text != item.title ||
        _note.text != (item.note ?? '') ||
        _minutes.text != (item.minutes?.toString() ?? '');
    if (isChanged == _isChanged) return;

    setState(() => _isChanged = isChanged);
    final draft = ref.read(programDraftProvider(widget.eventId).notifier);
    draft.state = draft.state?.withItemChanged(isChanged);
  }

  Future<void> _confirmClose() async {
    final discard = await _confirm(
      context,
      title: 'Neuložené změny',
      message: 'Zahodit rozepsanou položku?',
      confirmText: 'Zahodit',
      cancelText: 'Pokračovat v úpravách',
    );
    if (discard && mounted) Navigator.pop(context);
  }

  /// Nad dialogem může být ještě dotaz na zahození.
  void _closeWithEditor() {
    final route = ModalRoute.of(context);
    if (route == null || !route.isActive) return;
    Navigator.of(context)
      ..popUntil((r) => r == route)
      ..pop();
  }

  void _submit() {
    if (!_form.currentState!.validate()) return;
    final item = widget.item;
    final note = _note.text.trim();
    final edited = EventProgramItem(
      kind: item.kind,
      danceId: item.danceId,
      title: item.isDance ? item.title : _title.text.trim(),
      note: note.isEmpty ? null : note,
      minutes: item.isHeading ? null : int.tryParse(_minutes.text),
    );
    final isSame =
        edited.title == item.title && edited.note == item.note && edited.minutes == item.minutes;
    Navigator.pop(context, isSame ? null : edited);
  }

  @override
  Widget build(BuildContext context) {
    final item = widget.item;
    ref.listen(programDraftProvider(widget.eventId), (_, draft) {
      if (draft == null) _closeWithEditor();
    });
    final dialog = AlertDialog(
      title: Text(item.isDance ? item.title : (item.isHeading ? 'Nadpis' : 'Text')),
      content: Form(
        key: _form,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              if (!item.isDance)
                TextFormField(
                  controller: _title,
                  autofocus: item.title.isEmpty,
                  maxLength: 200,
                  decoration: const InputDecoration(labelText: 'Název'),
                  validator: (value) =>
                      value == null || value.trim().isEmpty ? 'Vyplňte název.' : null,
                ),
              const SizedBox(height: 8),
              TextFormField(
                controller: _note,
                maxLength: 500,
                minLines: 1,
                maxLines: 4,
                decoration: const InputDecoration(labelText: 'Poznámka (nepovinná)'),
              ),
              if (!item.isHeading) ...[
                const SizedBox(height: 8),
                TextFormField(
                  controller: _minutes,
                  keyboardType: TextInputType.number,
                  inputFormatters: [FilteringTextInputFormatter.digitsOnly],
                  decoration: const InputDecoration(labelText: 'Minuty (nepovinné)'),
                  validator: (value) {
                    if (value == null || value.isEmpty) return null;
                    final minutes = int.tryParse(value) ?? 0;
                    return minutes < 1 || minutes > 600 ? 'Zadejte 1 až 600 minut.' : null;
                  },
                ),
              ],
            ],
          ),
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Zrušit')),
        TextButton(onPressed: _submit, child: const Text('Použít')),
      ],
    );
    return PopScope(
      canPop: !_isChanged,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop) unawaited(_confirmClose());
      },
      child: dialog,
    );
  }
}

/// Výběr tance z celého katalogu. Hledá stejně jako obrazovka Tance, ale s vlastním textem.
class _DancePicker extends ConsumerStatefulWidget {
  const _DancePicker();

  @override
  ConsumerState<_DancePicker> createState() => _DancePickerState();
}

class _DancePickerState extends ConsumerState<_DancePicker> {
  String _filter = '';

  @override
  void initState() {
    super.initState();
    // Katalog drží cache, i s chybou načtení.
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) ref.invalidate(dancesProvider);
    });
  }

  bool _matches(Dance dance) =>
      dance.name.toLowerCase().contains(_filter) ||
      (dance.region?.toLowerCase().contains(_filter) ?? false);

  @override
  Widget build(BuildContext context) {
    final secondary = TextStyle(color: context.palette.textSecondary);
    return Padding(
      padding: EdgeInsets.only(bottom: MediaQuery.viewInsetsOf(context).bottom),
      child: SizedBox(
        height: MediaQuery.sizeOf(context).height * 0.6,
        child: Column(
          children: [
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
              child: TextField(
                decoration: const InputDecoration(
                  prefixIcon: Icon(Icons.search),
                  hintText: 'Hledat tance...',
                  isDense: true,
                ),
                onChanged: (v) => setState(() => _filter = v.trim().toLowerCase()),
              ),
            ),
            Expanded(
              child: ref.watch(dancesProvider).when(
                    loading: () => const Center(child: CircularProgressIndicator()),
                    error: (e, _) => Center(
                      child: Text(
                        apiErrorText(e, 'Nepodařilo se načíst tance.'),
                        style: const TextStyle(color: DemizonColors.error),
                      ),
                    ),
                    data: (dances) {
                      final visible = dances.where(_matches).toList();
                      if (visible.isEmpty) {
                        return Center(child: Text('Nic neodpovídá hledání.', style: secondary));
                      }
                      return ListView.builder(
                        itemCount: visible.length,
                        itemBuilder: (context, i) => ListTile(
                          title: Text(visible[i].name),
                          subtitle: visible[i].region == null ? null : Text(visible[i].region!),
                          onTap: () => Navigator.pop(context, visible[i]),
                        ),
                      );
                    },
                  ),
            ),
          ],
        ),
      ),
    );
  }
}

/// Odkazy na programy uložené v telefonu. Ukazují se tam, kde se nenačetl seznam nebo detail akce;
/// jestli platí uložená kopie, rozhodne až obrazovka programu.
class SavedProgramLinks extends ConsumerWidget {
  const SavedProgramLinks({super.key, this.eventId});

  /// Jen program téhle akce.
  final int? eventId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final programs = [
      for (final p in ref.watch(savedProgramListProvider).valueOrNull ?? const <SavedProgram>[])
        if (eventId == null || p.eventId == eventId) p,
    ];
    if (programs.isEmpty) return const SizedBox.shrink();

    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        const SizedBox(height: 24),
        Text(
          'Uložené programy',
          textAlign: TextAlign.center,
          style: TextStyle(fontWeight: FontWeight.bold, color: context.palette.textPrimary),
        ),
        for (final p in programs)
          Card(
            child: ListTile(
              title: Text(p.eventName),
              subtitle: Text(formatDate(p.eventDate)),
              trailing: const Icon(Icons.chevron_right),
              onTap: () => context.push(AppRoutes.eventProgramFor(p.eventId)),
            ),
          ),
      ],
    );
  }
}
