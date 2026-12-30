import 'package:demizon/core/api_errors.dart';
import 'package:demizon/core/theme.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'dance_detail_controller.dart';
import 'sheet_music_view.dart';

/// Noty tance. Protějšek `DanceNotationPage.razor`, jen bez úprav a tisku.
class DanceNotationScreen extends ConsumerStatefulWidget {
  const DanceNotationScreen({super.key, required this.danceId});

  final int danceId;

  @override
  ConsumerState<DanceNotationScreen> createState() => _DanceNotationScreenState();
}

class _DanceNotationScreenState extends ConsumerState<DanceNotationScreen> {
  static const _maxTranspose = 12;

  int _transpose = 0;

  String get _transposeText => switch (_transpose) {
        0 => 'Původní tónina',
        > 0 => 'Transpozice +$_transpose',
        _ => 'Transpozice −${-_transpose}',
      };

  @override
  Widget build(BuildContext context) {
    final detail = ref.watch(danceDetailProvider(widget.danceId));
    final notation = detail.hasError ? null : detail.valueOrNull?.dance.notation;
    final hasNotation = notation != null && notation.trim().isNotEmpty;

    return Scaffold(
      appBar: AppBar(
        title: const Text('Noty'),
        actions: [if (hasNotation) ..._transposeActions()],
      ),
      body: SafeArea(
        top: false,
        child: detail.when(
          skipLoadingOnRefresh: false,
          loading: () => const Center(child: CircularProgressIndicator()),
          error: (e, _) => _error(e),
          data: (data) => Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
                child: Text(
                  data.dance.name,
                  maxLines: 2,
                  overflow: TextOverflow.ellipsis,
                  style: TextStyle(
                    fontSize: 18,
                    fontWeight: FontWeight.bold,
                    color: context.palette.textPrimary,
                  ),
                ),
              ),
              Expanded(
                child: hasNotation
                    ? SheetMusicView(notation: notation, transpose: _transpose)
                    : Center(
                        child: Text(
                          'Noty zatím nejsou.',
                          style: TextStyle(color: context.palette.textSecondary),
                        ),
                      ),
              ),
            ],
          ),
        ),
      ),
    );
  }

  List<Widget> _transposeActions() => [
        IconButton(
          icon: const Icon(Icons.remove),
          tooltip: 'O půltón níž',
          onPressed: _transpose <= -_maxTranspose ? null : () => setState(() => _transpose--),
        ),
        // Pevná šířka, aby tlačítka při klepání neuhýbala.
        SizedBox(
          width: 96,
          child: FittedBox(
            fit: BoxFit.scaleDown,
            child: Text(
              _transposeText,
              style: TextStyle(fontSize: 13, color: context.palette.textPrimary),
            ),
          ),
        ),
        IconButton(
          icon: const Icon(Icons.add),
          tooltip: 'O půltón výš',
          onPressed: _transpose >= _maxTranspose ? null : () => setState(() => _transpose++),
        ),
      ];

  Widget _error(Object error) {
    final isMissing = error is DioException && error.response?.statusCode == 404;
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(20),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(
              isMissing ? 'Tanec neexistuje.' : apiErrorText(error, 'Noty se nepodařilo načíst.'),
              textAlign: TextAlign.center,
              style: const TextStyle(color: DemizonColors.error),
            ),
            if (!isMissing) ...[
              const SizedBox(height: 12),
              OutlinedButton.icon(
                icon: const Icon(Icons.refresh),
                label: const Text('Zkusit znovu'),
                onPressed: () => ref.invalidate(danceDetailProvider(widget.danceId)),
              ),
            ],
          ],
        ),
      ),
    );
  }
}
