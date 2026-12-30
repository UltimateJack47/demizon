import 'dart:async';

import 'package:firebase_core/firebase_core.dart';
import 'package:firebase_messaging/firebase_messaging.dart';
import 'package:flutter/foundation.dart';
import 'package:permission_handler/permission_handler.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../api/api_client.dart';
import '../../models/models.dart';

/// Klíč v `SharedPreferences` — stejný, jaký používalo MAUI
/// (`Preferences.Default.Get("notifications_enabled", false)`).
const kNotificationsPrefKey = 'notifications_enabled';

/// Platforma posílaná na server při registraci zařízení.
/// MAUI bylo jen pro Android a posílalo natvrdo `"android"`.
const kDevicePlatform = 'android';

/// Kanál, který musí sedět na `FcmService` (`ChannelId = "demizon_channel"`)
/// i na `MainActivity.EnsureNotificationChannel` v MAUI.
const kNotificationChannelId = 'demizon_channel';

/// Po odhlášení zbývá zrušit token zařízení. V úložišti, aby to přežilo ukončení aplikace.
const kRevokeDeviceTokenPrefKey = 'revoke_device_token';

/// Přepis `NotificationSyncService.SyncAsync`: srovná stav na serveru
/// s tím, co uživatel skutečně povolil v systému.
///
/// Best-effort — MAUI chybu jen logovalo. Bez Firebase (chybí
/// `google-services.json`) se tiše vrátí.
Future<void> syncDeviceRegistration(ApiClient api) => _exclusively(() async {
      // Když se zrušení teď nepovede, starý token dál platí a registrace ho na serveru převede na
      // přihlášeného člena. Značka zůstane a token se vymění příště.
      await _revokeIfMarked();

      final prefs = await SharedPreferences.getInstance();
      final savedPref = prefs.getBool(kNotificationsPrefKey) ?? false;
      final granted = await Permission.notification.isGranted;

      final token = await FirebaseMessaging.instance.getToken();
      if (token == null || token.isEmpty) return;

      final request = RegisterDeviceRequest(
        token: token,
        platform: kDevicePlatform,
      );

      if (savedPref && !granted) {
        await api.unregisterDevice(request);
        await prefs.setBool(kNotificationsPrefKey, false);
      } else if (savedPref && granted) {
        await api.registerDevice(request);
      }
    });

/// Poznamená, že session skončila a token zařízení se má zrušit.
Future<void> markDeviceTokenForRevocation() async {
  if (Firebase.apps.isEmpty) return;
  _marks++;
  try {
    final prefs = await SharedPreferences.getInstance();
    await prefs.setBool(kRevokeDeviceTokenPrefKey, true);
  } catch (e) {
    debugPrint('Zrušení tokenu zařízení se nepodařilo poznamenat: $e');
  }
}

/// Zruší token zařízení u Firebase, když si o to řeklo odhlášení. Server registraci smaže sám při
/// dalším odeslání; `DELETE /api/notifications/device` by chtěl platný JWT.
Future<void> revokeMarkedDeviceToken() => _exclusively(_revokeIfMarked);

int _marks = 0;

Future<void> _revokeIfMarked() async {
  final prefs = await SharedPreferences.getInstance();
  if (prefs.getBool(kRevokeDeviceTokenPrefKey) != true) return;

  final marks = _marks;
  try {
    await FirebaseMessaging.instance.deleteToken();
  } catch (e) {
    debugPrint('Token zařízení se nepodařilo zrušit, zkusí se to příště: $e');
    return;
  }
  // Další odhlášení během rušení má vlastní značku, tu smaže až jeho pokus.
  if (marks == _marks) await prefs.remove(kRevokeDeviceTokenPrefKey);
}

Future<void>? _running;

/// Rušení a registrace tokenu jdou po sobě, jinak by se zaregistroval token, který se právě ruší.
Future<void> _exclusively(Future<void> Function() action) async {
  if (Firebase.apps.isEmpty) return;

  final previous = _running;
  final finished = Completer<void>();
  _running = finished.future;
  try {
    await previous;
    await action();
  } catch (_) {
    // Synchronizace i rušení jsou best-effort.
  } finally {
    if (identical(_running, finished.future)) _running = null;
    finished.complete();
  }
}
