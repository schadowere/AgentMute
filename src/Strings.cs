using System;
using System.Globalization;

namespace AIOverseer
{
    /// <summary>
    /// Lightweight zero-dependency EN/DE localization engine.
    /// Defaults to English for all non-German locales so global buyers get a native English UI out of the box.
    /// </summary>
    public static class L
    {
        private static string _langSetting = "auto";
        private static bool _isDe = DetectSystemGerman();

        public static bool IsGerman { get { return _isDe; } }
        public static string CurrentCode { get { return _isDe ? "de" : "en"; } }
        public static string Setting { get { return _langSetting; } }

        private static bool DetectSystemGerman()
        {
            try
            {
                return string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "de", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static void SetLanguage(string setting)
        {
            string norm = (setting ?? "auto").Trim().ToLowerInvariant();
            if (norm == "de" || norm == "deutsch" || norm == "german")
            {
                _langSetting = "de";
                _isDe = true;
            }
            else if (norm == "en" || norm == "english" || norm == "englisch")
            {
                _langSetting = "en";
                _isDe = false;
            }
            else
            {
                _langSetting = "auto";
                _isDe = DetectSystemGerman();
            }
        }

        public static string T(string en, string de)
        {
            return _isDe ? de : en;
        }

        public static string F(string enFmt, string deFmt, params object[] args)
        {
            return string.Format(_isDe ? deFmt : enFmt, args);
        }

        // Shared core tokens
        public static string MutedUpper { get { return T("MUTED", "STUMM"); } }
        public static string SoundOnUpper { get { return T("SOUND ON", "TON AN"); } }
        public static string MutedShort { get { return T("Muted", "Stumm"); } }
        public static string OnShort { get { return T("On", "An"); } }
        public static string OffWord { get { return T("Off", "Aus"); } }
        public static string Save { get { return T("Save", "Speichern"); } }
        public static string Cancel { get { return T("Cancel", "Abbrechen"); } }
        public static string Quit { get { return T("Quit", "Beenden"); } }
        public static string Ready { get { return T("Ready", "Bereit"); } }
        public static string Offline { get { return T("Offline", "Offline"); } }
        public static string Working { get { return T("Working...", "Arbeitet..."); } }
        public static string DoneWaiting { get { return T("Done / Waiting", "Fertig / Wartet auf dich"); } }
        public static string LocalTag { get { return T("Local", "Lokal"); } }
        public static string CacheTag { get { return T("Cache", "Cache"); } }
        public static string LiveTag { get { return T("Live", "Live"); } }
        public static string NotFound { get { return T("(not found)", "(nicht gefunden)"); } }
    }
}
