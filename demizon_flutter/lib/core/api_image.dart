import 'dart:async';
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:flutter/painting.dart';

import '../api/api_client.dart';

/// Fotka z `GET /api/files/{id}/image` stažená přes [ApiClient].
///
/// `Image.network` token nepošle a neumí ho obnovit, takže neveřejné fotky končily na 404. Tady obojí
/// řeší `AuthInterceptor` a token jde jen na adresu API. Proti `Image.memory` nad providerem zůstává
/// obrázek v `ImageCache` Flutteru, takže se při posouvání nestahuje znovu.
@immutable
class ApiImage extends ImageProvider<ApiImage> {
  const ApiImage(this.api, this.fileId, {this.thumbnail = false});

  final ApiClient api;
  final int fileId;
  final bool thumbnail;

  @override
  Future<ApiImage> obtainKey(ImageConfiguration configuration) =>
      SynchronousFuture(this);

  @override
  ImageStreamCompleter loadImage(ApiImage key, ImageDecoderCallback decode) =>
      MultiFrameImageStreamCompleter(
        codec: _load(decode),
        scale: 1,
        debugLabel: 'ApiImage($fileId, thumbnail: $thumbnail)',
      );

  Future<ui.Codec> _load(ImageDecoderCallback decode) async {
    try {
      final response = await api.getFileImage(fileId, thumbnail ? 'thumb' : 'full');
      final bytes = Uint8List.fromList(response.data);
      return await decode(await ui.ImmutableBuffer.fromUint8List(bytes));
    } catch (_) {
      // Neúspěch by jinak v cache zůstal a fotka by se už nikdy nezkusila načíst znovu.
      scheduleMicrotask(() => PaintingBinding.instance.imageCache.evict(this));
      rethrow;
    }
  }

  @override
  bool operator ==(Object other) =>
      other is ApiImage &&
      other.api == api &&
      other.fileId == fileId &&
      other.thumbnail == thumbnail;

  @override
  int get hashCode => Object.hash(api, fileId, thumbnail);
}
