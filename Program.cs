using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VivobookFan
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--fan-worker")
            {
                if (args.Length != 3 || !UInt32.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint parent) || parent == 0)
                    return 1;
                try { return FanSession.RunWorker(args[1], parent); }
                catch (Exception error) { Trace.WriteLine(error); return 1; }
            }
            if (args.Length == 2 && (args[0] == "--fan-diagnose" || args[0] == "--fan-diagnose-admin"))
                return DiagnoseFans(args[0] == "--fan-diagnose-admin", args[1]);

            var hardware = new Hardware();
            if (args.Length == 2 && args[0] == "--diagnose")
            {
                CoolingReading reading = hardware.Read();
                string diagnostic = String.Format(CultureInfo.InvariantCulture,
                    "Model: {0}\r\nProces 64-bit: {1}\r\nProfile ASUS: {2}\r\nFAN1 RPM: {3}\r\nTemperatura strefy (°C): {4:F1}\r\nStatus: {5}\r\nTemperatura CPU (°C): {6:F1}\r\nTemperatura GPU (°C): {7:F1}\r\nTemperatura strefy NPU/CDSP (°C): {8:F1}\r\nRAM: {9}\r\n",
                    String.IsNullOrEmpty(hardware.Model) ? Localization.Text(null, TextId.UnknownModel) : hardware.Model,
                    Environment.Is64BitProcess, reading.ProfilesAvailable,
                    reading.FanRpm, reading.Temperature, reading.HardwareMessage.IsEmpty ? "OK" : reading.HardwareMessage.Format(),
                    reading.CpuTemperature, reading.GpuTemperature, reading.NpuTemperature,
                    Localization.Text(null, TextId.RamTemperatureUnavailable));
                File.WriteAllText(args[1], diagnostic, Encoding.UTF8);
                return reading.ProfilesAvailable ? 0 : 1;
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var window = new FanWindow(hardware))
            {
                window.ShowTrayIcon();
                Application.Run(window);
            }
            return 0;
        }

        private static int DiagnoseFans(bool elevated, string path)
        {
            try
            {
                using (var session = FanSession.Connect(elevated))
                {
                    FanReport report = session.Request(FanCommand.Read);
                    string result = String.Format(CultureInfo.InvariantCulture,
                        "Kontekst={0}\r\nDostęp={1}\r\nLiczba={2}\r\nKanał1RPM={3}\r\nKanał2RPM={4}\r\nStatus={5}\r\n",
                        elevated ? "administrator" : "użytkownik", report.Available, report.Count,
                        report.First, report.Second, report.Message.Format());
                    File.WriteAllText(path, result, Encoding.UTF8);
                    return report.Available ? 0 : 2;
                }
            }
            catch (Exception error)
            {
                File.WriteAllText(path, error.Message + Environment.NewLine, Encoding.UTF8);
                return 1;
            }
        }
    }

    internal sealed partial class FanWindow : Form
    {
        private readonly Hardware hardware;
        private readonly Timer refreshTimer;
        private readonly Label rpmValue;
        private readonly Label secondRpmValue;
        private readonly Label secondRpmNote;
        private readonly Label temperatureValue;
        private readonly Label cpuTemperatureValue;
        private readonly Label gpuTemperatureValue;
        private readonly Label npuTemperatureValue;
        private readonly Label ramTemperatureValue;
        private readonly Label status;
        private readonly Label commandStatus;
        private readonly Label manualStatus;
        private readonly Label modelLabel;
        private readonly Label firstPercentLabel;
        private readonly Label secondPercentLabel;
        private readonly Button languagePicker;
        private readonly ContextMenuStrip languageMenu;
        private readonly FanAirflowView airflowView;
        private readonly Button connectButton;
        private readonly Control manualControls;
        private readonly Button[] profileButtons = new Button[4];
        private readonly NumericUpDown firstPercent;
        private readonly NumericUpDown secondPercent;
        private readonly Button applyManualButton;
        private readonly Button fullSpeedButton;
        private readonly Button automaticButton;
        private readonly Dictionary<Control, TextId> localizedControls = new();
        private AppLanguage language;
        private CoolingReading lastReading;
        private DateTime lastReadingAt;
        private TextId profileMessage = TextId.ProfileBoth;
        private CoolingProfile requestedProfile;
        private AppMessage profileError;
        private AppMessage manualMessage = new(TextId.CheckingFans);
        private FanSession manualSession;
        private FanReport manualReport;
        private bool refreshing;
        private bool changingProfile;
        private bool changingManual;
        private bool elevatedProbeFailed;
        private bool profilesAvailable;
        private CoolingProfile? lastProfile;

        private static TextId ProfileText(CoolingProfile profile)
        {
            switch (profile)
            {
                case CoolingProfile.Standard: return TextId.Standard;
                case CoolingProfile.Quiet: return TextId.Quiet;
                case CoolingProfile.Performance: return TextId.Performance;
                default: return TextId.FullSpeed;
            }
        }

        private string Txt(TextId id, params object[] arguments) => Localization.Text(language, id, arguments);

        private T Localize<T>(T control, TextId id) where T : Control
        {
            localizedControls.Add(control, id);
            control.Text = Txt(id);
            return control;
        }

        private void ApplyLanguage(AppLanguage selected)
        {
            language = selected;
            SuspendLayout();
            RightToLeft = selected.Culture.TextInfo.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
            languagePicker.Text = selected.Name + "  ▾";
            languageMenu.RightToLeft = RightToLeft;
            foreach (ToolStripMenuItem item in languageMenu.Items)
                item.Checked = Equals(item.Tag, selected);
            foreach (var entry in localizedControls)
                entry.Key.Text = Txt(entry.Value);
            languagePicker.AccessibleName = Txt(TextId.Language);
            UpdateModelLabel();
            rpmValue.AccessibleName = Txt(TextId.Fan1);
            secondRpmValue.AccessibleName = Txt(TextId.Fan2);
            temperatureValue.AccessibleName = Txt(TextId.TemperatureSource);
            cpuTemperatureValue.AccessibleName = Txt(TextId.CpuTemperature);
            gpuTemperatureValue.AccessibleName = Txt(TextId.GpuTemperature);
            npuTemperatureValue.AccessibleName = Txt(TextId.NpuTemperature);
            ramTemperatureValue.AccessibleName = Txt(TextId.RamTemperatureUnavailable);
            var temperatureAlignment = RightToLeft == RightToLeft.Yes
                ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;
            cpuTemperatureValue.TextAlign = gpuTemperatureValue.TextAlign =
                npuTemperatureValue.TextAlign = ramTemperatureValue.TextAlign = temperatureAlignment;
            airflowView.SetFanNames(Txt(TextId.Fan1), Txt(TextId.Fan2), RightToLeft == RightToLeft.Yes);
            firstPercent.AccessibleName = firstPercentLabel.Text =
                Txt(TextId.FanPercent, Txt(TextId.Fan1), FanSession.MinimumLeftPercent);
            secondPercent.AccessibleName = secondPercentLabel.Text =
                Txt(TextId.FanPercent, Txt(TextId.Fan2), FanSession.MinimumRightPercent);
            connectButton.AccessibleDescription = Txt(TextId.ConnectDescription);
            RenderTrayText();
            RenderReadings();
            RenderProfileStatus();
            RenderManualStatus();
            ResumeLayout(true);
        }

        private void UpdateModelLabel()
        {
            string diagonal = 15.6.ToString("0.0", language.Culture);
            modelLabel.Text = hardware.Model == "S5507QAD"
                ? $"ASUS Vivobook S 15 · {diagonal}″ · Snapdragon X Elite"
                : String.IsNullOrEmpty(hardware.Model) ? Txt(TextId.UnknownModel) : Txt(TextId.Model, hardware.Model);
            if (hardware.Model is "S5507QA" or "S5507QAD")
            {
                string sharedCooling = Txt(TextId.SharedCooling);
                modelLabel.AccessibleDescription = hardware.Model + " · " + sharedCooling;
                if (compactDashboard != true)
                    modelLabel.Text += " · " + sharedCooling;
            }
        }

        private async Task RefreshReading()
        {
            if (refreshing)
                return;
            refreshing = true;
            try
            {
                await ReadAndDisplay();
            }
            finally
            {
                refreshing = false;
                if (!IsDisposed)
                    UpdateButtons();
            }
        }

        private async Task ReadAndDisplay()
        {
            CoolingReading reading = await Task.Run(() => hardware.Read());
            if (IsDisposed)
                return;

            profilesAvailable = reading.ProfilesAvailable;
            lastReading = reading;
            lastReadingAt = DateTime.Now;
            RenderReadings();

            FanSession current = manualSession;
            if (current != null && !changingManual)
                await ReadManual(current);
        }

        private void RenderReadings()
        {
            bool bothFans = manualReport?.Available == true;
            int left = bothFans ? manualReport.First : lastReading?.FanRpm ?? -1;
            int right = bothFans ? manualReport.Second : -1;
            rpmValue.Text = FormatRpm(left);
            secondRpmValue.Text = FormatRpm(right);
            airflowView.SetSpeeds(left, right);
            UpdateTraySpeeds(left, right);
            secondRpmNote.Text = Txt(bothFans ? TextId.Rpm : TextId.NoReading);
            cpuTemperatureValue.Text = FormatTemperature(lastReading?.CpuTemperature);
            gpuTemperatureValue.Text = FormatTemperature(lastReading?.GpuTemperature);
            npuTemperatureValue.Text = FormatTemperature(lastReading?.NpuTemperature);
            temperatureValue.Text = Txt(TextId.TemperaturePeak, FormatTemperature(lastReading?.Temperature));
            if (lastReading == null)
                status.Text = Txt(TextId.ReadingSensors);
            else
            {
                AppMessage hardwareMessage = lastReading.HardwareMessage;
                status.Text = hardwareMessage.IsEmpty
                    ? Txt(TextId.LastReading, lastReadingAt.ToString("T", language.Culture))
                    : hardwareMessage.Format(language);
                status.ForeColor = hardwareMessage.IsEmpty ? Accent : ErrorColor;
            }
        }

        private string FormatTemperature(double? temperature) => temperature.HasValue
            ? temperature.Value.ToString("0.0", language.Culture) + " °C"
            : "—";

        private void RenderProfileStatus()
        {
            commandStatus.ForeColor = profileMessage == TextId.ProfileFailed ? ErrorColor : Muted;
            string detail = profileMessage == TextId.ProfileFailed
                ? profileError.Format(language)
                : Txt(ProfileText(requestedProfile));
            commandStatus.Text = Txt(profileMessage, detail);
        }

        private async Task ChangeProfile(CoolingProfile profile)
        {
            if (changingProfile || changingManual || !profilesAvailable || manualReport?.Manual == true)
                return;

            changingProfile = true;
            requestedProfile = profile;
            profileMessage = TextId.ProfileChanging;
            UpdateButtons();
            RenderProfileStatus();
            try
            {
                await Task.Run(() => hardware.Apply(profile));
                if (IsDisposed)
                    return;

                lastProfile = profile;
                profileMessage = TextId.ProfileSelected;
                RenderProfileStatus();
            }
            catch (Exception error)
            {
                if (IsDisposed)
                    return;

                profileError = AppMessage.FromException(error);
                profileMessage = TextId.ProfileFailed;
                RenderProfileStatus();
            }
            finally
            {
                changingProfile = false;
                if (!IsDisposed)
                    UpdateButtons();
            }
        }

        private void UpdateButtons()
        {
            bool manualActive = manualReport?.Manual == true;
            for (int i = 0; i < profileButtons.Length; i++)
            {
                Button button = profileButtons[i];
                button.Enabled = profilesAvailable && !changingProfile && !changingManual && !manualActive;
                ((FanButton)button).SetSelected(lastProfile == (CoolingProfile)i);
            }
            bool ready = manualSession != null && manualReport != null && manualReport.Available;
            manualControls.Visible = ready || manualActive;
            bool idle = !changingManual && !changingProfile;
            firstPercent.Enabled = secondPercent.Enabled = applyManualButton.Enabled = fullSpeedButton.Enabled = ready && idle;
            automaticButton.Enabled = manualActive && idle;
            bool canConnect = manualSession == null && !elevatedProbeFailed && AsusWmiFans.IsSupportedMachine;
            connectButton.Visible = canConnect;
            connectButton.Enabled = !changingManual && !changingProfile;
            UpdateTrayActions(canConnect, ready, manualActive, idle);
        }

        private async Task ConnectManual(bool elevated)
        {
            if (changingManual || manualSession != null)
                return;

            changingManual = true;
            UpdateButtons();
            SetManualStatus(new AppMessage(TextId.CheckingFans), Muted);
            FanSession candidate = null;
            try
            {
                candidate = await Task.Run(() => FanSession.Connect(elevated));
                FanSession connected = candidate;
                FanReport report = await Task.Run(() => connected.Request(FanCommand.Read));
                if (IsDisposed)
                    return;

                if (report.Available)
                {
                    manualSession = candidate;
                    candidate = null;
                    ShowManualReport(report);
                }
                else
                {
                    elevatedProbeFailed |= elevated;
                    AppMessage notice = elevated && !report.Message.IsEmpty
                        ? report.Message : new AppMessage(elevated ? TextId.FanReadUnavailable : TextId.ConnectHint);
                    SetManualStatus(notice, elevated ? ErrorColor : Muted);
                    Trace.WriteLine(report.Message.Format());
                }
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                    SetManualStatus(AppMessage.FromException(error), ErrorColor);
            }
            finally
            {
                if (candidate != null)
                    candidate.Dispose();
                changingManual = false;
                if (!IsDisposed)
                    UpdateButtons();
            }
        }

        private async Task ReadManual(FanSession current)
        {
            try
            {
                FanReport report = await Task.Run(() => current.Request(FanCommand.Read));
                if (!IsDisposed && current == manualSession && !changingManual)
                    ShowManualReport(report);
            }
            catch (Exception error)
            {
                if (!IsDisposed && current == manualSession)
                    LoseManualSession(error);
            }
        }

        private async Task ChangeFanSpeed(FanCommand command, int first = 0, int second = 0)
        {
            FanSession current = manualSession;
            if (changingManual || changingProfile || current == null)
                return;

            changingManual = true;
            UpdateButtons();
            try
            {
                FanReport report = await Task.Run(() => current.Request(command, first, second));
                if (!IsDisposed && current == manualSession)
                    ShowManualReport(report);
            }
            catch (Exception error)
            {
                if (!IsDisposed && current == manualSession)
                    LoseManualSession(error);
            }
            finally
            {
                changingManual = false;
                if (!IsDisposed)
                    UpdateButtons();
            }
        }

        private string FormatRpm(int rpm)
        {
            return rpm < 0 ? "—" : rpm.ToString("N0", language.Culture);
        }

        private void ShowManualReport(FanReport report)
        {
            manualReport = report;
            RenderReadings();
            AppMessage notice = report.Message;
            if (notice.IsEmpty)
            {
                if (!report.Available)
                    notice = new AppMessage(TextId.FanReadUnavailable);
                else if (!report.Manual)
                    notice = new AppMessage(TextId.ManualPrompt);
            }
            SetManualStatus(notice, report.Available ? Accent : ErrorColor);
        }

        private void SetManualStatus(AppMessage notice, Color color)
        {
            manualMessage = notice;
            manualStatus.ForeColor = color;
            RenderManualStatus();
        }

        private void RenderManualStatus()
        {
            manualStatus.Text = manualMessage.Format(language);
            manualStatus.Visible = !manualMessage.IsEmpty;
        }

        private void LoseManualSession(Exception error)
        {
            manualSession.Dispose();
            manualSession = null;
            manualReport = null;
            RenderReadings();
            SetManualStatus(AppMessage.FromException(error), ErrorColor);
        }
    }
}
