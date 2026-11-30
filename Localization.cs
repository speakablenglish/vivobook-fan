using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace VivobookFan
{
    internal enum TextId
    {
        None,
        Language, Title, Model, UnknownModel, Fan1, Fan2, Temperature, TemperatureSource, Rpm, NoReading,
        CoolingProfile, Standard, Quiet, Performance, FullSpeed, ProfileBoth, ProfileChanging, ProfileSelected,
        ProfileFailed, ManualTitle, Connect, ConnectDescription, CheckingFans, ConnectHint, FanReadUnavailable,
        FanPercent, Apply, BothMax, Automatic, ReadingSensors, LastReading, ManualPrompt,
        AutomaticEnabled, ManualEnded, TemperatureMissingAuto, TemperatureHighAuto, ReadInterruptedAuto,
        SupportedModel, BiosRequired, ProfileFormat, UnavailableProfile, FirmwareRejected, DriverError,
        DriverUnavailable, DriverRejected, IncompleteResponse, AdministratorRequired, WmiUnavailable, WmiFailed,
        WmiResponseSize, FanFormat, FanReadFailed, ModeFormat, WriteNotConfirmed, ManualAlreadyActive,
        ManualNotConfirmed, ManualModeChanged, InvalidPercent, SessionInUse, AutoNotConfirmed, InvalidSession,
        WorkerNotConnected, UacCanceled, DriverTimeout, UnexpectedError,
        OpenPanel, SpeedPresets, PresetQuiet, PresetEveryday, PresetPerformance, PresetMaximum,
        Animations, ExitApp, SharedCooling, CpuTemperature, GpuTemperature, TemperaturePeak,
        NpuTemperature, RamTemperatureUnavailable, FanStoppedAuto,
        DashboardOverview, DashboardProfiles, DashboardControls
    }

    internal sealed record AppLanguage(string Name, CultureInfo Culture)
    {
        public override string ToString() => Name;
    }

    internal readonly record struct AppMessage(TextId Id, string Detail = "")
    {
        internal bool IsEmpty => Id == TextId.None;
        internal string Format(AppLanguage language = null) => Localization.Text(language, Id, Detail ?? "");

        internal static AppMessage FromException(Exception error)
        {
            Trace.WriteLine(error);
            return error switch
            {
                AppException failure => failure.Status,
                Win32Exception systemError => new AppMessage(TextId.DriverError,
                    systemError.NativeErrorCode.ToString(CultureInfo.InvariantCulture)),
                _ => new AppMessage(TextId.UnexpectedError)
            };
        }
    }

    internal sealed class AppException : IOException
    {
        internal AppMessage Status { get; }

        internal AppException(TextId id, string detail = "", Exception inner = null)
            : base(new AppMessage(id, detail).Format(), inner)
        {
            Status = new AppMessage(id, detail);
        }
    }

    internal static class Localization
    {
        internal static readonly IReadOnlyList<AppLanguage> Languages = Array.AsReadOnly(new[]
        {
            new AppLanguage("Polski", CultureInfo.GetCultureInfo("pl-PL")),
            new AppLanguage("English", CultureInfo.GetCultureInfo("en-US")),
            new AppLanguage("Español", CultureInfo.GetCultureInfo("es-419")),
            new AppLanguage("简体中文", CultureInfo.GetCultureInfo("zh-CN")),
            new AppLanguage("हिन्दी", CultureInfo.GetCultureInfo("hi-IN")),
            new AppLanguage("العربية", CultureInfo.GetCultureInfo("ar-SA")),
            new AppLanguage("Français", CultureInfo.GetCultureInfo("fr-FR")),
            new AppLanguage("Português (Brasil)", CultureInfo.GetCultureInfo("pt-BR"))
        });

        private static readonly Dictionary<TextId, string[]> Translations = ReadTranslations();

        internal static string Text(AppLanguage language, TextId id, params object[] arguments)
        {
            if (id == TextId.None)
                return "";
            language ??= Languages[0];
            int index = 0;
            while (index < Languages.Count && Languages[index] != language)
                index++;
            if (index == Languages.Count)
                index = 0;
            string[] entry = Translations.TryGetValue(id, out var translated) ? translated : Translations[TextId.UnexpectedError];
            return String.Format(language.Culture, entry[index], arguments);
        }

        private static Dictionary<TextId, string[]> ReadTranslations()
        {
            using var stream = typeof(Localization).Assembly.GetManifestResourceStream("VivobookFan.Translations");
            using var reader = new StreamReader(stream);
            var entries = new Dictionary<TextId, string[]>();
            while (reader.ReadLine() is string line)
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] fields = line.Split('|');
                if (fields.Length != Languages.Count + 1 || !Enum.TryParse(fields[0], out TextId id))
                    throw new InvalidDataException("Invalid translation row: " + fields[0]);
                entries.Add(id, fields[1..]);
            }
            return entries;
        }
    }

    internal static class AppSettings
    {
        private const string Key = @"HKEY_CURRENT_USER\Software\VivobookFan";

        internal static AppLanguage LoadLanguage()
        {
            string saved = Read("Language", "") as string;
            foreach (AppLanguage language in Localization.Languages)
                if (language.Culture.Name == saved)
                    return language;
            return Localization.Languages[0];
        }

        internal static void SaveLanguage(AppLanguage language) => Write("Language", language.Culture.Name);
        internal static bool LoadAnimations() => !Equals(Read("Animations", 1), 0);
        internal static void SaveAnimations(bool enabled) => Write("Animations", enabled ? 1 : 0);

        private static object Read(string name, object fallback)
        {
            try { return Registry.GetValue(Key, name, fallback); }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
            {
                Trace.WriteLine(error);
                return fallback;
            }
        }

        private static void Write(string name, object value)
        {
            try { Registry.SetValue(Key, name, value); }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
            {
                Trace.WriteLine(error);
            }
        }
    }
}
