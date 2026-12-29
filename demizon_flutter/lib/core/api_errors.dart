import 'dart:io';

import 'package:dio/dio.dart';

/// Server neodpověděl (bez signálu, výpadek, vypršený čas). Odpověď s chybou sem nepatří.
bool isConnectionFailure(DioException error) =>
    error.response == null &&
    switch (error.type) {
      DioExceptionType.connectionError ||
      DioExceptionType.connectionTimeout ||
      DioExceptionType.sendTimeout ||
      DioExceptionType.receiveTimeout =>
        true,
      // Spojení přerušené uprostřed odpovědi Dio jinak nerozlišuje.
      _ => error.error is IOException,
    };

/// Text chyby pro uživatele: server posílá `{ error }` česky, jinak obecná hláška.
String apiErrorText(Object error, String fallback) {
  if (error is DioException) {
    final data = error.response?.data;
    if (data is Map && data['error'] is String) return data['error'] as String;
    if (error.type == DioExceptionType.connectionError ||
        error.type == DioExceptionType.connectionTimeout ||
        error.type == DioExceptionType.receiveTimeout) {
      return 'Nepodařilo se spojit se serverem.';
    }
  }
  return fallback;
}
