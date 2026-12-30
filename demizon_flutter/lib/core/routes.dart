/// Jediný zdroj pravdy pro cesty v aplikaci.
///
/// Protějšek `Demizon.Maui/AppRoutes.cs` — ale bez jeho omezení. Komentář
/// v MAUI verzi varoval, že route NESMÍ obsahovat "/", protože by Shell první
/// segment interpretoval jako tab. go_router tímto netrpí, takže cesty jsou
/// normální hierarchické URL.
abstract final class AppRoutes {
  static const splash = '/splash';
  static const login = '/login';

  static const attendance = '/attendance';
  static const attendanceOverview = '/attendance/overview';
  static const attendanceStats = '/attendance/stats';
  static const memberAttendanceDetail = '/attendance/member';

  static const events = '/events';
  static const eventDetail = '/events/:id';
  static const eventCreate = '/events/create';
  static const eventEdit = '/events/:id/edit';
  static const eventProgram = '/events/:id/program';

  static const dances = '/dances';
  static const danceDetail = '/dances/:id';
  static const danceNotation = '/dances/:id/notation';

  static const gallery = '/gallery';
  static const photoViewer = '/gallery/viewer';

  static const profile = '/profile';
  static const profileEdit = '/profile/edit';
  static const changePassword = '/profile/password';
  static const myCostumes = '/profile/costumes';

  /// Tab správce krojárky (jen pro roli `CostumeKeeper`).
  static const costumeStore = '/costume-store';

  /// Předávka a její detail jsou přes celou obrazovku, mimo taby — otevírá je
  /// profil člena, tab správce i notifikace.
  static const costumeHandover = '/costume-handover';
  static const costumeTransfer = '/costume-transfers/:id';

  /// Oznámení jsou mimo taby: vede k nim zvonek na Docházce i Akcích a notifikace.
  static const announcements = '/announcements';
  static const announcementCreate = '/announcements/create';

  static String announcementFor(int id) => '/announcements/$id';
  static String announcementEditFor(int id) => '/announcements/$id/edit';

  static String costumeTransferFor(int id) => '/costume-transfers/$id';
  static String costumeHandoverFor(String mode) => '$costumeHandover?mode=$mode';
  static String costumeDraftFor(int transferId) => '$costumeHandover?transfer=$transferId';

  static String eventDetailFor(int id) => '/events/$id';
  static String eventEditFor(int id) => '/events/$id/edit';
  static String eventProgramFor(int id) => '/events/$id/program';
  static String danceDetailFor(int id) => '/dances/$id';
  static String danceNotationFor(int id) => '/dances/$id/notation';
}
