import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'package:demizon/core/api_errors.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/routes.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/models/models.dart';

import 'event_detail_controller.dart';
import 'event_program_screen.dart' show SavedProgramLinks;

/// Přepis `Demizon.Maui/Pages/EventDetailPage.xaml`.
///
/// Obrazovka běží ve dvou režimech (viz `EventDetailController`):
/// akce (`eventId`) a zkouška (`rehearsalDate`).
///
/// Cesta ke zkoušce je `/events/0?rehearsalDate=yyyy-MM-dd` (viz
/// `rehearsalDetailPath` v `features/attendance/attendance_controller.dart`),
/// proto se `eventId == 0` s vyplněným datem chápe jako zkouška — stejně jako
/// `EventDetailViewModel.IsRehearsal`.
class EventDetailScreen extends ConsumerStatefulWidget {
  const EventDetailScreen({super.key, this.eventId, this.rehearsalDate});

  final int? eventId;
  final DateTime? rehearsalDate;

  @override
  ConsumerState<EventDetailScreen> createState() => _EventDetailScreenState();
}

class _EventDetailScreenState extends ConsumerState<EventDetailScreen> {
  final _commentController = TextEditingController();
  bool _commentLoaded = false;
  bool _isBusy = false;

  late final EventDetailArgs _args = EventDetailArgs.fromRoute(
    eventId: widget.eventId,
    rehearsalDate: widget.rehearsalDate,
  );

  @override
  void dispose() {
    _commentController.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final async = ref.watch(eventDetailProvider(_args));

    // Poznámku držíme v TextEditingController; ze stavu ji převezmeme jen
    // jednou, po prvním načtení, ať uživateli nepřepisujeme rozepsaný text.
    ref.listen(eventDetailProvider(_args), (_, next) {
      final value = next.valueOrNull;
      if (!_commentLoaded && value != null) {
        _commentLoaded = true;
        _commentController.text = value.comment ?? '';
      }
    });
    final initial = async.valueOrNull;
    if (!_commentLoaded && initial != null) {
      _commentLoaded = true;
      final text = initial.comment ?? '';
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) _commentController.text = text;
      });
    }

    return Scaffold(
      // The name is the first heading of the body; the bar only carries the back arrow.
      appBar: AppBar(),
      body: async.when(
        loading: () => const Center(child: CircularProgressIndicator()),
        error: (_, __) => Center(
          child: Padding(
            padding: const EdgeInsets.all(20),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                const Text('Nepodařilo se načíst akci.'),
                if (_args.eventId != null) SavedProgramLinks(eventId: _args.eventId),
              ],
            ),
          ),
        ),
        data: _buildContent,
      ),
    );
  }

  Widget _buildContent(EventDetailState s) {
    final event = s.event;

    return SingleChildScrollView(
      padding: const EdgeInsets.all(20),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          if (event != null) _heroCard(event),
          if (!s.isRehearsal) ...[
            const SizedBox(height: 16),
            Card(
              margin: EdgeInsets.zero,
              child: ListTile(
                title: Text(
                  'Program vystoupení',
                  style: TextStyle(color: context.palette.textPrimary),
                ),
                trailing: const Icon(Icons.chevron_right),
                onTap: () => context.push(AppRoutes.eventProgramFor(s.args.eventId!)),
              ),
            ),
          ],
          if (s.showAttendees) ...[
            const SizedBox(height: 16),
            _attendeesCard(s.attendees!),
          ],
          const SizedBox(height: 24),
          const Text(
            'Moje docházka',
            style: TextStyle(fontWeight: FontWeight.bold, fontSize: 18),
          ),
          const SizedBox(height: 16),
          if (s.isLocked)
            _lockedCard(event!)
          else ...[
            _statusButtons(s),
            if (!s.canSaveAttendance) ...[
              const SizedBox(height: 8),
              Text(
                'Zatím bez odpovědi. Vyberte, jestli přijdete.',
                style: TextStyle(color: context.palette.textSecondary),
              ),
            ],
            if (s.isAttending) ...[
              const SizedBox(height: 16),
              _rolePicker(s),
            ],
            const SizedBox(height: 16),
            _commentField(),
            const SizedBox(height: 24),
            FilledButton(
              onPressed:
                  _isBusy || !s.canSaveAttendance ? null : _saveAttendance,
              child: const Text('Uložit docházku'),
            ),
          ],
          if (s.isAdmin ||
              s.canManageEvents ||
              s.canCancelRehearsal ||
              s.canRestoreRehearsal) ...[
            const SizedBox(height: 24),
            _adminCard(s),
          ],
          const SizedBox(height: 24),
        ],
      ),
    );
  }

  // ── Hero ────────────────────────────────────────────────────────────────

  Widget _heroCard(Event event) {
    return Card(
      margin: EdgeInsets.zero,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              event.name,
              style: TextStyle(
                fontSize: 22,
                fontWeight: FontWeight.bold,
                color: context.palette.textPrimary,
              ),
            ),
            const SizedBox(height: 8),
            Row(
              children: [
                const Text('📅', style: TextStyle(fontSize: 16)),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    formatDateTimeLong(event.dateFrom),
                    style: TextStyle(
                      fontSize: 16,
                      color: context.palette.textSecondary,
                    ),
                  ),
                ),
              ],
            ),
            if (event.place != null && event.place!.isNotEmpty) ...[
              const SizedBox(height: 8),
              Row(
                children: [
                  const Text('📍', style: TextStyle(fontSize: 16)),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text(
                      event.place!,
                      style: TextStyle(
                        color: context.palette.textSecondary,
                      ),
                    ),
                  ),
                ],
              ),
            ],
            if (event.meetingAt != null)
              _instructionRow('🕒', 'Sraz: ${formatDateTimeLong(event.meetingAt!)}'),
            if (event.meetingPlace != null && event.meetingPlace!.isNotEmpty)
              _instructionRow('🚩', 'Místo srazu: ${event.meetingPlace}'),
            if (event.costumeNote != null && event.costumeNote!.isNotEmpty)
              _instructionRow('👗', 'Kroj: ${event.costumeNote}'),
            if (event.information != null && event.information!.isNotEmpty) ...[
              const SizedBox(height: 8),
              Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  const Text('ℹ️', style: TextStyle(fontSize: 16)),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text(
                      event.information!,
                      style: TextStyle(
                        color: context.palette.textPrimary,
                      ),
                    ),
                  ),
                ],
              ),
            ],
            if (event.isCancelled) ...[
              const SizedBox(height: 8),
              Align(
                alignment: Alignment.centerLeft,
                child: Container(
                  padding:
                      const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
                  decoration: BoxDecoration(
                    color: DemizonColors.attendanceNo,
                    borderRadius: BorderRadius.circular(6),
                  ),
                  child: Text(
                    event.isRehearsal ? 'ODPADÁ' : 'ZRUŠENO',
                    style: const TextStyle(
                      color: Colors.white,
                      fontWeight: FontWeight.bold,
                      fontSize: 13,
                    ),
                  ),
                ),
              ),
              if (event.cancellationReason != null) ...[
                const SizedBox(height: 6),
                Text(
                  event.cancellationReason!,
                  style: TextStyle(color: context.palette.textSecondary),
                ),
              ],
            ],
          ],
        ),
      ),
    );
  }

  Widget _instructionRow(String icon, String text) {
    return Padding(
      padding: const EdgeInsets.only(top: 8),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(icon, style: const TextStyle(fontSize: 16)),
          const SizedBox(width: 8),
          Expanded(
            child: Text(
              text,
              style: TextStyle(color: context.palette.textPrimary),
            ),
          ),
        ],
      ),
    );
  }

  /// Místo formuláře u zrušené zkoušky. Docházka na ni v databázi zůstává
  /// a vrátí se, když admin zkoušku obnoví.
  Widget _lockedCard(Event event) {
    return Card(
      margin: EdgeInsets.zero,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Text(
          event.cancellationReason == null
              ? 'Zkouška odpadá, docházka se nevyplňuje.'
              : 'Zkouška odpadá: ${event.cancellationReason}',
          style: TextStyle(color: context.palette.textSecondary),
        ),
      ),
    );
  }

  // ── Obsazení ────────────────────────────────────────────────────────────

  Widget _attendeesCard(EventAttendees attendees) {
    const sections = {'women': 'Ženy', 'men': 'Muži', 'music': 'Muzika'};
    const otherStatuses = {
      'maybe': 'Neví',
      'no': 'Nepřijde',
      null: 'Bez odpovědi',
    };

    List<EventAttendee> coming(String section) => [
          for (final m in attendees.members)
            if (m.status == 'yes' && m.section == section) m,
        ];
    List<EventAttendee> withStatus(String? status) => [
          for (final m in attendees.members)
            if (m.status == status) m,
        ];

    return Card(
      margin: EdgeInsets.zero,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'Kdo přijde',
              style: TextStyle(
                fontWeight: FontWeight.bold,
                fontSize: 18,
                color: context.palette.textPrimary,
              ),
            ),
            const SizedBox(height: 12),
            Wrap(
              spacing: 16,
              runSpacing: 4,
              children: [
                for (final MapEntry(:key, :value) in sections.entries)
                  Text(
                    '$value: ${coming(key).length}',
                    style: TextStyle(color: context.palette.textPrimary),
                  ),
              ],
            ),
            for (final MapEntry(:key, :value) in sections.entries)
              ..._attendeeGroup(value, coming(key)),
            for (final MapEntry(:key, :value) in otherStatuses.entries)
              ..._attendeeGroup(
                '$value (${withStatus(key).length})',
                withStatus(key),
              ),
          ],
        ),
      ),
    );
  }

  List<Widget> _attendeeGroup(String title, List<EventAttendee> members) {
    if (members.isEmpty) return const [];
    return [
      const SizedBox(height: 12),
      Text(
        title,
        style: TextStyle(
          fontWeight: FontWeight.bold,
          color: context.palette.textSecondary,
        ),
      ),
      for (final m in members) _attendeeRow(m),
    ];
  }

  Widget _attendeeRow(EventAttendee member) {
    final comment = member.comment;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 4),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            switch (member.status) {
              'yes' => '✓',
              'maybe' => '?',
              'no' => '✗',
              _ => '–',
            },
            style: TextStyle(
              color: DemizonTheme.attendanceColor(member.status),
              fontWeight: FontWeight.bold,
            ),
          ),
          const SizedBox(width: 8),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  member.fullName,
                  style: TextStyle(color: context.palette.textPrimary),
                ),
                if (comment != null && comment.isNotEmpty)
                  Text(
                    comment,
                    style: TextStyle(
                      color: context.palette.textSecondary,
                      fontSize: 12,
                    ),
                  ),
              ],
            ),
          ),
        ],
      ),
    );
  }

  // ── Moje docházka ───────────────────────────────────────────────────────

  Widget _statusButtons(EventDetailState s) {
    return Row(
      children: [
        Expanded(
          child: _statusButton(
            label: '✓ Přijdu',
            value: 'yes',
            color: DemizonTheme.attendanceColor('yes'),
            selected: s.status == 'yes',
          ),
        ),
        const SizedBox(width: 8),
        Expanded(
          child: _statusButton(
            label: '? Nevím',
            value: 'maybe',
            color: DemizonTheme.attendanceColor('maybe'),
            selected: s.status == 'maybe',
          ),
        ),
        const SizedBox(width: 8),
        Expanded(
          child: _statusButton(
            label: '✗ Nepřijdu',
            value: 'no',
            color: DemizonTheme.attendanceColor('no'),
            selected: s.status == 'no',
          ),
        ),
        const SizedBox(width: 8),
        Expanded(
          // Reset — prázdný status znamená smazání záznamu docházky.
          child: _statusButton(
            label: '↺',
            value: '',
            color: context.palette.textSecondary,
            selected: false,
            fontSize: 18,
          ),
        ),
      ],
    );
  }

  Widget _statusButton({
    required String label,
    required String value,
    required Color color,
    required bool selected,
    double fontSize = 14,
  }) {
    return SizedBox(
      height: 52,
      child: OutlinedButton(
        onPressed: () =>
            ref.read(eventDetailProvider(_args).notifier).setStatus(value),
        style: OutlinedButton.styleFrom(
          padding: EdgeInsets.zero,
          backgroundColor: selected ? color : Colors.transparent,
          foregroundColor: selected ? Colors.white : color,
          side: BorderSide(color: color, width: 2),
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.circular(12),
          ),
        ),
        child: FittedBox(
          fit: BoxFit.scaleDown,
          child: Text(
            label,
            style: TextStyle(
              fontSize: fontSize,
              fontWeight: FontWeight.bold,
            ),
          ),
        ),
      ),
    );
  }

  Widget _rolePicker(EventDetailState s) {
    return Card(
      margin: EdgeInsets.zero,
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: DropdownButtonHideUnderline(
          child: DropdownButton<String>(
            isExpanded: true,
            value: s.activityRole,
            hint: const Text('Vyberte roli'),
            // `roleOptions` = ["Tanečník", "Muzikant"] (EventDetailViewModel.cs:60);
            // na API hodnoty se převádí až při ukládání.
            items: [
              for (final role in roleOptions)
                DropdownMenuItem(value: role, child: Text(role)),
            ],
            onChanged: (value) => ref
                .read(eventDetailProvider(_args).notifier)
                .setActivityRole(value),
          ),
        ),
      ),
    );
  }

  Widget _commentField() {
    return Card(
      margin: EdgeInsets.zero,
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: TextField(
          controller: _commentController,
          minLines: 3,
          maxLines: null,
          keyboardType: TextInputType.multiline,
          decoration: const InputDecoration(
            hintText: 'Poznámka...',
            border: InputBorder.none,
            filled: false,
          ),
        ),
      ),
    );
  }

  // ── Správa ──────────────────────────────────────────────────────────────

  Widget _adminCard(EventDetailState s) {
    return Card(
      margin: EdgeInsets.zero,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(
              'Správa',
              style: TextStyle(
                fontWeight: FontWeight.bold,
                fontSize: 18,
                color: context.palette.textPrimary,
              ),
            ),
            const SizedBox(height: 12),
            if (s.canCancelRehearsal)
              OutlinedButton(
                style: OutlinedButton.styleFrom(
                  minimumSize: const Size.fromHeight(48),
                  foregroundColor: const Color(0xFFC0392B),
                  side: const BorderSide(color: Color(0xFFC0392B)),
                  shape: RoundedRectangleBorder(
                    borderRadius: BorderRadius.circular(12),
                  ),
                ),
                onPressed: _isBusy ? null : _cancelRehearsal,
                child: const Text(
                  '🚫 Zrušit zkoušku',
                  style: TextStyle(fontWeight: FontWeight.bold),
                ),
              ),
            if (s.canRestoreRehearsal)
              FilledButton(
                style: FilledButton.styleFrom(
                  backgroundColor: const Color(0xFF6B8E4E),
                  foregroundColor: Colors.white,
                  shape: RoundedRectangleBorder(
                    borderRadius: BorderRadius.circular(12),
                  ),
                ),
                onPressed: _isBusy ? null : () => _restoreRehearsal(s.cancellation!),
                child: const Text(
                  '↩️ Obnovit zkoušku',
                  style: TextStyle(fontWeight: FontWeight.bold),
                ),
              ),
            if (s.canManageEvents)
              FilledButton(
                style: FilledButton.styleFrom(
                  backgroundColor: const Color(0xFFA8845E),
                  foregroundColor: Colors.white,
                  shape: RoundedRectangleBorder(
                    borderRadius: BorderRadius.circular(12),
                  ),
                ),
                onPressed: () =>
                    context.push(AppRoutes.eventEditFor(s.args.eventId!)),
                child: const Text(
                  '✏️ Upravit akci',
                  style: TextStyle(fontWeight: FontWeight.bold),
                ),
              ),
            if (s.canSendReminder) ...[
              const SizedBox(height: 12),
              FilledButton(
                style: FilledButton.styleFrom(
                  backgroundColor: const Color(0xFF6B8E4E),
                  foregroundColor: Colors.white,
                  shape: RoundedRectangleBorder(
                    borderRadius: BorderRadius.circular(12),
                  ),
                ),
                onPressed: _isBusy ? null : _sendReminder,
                child: const Text(
                  '🔔 Upozornit na docházku',
                  style: TextStyle(fontWeight: FontWeight.bold),
                ),
              ),
            ],
            // TODO(verify): v MAUI se tlačítko zobrazovalo i u zkoušky, kde
            // by ale mazalo akci s id 0. Tady je schované mimo režim akce.
            if (!s.isRehearsal && s.isAdmin) ...[
              const SizedBox(height: 12),
              OutlinedButton(
                style: OutlinedButton.styleFrom(
                  minimumSize: const Size.fromHeight(48),
                  foregroundColor: const Color(0xFFC0392B),
                  side: const BorderSide(color: Color(0xFFC0392B)),
                  shape: RoundedRectangleBorder(
                    borderRadius: BorderRadius.circular(12),
                  ),
                ),
                onPressed: _isBusy ? null : _deleteEvent,
                child: const Text(
                  '🗑️ Smazat akci',
                  style: TextStyle(fontWeight: FontWeight.bold),
                ),
              ),
            ],
          ],
        ),
      ),
    );
  }

  // ── Akce ────────────────────────────────────────────────────────────────

  Future<void> _saveAttendance() async {
    setState(() => _isBusy = true);
    try {
      await ref
          .read(eventDetailProvider(_args).notifier)
          .saveAttendance(comment: _commentController.text);
      if (!mounted) return;
      context.pop();
    } catch (e) {
      debugPrint('Uložení docházky selhalo: $e');
      if (!mounted) return;
      await _alert('Chyba', 'Nepodařilo se uložit docházku.');
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  Future<void> _sendReminder() async {
    final confirmed = await _confirm(
      title: 'Upozornit na docházku',
      message:
          'Odeslat notifikaci všem členům, kteří nemají vyplněnou docházku?',
      confirmText: 'Odeslat',
    );
    if (!confirmed || !mounted) return;

    setState(() => _isBusy = true);
    try {
      final message =
          await ref.read(eventDetailProvider(_args).notifier).sendReminder();
      if (!mounted) return;
      await _alert('Hotovo', message);
    } catch (e) {
      if (!mounted) return;
      await _alert('Chyba', 'Odeslání selhalo: $e');
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  Future<void> _cancelRehearsal() async {
    final input = await showDialog<({String? reason, bool notify})>(
      context: context,
      builder: (_) => const _CancelRehearsalDialog(),
    );
    if (input == null || !mounted) return;

    setState(() => _isBusy = true);
    try {
      await ref
          .read(eventDetailProvider(_args).notifier)
          .cancelRehearsal(reason: input.reason, notify: input.notify);
      if (!mounted) return;
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(
        content: Text(input.notify
            ? 'Zkouška zrušena, členové dostanou notifikaci.'
            : 'Zkouška zrušena.'),
      ));
    } catch (e) {
      if (!mounted) return;
      await _alert('Chyba', apiErrorText(e, 'Zkoušku se nepodařilo zrušit.'));
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  Future<void> _restoreRehearsal(RehearsalCancellation cancellation) async {
    final confirmed = await _confirm(
      title: 'Obnovit zkoušku',
      message: cancellation.isRange
          ? 'Zrušení platí pro celé období ${formatDate(DateTime.parse(cancellation.dateFrom))} – '
              '${formatDate(DateTime.parse(cancellation.dateTo))}. Obnovením se vrátí všechny zkoušky v něm.'
          : 'Zkouška se vrátí a docházka na ni půjde zase vyplnit.',
      confirmText: 'Obnovit',
    );
    if (!confirmed || !mounted) return;

    setState(() => _isBusy = true);
    try {
      await ref.read(eventDetailProvider(_args).notifier).restoreRehearsal();
    } catch (e) {
      if (!mounted) return;
      await _alert('Chyba', apiErrorText(e, 'Zkoušku se nepodařilo obnovit.'));
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  Future<void> _deleteEvent() async {
    final confirmed = await _confirm(
      title: 'Smazat akci',
      message: 'Opravdu chcete smazat tuto akci?',
      confirmText: 'Smazat',
    );
    if (!confirmed || !mounted) return;

    setState(() => _isBusy = true);
    try {
      await ref.read(eventDetailProvider(_args).notifier).deleteEvent();
      if (!mounted) return;
      context.pop();
    } catch (e) {
      debugPrint('Smazání akce selhalo: $e');
      if (!mounted) return;
      await _alert('Chyba', 'Nepodařilo se smazat akci.');
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  Future<void> _alert(String title, String message) {
    return showDialog<void>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text(title),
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

  Future<bool> _confirm({
    required String title,
    required String message,
    required String confirmText,
  }) async {
    final result = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text(title),
        content: Text(message),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(context).pop(false),
            child: const Text('Zrušit'),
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
}

/// Důvod a volba notifikace ke zrušení zkoušky. Vrací `null` při zpět.
class _CancelRehearsalDialog extends StatefulWidget {
  const _CancelRehearsalDialog();

  @override
  State<_CancelRehearsalDialog> createState() => _CancelRehearsalDialogState();
}

class _CancelRehearsalDialogState extends State<_CancelRehearsalDialog> {
  final _reason = TextEditingController();
  bool _notify = true;

  @override
  void dispose() {
    _reason.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return AlertDialog(
      title: const Text('Zrušit zkoušku'),
      content: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          TextField(
            controller: _reason,
            maxLength: 200,
            decoration: const InputDecoration(
              labelText: 'Důvod (nepovinný)',
              hintText: 'Např. Vánoce, málo lidí',
              border: OutlineInputBorder(),
            ),
          ),
          SwitchListTile(
            contentPadding: EdgeInsets.zero,
            title: const Text('Poslat notifikaci'),
            subtitle: const Text('Členům, kteří na zkoušku nemají „ne“.'),
            value: _notify,
            onChanged: (v) => setState(() => _notify = v),
          ),
        ],
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Zpět')),
        FilledButton(
          style: FilledButton.styleFrom(backgroundColor: DemizonColors.error, minimumSize: const Size(0, 40)),
          onPressed: () {
            final reason = _reason.text.trim();
            Navigator.pop(context, (reason: reason.isEmpty ? null : reason, notify: _notify));
          },
          child: const Text('Zrušit zkoušku'),
        ),
      ],
    );
  }
}
