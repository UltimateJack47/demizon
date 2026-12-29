import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'package:demizon/core/api_errors.dart';
import 'package:demizon/core/formatting.dart';
import 'package:demizon/core/invalidation.dart';
import 'package:demizon/core/providers.dart';
import 'package:demizon/core/theme.dart';
import 'package:demizon/models/models.dart';

/// Přepis `Demizon.Maui/Pages/CreateEventPage.xaml` + `CreateEventViewModel.cs`.
///
/// Formulář je krátký a nemá žádný stav mimo obrazovku, takže si ho drží
/// sám widget — Riverpod se používá jen pro API klienta a pro invalidaci
/// seznamu akcí po uložení.
class CreateEventScreen extends ConsumerStatefulWidget {
  const CreateEventScreen({super.key});

  @override
  ConsumerState<CreateEventScreen> createState() => _CreateEventScreenState();
}

class _CreateEventScreenState extends ConsumerState<CreateEventScreen> {
  final _nameController = TextEditingController();
  final _placeController = TextEditingController();
  final _informationController = TextEditingController();
  final _meetingPlaceController = TextEditingController();
  final _costumeNoteController = TextEditingController();

  late DateTime _dateFromDate = _today;
  TimeOfDay _dateFromTime = const TimeOfDay(hour: 18, minute: 0);
  late DateTime _dateToDate = _today;
  TimeOfDay _dateToTime = const TimeOfDay(hour: 20, minute: 0);
  DateTime? _meetingAt;

  bool _isBusy = false;
  String? _errorMessage;

  static DateTime get _today {
    final now = DateTime.now();
    return DateTime(now.year, now.month, now.day);
  }

  DateTime get _dateFrom => _combine(_dateFromDate, _dateFromTime);
  DateTime get _dateTo => _combine(_dateToDate, _dateToTime);

  static DateTime _combine(DateTime date, TimeOfDay time) =>
      DateTime(date.year, date.month, date.day, time.hour, time.minute);

  @override
  void dispose() {
    _nameController.dispose();
    _placeController.dispose();
    _informationController.dispose();
    _meetingPlaceController.dispose();
    _costumeNoteController.dispose();
    super.dispose();
  }

  Future<void> _create() async {
    setState(() => _errorMessage = null);

    final name = _nameController.text;
    if (name.trim().isEmpty) {
      setState(() => _errorMessage = 'Název akce je povinný.');
      return;
    }

    if (!_dateFrom.isBefore(_dateTo)) {
      setState(
        () => _errorMessage = 'Datum začátku musí být před datem konce.',
      );
      return;
    }

    if (_meetingAt?.isAfter(_dateFrom) ?? false) {
      setState(() => _errorMessage = 'Sraz nemůže být po začátku akce.');
      return;
    }

    setState(() => _isBusy = true);
    try {
      final place = _placeController.text.trim();
      final meetingPlace = _meetingPlaceController.text.trim();
      final costumeNote = _costumeNoteController.text.trim();
      final information = _informationController.text.trim();
      await ref.read(apiClientProvider).createEvent(
            CreateEventRequest(
              name: name.trim(),
              dateFrom: _dateFrom,
              dateTo: _dateTo,
              place: place.isEmpty ? null : place,
              recurrence: 'None',
              information: information.isEmpty ? null : information,
              meetingAt: _meetingAt,
              meetingPlace: meetingPlace.isEmpty ? null : meetingPlace,
              costumeNote: costumeNote.isEmpty ? null : costumeNote,
            ),
          );

      // Protějšek WeakReferenceMessenger.Send(new EventsChangedMessage()).
      invalidateAttendanceViews(ref.invalidate);
      if (!mounted) return;
      context.pop();
    } catch (e) {
      setState(
        () => _errorMessage = apiErrorText(e, 'Nepodařilo se vytvořit akci.'),
      );
    } finally {
      if (mounted) setState(() => _isBusy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: const Text('Nová akce')),
      body: SingleChildScrollView(
        padding: const EdgeInsets.all(20),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            EventFormField(
              label: 'Název akce',
              child: TextField(
                controller: _nameController,
                enabled: !_isBusy,
                decoration: const InputDecoration(
                  hintText: 'Např. Zkoušky, Vystoupení...',
                  border: InputBorder.none,
                  filled: false,
                ),
              ),
            ),
            const SizedBox(height: 16),
            EventFormField(
              label: 'Začátek',
              child: EventDateTimeRow(
                date: _dateFromDate,
                time: _dateFromTime,
                // MinimumDate="{x:Static sys:DateTime.Today}"
                firstDate: _today,
                onDateChanged: (value) => setState(() {
                  _meetingAt = moveMeeting(_meetingAt, _dateFromDate, value);
                  _dateFromDate = value;
                  // CreateEventViewModel.OnDateFromDateChanged
                  if (_dateToDate.isBefore(value)) _dateToDate = value;
                }),
                onTimeChanged: (value) => setState(() => _dateFromTime = value),
              ),
            ),
            const SizedBox(height: 16),
            EventFormField(
              label: 'Konec',
              child: EventDateTimeRow(
                date: _dateToDate,
                time: _dateToTime,
                // MinimumDate="{Binding DateFromDate}"
                firstDate: _dateFromDate,
                onDateChanged: (value) => setState(() => _dateToDate = value),
                onTimeChanged: (value) => setState(() => _dateToTime = value),
              ),
            ),
            const SizedBox(height: 16),
            EventFormField(
              label: 'Místo (volitelné)',
              child: TextField(
                controller: _placeController,
                enabled: !_isBusy,
                decoration: const InputDecoration(
                  hintText: 'Např. Sokolovna, Sál...',
                  border: InputBorder.none,
                  filled: false,
                ),
              ),
            ),
            const SizedBox(height: 16),
            EventInstructionFields(
              meetingAt: _meetingAt,
              dateFrom: _dateFrom,
              onMeetingChanged: (value) => setState(() => _meetingAt = value),
              meetingPlaceController: _meetingPlaceController,
              costumeNoteController: _costumeNoteController,
              enabled: !_isBusy,
            ),
            const SizedBox(height: 16),
            EventFormField(
              label: 'Informace (volitelné)',
              child: TextField(
                controller: _informationController,
                enabled: !_isBusy,
                minLines: 3,
                maxLines: null,
                keyboardType: TextInputType.multiline,
                decoration: const InputDecoration(
                  hintText: 'Např. doprava, program...',
                  border: InputBorder.none,
                  filled: false,
                ),
              ),
            ),
            if (_errorMessage != null) ...[
              const SizedBox(height: 16),
              Text(
                _errorMessage!,
                style: const TextStyle(
                  color: DemizonColors.error,
                  fontSize: 14,
                ),
              ),
            ],
            const SizedBox(height: 24),
            FilledButton(
              onPressed: _isBusy ? null : _create,
              child: const Text('Vytvořit akci'),
            ),
            const SizedBox(height: 20),
            if (_isBusy)
              const Center(child: CircularProgressIndicator()),
          ],
        ),
      ),
    );
  }
}

/// Popisek + karta s obsahem — v XAML `Label(CaptionLabel)` nad `CardBorder`.
/// Sdílí ji i `EditEventScreen`.
class EventFormField extends StatelessWidget {
  const EventFormField({
    super.key,
    required this.label,
    required this.child,
    this.padding = const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
  });

  final String label;
  final Widget child;
  final EdgeInsets padding;

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          label,
          style: TextStyle(
            fontSize: 13,
            color: context.palette.textSecondary,
          ),
        ),
        const SizedBox(height: 4),
        Card(
          margin: EdgeInsets.zero,
          child: Padding(padding: padding, child: child),
        ),
      ],
    );
  }
}

/// Sraz posunutý o stejný počet dní jako začátek akce, čas zůstává.
/// Sdílí ji i `EditEventScreen`.
DateTime? moveMeeting(DateTime? meetingAt, DateTime oldStart, DateTime newStart) {
  if (meetingAt == null) return null;
  // V UTC: místní den při změně času nemá 24 hodin a rozdíl by o den ujel.
  final days = DateTime.utc(newStart.year, newStart.month, newStart.day)
      .difference(DateTime.utc(oldStart.year, oldStart.month, oldStart.day))
      .inDays;
  return DateTime(
    meetingAt.year,
    meetingAt.month,
    meetingAt.day + days,
    meetingAt.hour,
    meetingAt.minute,
  );
}

/// Sraz, místo srazu a kroj. Sdílí je i `EditEventScreen`.
class EventInstructionFields extends StatelessWidget {
  const EventInstructionFields({
    super.key,
    required this.meetingAt,
    required this.dateFrom,
    required this.onMeetingChanged,
    required this.meetingPlaceController,
    required this.costumeNoteController,
    required this.enabled,
  });

  final DateTime? meetingAt;

  /// Začátek akce, ze kterého se sraz předvyplní.
  final DateTime dateFrom;
  final ValueChanged<DateTime?> onMeetingChanged;
  final TextEditingController meetingPlaceController;
  final TextEditingController costumeNoteController;
  final bool enabled;

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        EventFormField(label: 'Sraz (volitelné)', child: _meetingRow()),
        const SizedBox(height: 16),
        EventFormField(
          label: 'Místo srazu (volitelné)',
          child: _textField(meetingPlaceController, 'Např. u kulturáku...'),
        ),
        const SizedBox(height: 16),
        EventFormField(
          label: 'Kroj (volitelné)',
          child: _textField(
            costumeNoteController,
            'Např. ženy kopanický, muži bez vesty...',
          ),
        ),
      ],
    );
  }

  Widget _meetingRow() {
    final value = meetingAt;
    if (value == null) {
      return SizedBox(
        width: double.infinity,
        child: TextButton(
          onPressed: enabled ? () => onMeetingChanged(dateFrom) : null,
          child: const Text('Nastavit sraz'),
        ),
      );
    }
    return Row(
      children: [
        Expanded(
          child: EventDateTimeRow(
            date: value,
            time: TimeOfDay.fromDateTime(value),
            onDateChanged: (d) => onMeetingChanged(
              DateTime(d.year, d.month, d.day, value.hour, value.minute),
            ),
            onTimeChanged: (t) => onMeetingChanged(
              DateTime(value.year, value.month, value.day, t.hour, t.minute),
            ),
          ),
        ),
        IconButton(
          tooltip: 'Smazat sraz',
          icon: const Icon(Icons.close),
          onPressed: enabled ? () => onMeetingChanged(null) : null,
        ),
      ],
    );
  }

  Widget _textField(TextEditingController controller, String hint) {
    return TextField(
      controller: controller,
      enabled: enabled,
      minLines: 1,
      maxLines: null,
      decoration: InputDecoration(
        hintText: hint,
        border: InputBorder.none,
        filled: false,
      ),
    );
  }
}

/// Dvojice `DatePicker` + `TimePicker` vedle sebe.
class EventDateTimeRow extends StatelessWidget {
  const EventDateTimeRow({
    super.key,
    required this.date,
    required this.time,
    required this.onDateChanged,
    required this.onTimeChanged,
    this.firstDate,
  });

  final DateTime date;
  final TimeOfDay time;
  final ValueChanged<DateTime> onDateChanged;
  final ValueChanged<TimeOfDay> onTimeChanged;
  final DateTime? firstDate;

  @override
  Widget build(BuildContext context) {
    return Row(
      children: [
        Expanded(
          child: TextButton(
            onPressed: () async {
              final first = firstDate ?? DateTime(2000);
              final picked = await showDatePicker(
                context: context,
                initialDate: date.isBefore(first) ? first : date,
                firstDate: first,
                // Bez `firstDate` sahá výběr od roku 2000, konec proto počítáme i od data.
                lastDate: DateTime(
                  (date.isBefore(first) ? first : date).year + 5,
                ),
              );
              if (picked != null) onDateChanged(picked);
            },
            child: Text(formatDate(date)),
          ),
        ),
        const SizedBox(width: 12),
        Expanded(
          child: TextButton(
            onPressed: () async {
              final picked = await showTimePicker(
                context: context,
                initialTime: time,
              );
              if (picked != null) onTimeChanged(picked);
            },
            // formatTime očekává DateTime, proto skládáme datum + čas.
            child: Text(
              formatTime(
                DateTime(
                  date.year,
                  date.month,
                  date.day,
                  time.hour,
                  time.minute,
                ),
              ),
            ),
          ),
        ),
      ],
    );
  }
}
