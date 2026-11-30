using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VivobookFan
{
    internal sealed partial class FanWindow
    {
        private static readonly (TextId Name, int Percent)[] Presets =
        {
            (TextId.PresetQuiet, 35),
            (TextId.PresetEveryday, 55),
            (TextId.PresetPerformance, 80),
            (TextId.PresetMaximum, 100)
        };

        private readonly Dictionary<(int Left, int Right), Icon> trayFrames = new();
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private ToolStripMenuItem trayOpen;
        private ToolStripMenuItem trayLeft;
        private ToolStripMenuItem trayRight;
        private ToolStripMenuItem trayConnect;
        private ToolStripMenuItem trayPresets;
        private ToolStripMenuItem trayAuto;
        private ToolStripMenuItem trayAnimations;
        private ToolStripMenuItem trayExit;
        private Timer trayTimer;
        private readonly Stopwatch trayClock = Stopwatch.StartNew();
        private int trayLeftRpm = -1;
        private int trayRightRpm = -1;

        private void InitializeTray()
        {
            trayMenu = new ContextMenuStrip();
            trayOpen = new ToolStripMenuItem();
            trayOpen.Click += delegate { ShowPanel(); };
            trayLeft = new ToolStripMenuItem { Enabled = false };
            trayRight = new ToolStripMenuItem { Enabled = false };
            trayConnect = new ToolStripMenuItem();
            trayConnect.Click += async delegate { await ConnectManual(true); };
            trayPresets = new ToolStripMenuItem { Enabled = false };
            foreach (var preset in Presets)
            {
                var item = new ToolStripMenuItem();
                item.Click += async delegate
                {
                    firstPercent.Value = secondPercent.Value = preset.Percent;
                    await ChangeFanSpeed(FanCommand.SetManual, preset.Percent, preset.Percent);
                };
                trayPresets.DropDownItems.Add(item);
            }
            trayAuto = new ToolStripMenuItem { Enabled = false };
            trayAuto.Click += async delegate { await ChangeFanSpeed(FanCommand.Auto); };
            trayAnimations = new ToolStripMenuItem { CheckOnClick = true, Checked = AppSettings.LoadAnimations() };
            trayAnimations.CheckedChanged += delegate
            {
                AppSettings.SaveAnimations(trayAnimations.Checked);
                airflowView.SetAnimations(trayAnimations.Checked);
                UpdateTrayIcon();
            };
            trayExit = new ToolStripMenuItem();
            trayExit.Click += delegate { Close(); };
            trayMenu.Items.AddRange(new ToolStripItem[]
            {
                trayOpen, trayLeft, trayRight, new ToolStripSeparator(), trayConnect, trayPresets,
                trayAuto, trayAnimations, new ToolStripSeparator(), trayExit
            });

            trayIcon = new NotifyIcon { Text = "Vivobook Fan", ContextMenuStrip = trayMenu };
            trayIcon.MouseClick += (_, args) =>
            {
                if (args.Button == MouseButtons.Left)
                    trayMenu.Show(Cursor.Position, ToolStripDropDownDirection.AboveLeft);
            };
            trayTimer = new Timer { Interval = 160 };
            trayTimer.Tick += delegate { UpdateTrayIcon(); };
            airflowView.SetAnimations(trayAnimations.Checked);
            Resize += delegate
            {
                if (trayIcon.Visible && WindowState == FormWindowState.Minimized)
                    Hide();
            };
        }

        internal void ShowTrayIcon()
        {
            trayIcon.Visible = true;
            UpdateTrayIcon();
        }

        private void ShowPanel()
        {
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Show();
            FitHeightToScreen();
            Activate();
        }

        private void RenderTrayText()
        {
            trayMenu.RightToLeft = RightToLeft;
            trayOpen.Text = Txt(TextId.OpenPanel);
            trayConnect.Text = Txt(TextId.Connect);
            trayPresets.Text = Txt(TextId.SpeedPresets);
            trayAuto.Text = Txt(TextId.Automatic);
            trayAnimations.Text = Txt(TextId.Animations);
            trayExit.Text = Txt(TextId.ExitApp);
            for (int index = 0; index < Presets.Length; index++)
            {
                var preset = Presets[index];
                trayPresets.DropDownItems[index].Text = Txt(preset.Name) + " · " +
                    (preset.Percent / 100.0).ToString("P0", language.Culture);
            }
        }

        private void UpdateTrayActions(bool canConnect, bool ready, bool manualActive, bool idle)
        {
            trayConnect.Visible = canConnect;
            trayConnect.Enabled = idle;
            trayPresets.Enabled = ready && idle;
            trayAuto.Enabled = manualActive && idle;
            for (int index = 0; index < Presets.Length; index++)
            {
                int percent = Presets[index].Percent;
                ((ToolStripMenuItem)trayPresets.DropDownItems[index]).Checked =
                    manualActive && manualReport.FirstPercent == percent && manualReport.SecondPercent == percent;
            }
        }

        private void UpdateTraySpeeds(int leftRpm, int rightRpm)
        {
            trayLeftRpm = leftRpm;
            trayRightRpm = rightRpm;
            trayLeft.Text = TrayFanStatus(TextId.Fan1, leftRpm);
            trayRight.Text = TrayFanStatus(TextId.Fan2, rightRpm);
            UpdateTrayIcon();
        }

        private string TrayFanStatus(TextId fan, int rpm)
        {
            string reading = rpm < 0 ? Txt(TextId.NoReading) : FormatRpm(rpm) + " " + Txt(TextId.Rpm);
            return Txt(fan) + " · " + reading;
        }

        private void UpdateTrayIcon()
        {
            if (!trayIcon.Visible)
                return;
            bool animate = trayAnimations.Checked && (trayLeftRpm > 0 || trayRightRpm > 0);
            trayTimer.Enabled = animate;
            double seconds = trayClock.Elapsed.TotalSeconds;
            int Frame(int rpm) => rpm < 0 ? -1 : !animate || rpm == 0
                ? 0 : (int)(seconds * (2.5 + Math.Min(rpm, 8400) / 1500.0)) % 6;
            var state = (Frame(trayLeftRpm), Frame(trayRightRpm));
            if (!trayFrames.TryGetValue(state, out Icon icon))
            {
                icon = CreateTrayIcon(state.Item1, state.Item2);
                trayFrames.Add(state, icon);
            }
            if (trayIcon.Icon != icon)
                trayIcon.Icon = icon;
        }

        private static Icon CreateTrayIcon(int leftFrame, int rightFrame)
        {
            using var pixels = new Bitmap(32, 32);
            using (var graphics = Graphics.FromImage(pixels))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                DrawTrayFan(graphics, 8, Accent, leftFrame);
                DrawTrayFan(graphics, 24, RightFanColor, rightFrame);
            }
            IntPtr handle = pixels.GetHicon();
            try
            {
                using Icon borrowed = Icon.FromHandle(handle);
                return (Icon)borrowed.Clone();
            }
            finally { DestroyIcon(handle); }
        }

        private static void DrawTrayFan(Graphics graphics, float x, Color accent, int frame)
        {
            Color color = frame < 0 ? Color.FromArgb(137, 156, 181) : accent;
            var state = graphics.Save();
            graphics.TranslateTransform(x, 16);
            using var background = new SolidBrush(Background);
            using var ring = new Pen(color, 2);
            graphics.FillEllipse(background, -7, -7, 14, 14);
            graphics.DrawEllipse(ring, -7, -7, 14, 14);
            graphics.RotateTransform(Math.Max(0, frame) * 20);
            using var blade = new SolidBrush(color);
            for (int index = 0; index < 3; index++)
            {
                graphics.FillEllipse(blade, -1, -5, 3.8f, 5);
                graphics.RotateTransform(120);
            }
            graphics.Restore(state);
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool DestroyIcon(IntPtr icon);

        private void DisposeTray()
        {
            trayTimer.Dispose();
            trayIcon.Visible = false;
            trayIcon.Dispose();
            trayMenu.Dispose();
            foreach (Icon frame in trayFrames.Values)
                frame.Dispose();
        }
    }
}
