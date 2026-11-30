using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VivobookFan
{
    internal sealed partial class FanWindow
    {
        private static readonly Color Background = Color.FromArgb(13, 19, 31);
        private static readonly Color Surface = Color.FromArgb(22, 32, 47);
        private static readonly Color TextColor = Color.FromArgb(240, 246, 249);
        private static readonly Color Muted = Color.FromArgb(171, 188, 199);
        private static readonly Color Accent = Color.FromArgb(121, 231, 202);
        private static readonly Color RightFanColor = Color.FromArgb(137, 181, 255);
        private static readonly Color ErrorColor = Color.FromArgb(255, 189, 155);
        private static readonly Color CpuTemperatureColor = Color.FromArgb(255, 188, 134);
        private static readonly Color GpuTemperatureColor = Color.FromArgb(163, 175, 255);
        private static readonly Color NpuTemperatureColor = Color.FromArgb(150, 222, 162);
        private const int PreferredClientHeight = 550;
        private const int MinimumFullDashboardHeight = 540;
        private const int MinimumWindowHeight = 400;
        private Rectangle fittedWorkArea;
        private int fittedDpi;
        private int fittedWindowHeight;
        private bool? compactDashboard;

        internal FanWindow(Hardware hardware)
        {
            this.hardware = hardware;
            language = AppSettings.LoadLanguage();
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Vivobook Fan";
            using (var iconImage = typeof(FanWindow).Assembly.GetManifestResourceStream("VivobookFan.Icon"))
                if (iconImage != null)
                    Icon = new Icon(iconImage);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, PreferredClientHeight);
            MinimumSize = new Size(560, MinimumWindowHeight);
            BackColor = Background;
            ForeColor = TextColor;
            Font = new Font("Segoe UI", 10);

            var viewport = new Panel { Dock = DockStyle.Fill };
            var centered = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty
            };
            centered.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            var contentWidth = new ColumnStyle(SizeType.Absolute, 700);
            centered.ColumnStyles.Add(contentWidth);
            centered.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            centered.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var body = CreateStack(Padding.Empty, new Padding(0, 9, 0, 6));
            body.AutoSize = false;
            centered.Controls.Add(body, 1, 0);
            viewport.Controls.Add(centered);
            Controls.Add(viewport);

            var header = CreateHeader();
            header.Margin = new Padding(0, 0, 0, 8);
            var heading = CreateStack(Padding.Empty, Padding.Empty);
            AddRow(heading, Localize(CreateLabel("", 20, FontStyle.Bold, TextColor), TextId.Title));
            modelLabel = CreateLabel("", 9, FontStyle.Regular, Muted);
            modelLabel.Margin = new Padding(0, 2, 0, 0);
            AddRow(heading, modelLabel);
            header.Controls.Add(heading, 0, 0);

            var languageField = CreateStack(new Padding(12, 0, 0, 0), Padding.Empty);
            var languageLabel = Localize(CreateLabel("", 9, FontStyle.Bold, Muted), TextId.Language);
            languageLabel.Margin = new Padding(0, 0, 0, 2);
            AddRow(languageField, languageLabel);
            languagePicker = new FanButton("")
            {
                MinimumSize = new Size(126, 28),
                Margin = Padding.Empty,
                RightToLeft = RightToLeft.No,
                AccessibleRole = AccessibleRole.ButtonDropDown
            };
            languageMenu = new ContextMenuStrip();
            foreach (AppLanguage option in Localization.Languages)
            {
                var item = new ToolStripMenuItem(option.Name) { Tag = option };
                item.Click += delegate
                {
                    ApplyLanguage(option);
                    AppSettings.SaveLanguage(option);
                };
                languageMenu.Items.Add(item);
            }
            languagePicker.Click += delegate
            {
                languageMenu.Show(languagePicker, new Point(0, languagePicker.Height));
            };
            AddRow(languageField, languagePicker);
            header.Controls.Add(languageField, 1, 0);
            AddRow(body, header);

            int activePage = 0;
            TextId[] tabLabels = { TextId.DashboardOverview, TextId.DashboardProfiles, TextId.DashboardControls };
            var tabs = CreateGrid(tabLabels.Length, new Padding(0, 0, 0, 6));
            var tabButtons = new FanButton[tabLabels.Length];
            for (int i = 0; i < tabButtons.Length; i++)
                tabButtons[i] = Localize(AddButton(tabs, i, ""), tabLabels[i]);
            AddRow(body, tabs);

            var dashboard = CreateStack(Padding.Empty, Padding.Empty);
            dashboard.AutoSize = false;
            AddRow(body, dashboard);
            body.RowStyles[2].SizeType = SizeType.Percent;
            body.RowStyles[2].Height = 100;

            var overview = CreateGrid(2, new Padding(0, 0, 0, 7));
            overview.AutoSize = false;
            overview.RowStyles[0].SizeType = SizeType.Percent;
            overview.RowStyles[0].Height = 100;
            overview.ColumnStyles[0].Width = 53;
            overview.ColumnStyles[1].Width = 47;
            airflowView = new FanAirflowView(Accent, RightFanColor)
            {
                Margin = new Padding(0, 0, 8, 0),
                Dock = DockStyle.Fill,
                RightToLeft = RightToLeft.No
            };
            overview.Controls.Add(airflowView, 0, 0);
            var sensors = CreateStack(Padding.Empty, Padding.Empty);
            sensors.AutoSize = false;
            var fanReadouts = CreateGrid(2, new Padding(0, 0, 0, 6));
            rpmValue = AddFanSensor(fanReadouts, 0, TextId.Fan1, TextId.Rpm, Accent, out _);
            secondRpmValue = AddFanSensor(fanReadouts, 1, TextId.Fan2, TextId.None, RightFanColor, out secondRpmNote);
            AddRow(sensors, fanReadouts);
            temperatureValue = AddTemperatureSensor(sensors, out cpuTemperatureValue, out gpuTemperatureValue,
                out npuTemperatureValue, out ramTemperatureValue);
            sensors.RowStyles[1].SizeType = SizeType.Percent;
            sensors.RowStyles[1].Height = 100;
            overview.Controls.Add(sensors, 1, 0);
            AddRow(dashboard, overview);

            var profileSection = CreateSection();
            profileSection.Margin = new Padding(0, 0, 7, 0);
            var profileTitle = Localize(CreateLabel("", 12, FontStyle.Bold, TextColor), TextId.CoolingProfile);
            profileTitle.Margin = new Padding(0, 0, 0, 5);
            AddRow(profileSection, profileTitle);

            var profiles = CreateGrid(2, Padding.Empty);
            profiles.RowCount = 2;
            profiles.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int i = 0; i < profileButtons.Length; i++)
            {
                CoolingProfile profile = (CoolingProfile)i;
                var button = Localize(AddButton(profiles, i % 2, "", row: i / 2), ProfileText(profile));
                button.MinimumSize = new Size(0, 36);
                button.Enabled = false;
                button.Click += async delegate { await ChangeProfile(profile); };
                profileButtons[i] = button;
            }
            AddRow(profileSection, profiles);

            commandStatus = CreateLabel("", 9, FontStyle.Regular, Muted);
            commandStatus.Margin = new Padding(0, 5, 0, 0);
            AddRow(profileSection, commandStatus);

            var manualSection = CreateSection();
            var manualHeader = CreateHeader();
            var manualTitle = Localize(CreateLabel("", 12, FontStyle.Bold, TextColor), TextId.ManualTitle);
            manualTitle.TextAlign = ContentAlignment.MiddleLeft;
            manualHeader.Controls.Add(manualTitle, 0, 0);
            connectButton = Localize(new FanButton("") { Enabled = false, Margin = new Padding(8, 0, 0, 0) },
                TextId.Connect);
            connectButton.Click += async delegate { await ConnectManual(true); };
            manualHeader.Controls.Add(connectButton, 1, 0);
            AddRow(manualSection, manualHeader);

            manualStatus = CreateLabel("", 9, FontStyle.Regular, Muted);
            manualStatus.Margin = new Padding(0, 3, 0, 0);
            AddRow(manualSection, manualStatus);

            var manualStack = CreateStack(new Padding(0, 5, 0, 0), Padding.Empty);
            var inputs = CreateGrid(2, Padding.Empty);
            firstPercent = AddPercentInput(inputs, 0, Accent, FanSession.MinimumLeftPercent, out firstPercentLabel);
            secondPercent = AddPercentInput(inputs, 1, RightFanColor, FanSession.MinimumRightPercent, out secondPercentLabel);
            AddRow(manualStack, inputs);

            var actions = CreateGrid(3, new Padding(0, 5, 0, 0));
            applyManualButton = Localize(AddButton(actions, 0, "", primary: true), TextId.Apply);
            applyManualButton.Click += async delegate
            {
                await ChangeFanSpeed(FanCommand.SetManual, (int)firstPercent.Value, (int)secondPercent.Value);
            };
            fullSpeedButton = Localize(AddButton(actions, 1, ""), TextId.BothMax);
            fullSpeedButton.Click += async delegate
            {
                firstPercent.Value = secondPercent.Value = 100;
                await ChangeFanSpeed(FanCommand.SetManual, 100, 100);
            };
            automaticButton = Localize(AddButton(actions, 2, ""), TextId.Automatic);
            automaticButton.Click += async delegate { await ChangeFanSpeed(FanCommand.Auto); };
            AddRow(manualStack, actions);
            manualControls = manualStack;
            AddRow(manualSection, manualControls);
            manualControls.Visible = false;

            var settings = CreateGrid(2, new Padding(0, 0, 0, 5));
            settings.ColumnStyles[0].Width = 34;
            settings.ColumnStyles[1].Width = 66;
            settings.Controls.Add(profileSection, 0, 0);
            settings.Controls.Add(manualSection, 1, 0);
            AddRow(dashboard, settings);

            status = CreateLabel("", 8, FontStyle.Regular, Muted);
            status.Margin = new Padding(3, 0, 3, 0);
            AddRow(body, status);

            for (int i = 0; i < tabButtons.Length; i++)
            {
                int page = i;
                tabButtons[i].Click += delegate
                {
                    activePage = page;
                    ArrangeDashboard();
                };
            }

            void FitToWindow()
            {
                int available = viewport.ClientSize.Width - (int)Math.Round(22 * DeviceDpi / 96.0);
                float width = Math.Clamp(available, 1, (int)Math.Round(980 * DeviceDpi / 96.0));
                if (contentWidth.Width != width)
                    contentWidth.Width = width;
                bool small = width * 96 / DeviceDpi < 720 ||
                    viewport.ClientSize.Height * 96 / DeviceDpi < MinimumFullDashboardHeight;
                if (compactDashboard != small)
                {
                    compactDashboard = small;
                    UpdateModelLabel();
                    ArrangeDashboard();
                }
            }

            void ArrangeDashboard()
            {
                bool small = compactDashboard == true;
                body.SuspendLayout();
                dashboard.SuspendLayout();
                tabs.Visible = small;
                int gap = (int)Math.Round(7 * DeviceDpi / 96.0);
                overview.Margin = small ? Padding.Empty : new Padding(0, 0, 0, gap);
                settings.Margin = small ? Padding.Empty : new Padding(0, 0, 0, (int)Math.Round(5 * DeviceDpi / 96.0));
                profileSection.Visible = !small || activePage == 1;
                manualSection.Visible = !small || activePage == 2;
                settings.ColumnStyles[0].Width = small ? (activePage == 1 ? 100 : 0) : 34;
                settings.ColumnStyles[1].Width = small ? (activePage == 2 ? 100 : 0) : 66;
                for (int i = 0; i < tabButtons.Length; i++)
                    tabButtons[i].SetSelected(i == activePage);
                Control[] sections = { overview, settings };
                for (int i = 0; i < sections.Length; i++)
                {
                    bool show = !small || i == Math.Min(activePage, 1);
                    sections[i].Visible = show;
                    var row = dashboard.RowStyles[i];
                    row.SizeType = !show ? SizeType.Absolute
                        : !small && i == 1 ? SizeType.AutoSize : SizeType.Percent;
                    row.Height = row.SizeType == SizeType.Percent ? 100 : 0;
                }
                dashboard.ResumeLayout(true);
                body.ResumeLayout(true);
            }

            viewport.ClientSizeChanged += delegate { FitToWindow(); };
            DpiChanged += delegate
            {
                FitToWindow();
                if (fittedDpi != 0)
                    BeginInvoke((Action)(() => FitHeightToScreen()));
            };
            LocationChanged += delegate
            {
                if (fittedDpi != 0)
                    FitHeightToScreen();
            };
            Resize += delegate
            {
                if (fittedDpi != 0)
                    FitHeightToScreen();
            };
            InitializeTray();
            ApplyLanguage(language);
            ResumeLayout(true);
            FitToWindow();

            refreshTimer = new Timer { Interval = 3000 };
            refreshTimer.Tick += async delegate { await RefreshReading(); };
            Shown += async delegate
            {
                FitHeightToScreen();
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                FitToWindow();
                refreshTimer.Start();
                await Task.WhenAll(RefreshReading(), ConnectManual(false));
            };
            FormClosed += delegate
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                refreshTimer.Dispose();
                manualSession?.Dispose();
                languageMenu.Dispose();
                DisposeTray();
            };
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs args)
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            try { BeginInvoke((Action)(() => FitHeightToScreen())); }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
        }

        private void FitHeightToScreen()
        {
            if (IsDisposed || !IsHandleCreated || WindowState != FormWindowState.Normal)
                return;

            Rectangle workArea = Screen.FromHandle(Handle).WorkingArea;
            int dpi = DeviceDpi;
            if (workArea.Height <= 0 || workArea == fittedWorkArea && dpi == fittedDpi)
                return;

            bool firstFit = fittedDpi == 0;
            int previousFitAtCurrentDpi = firstFit ? 0 : (int)Math.Round(fittedWindowHeight * (double)dpi / fittedDpi);
            bool followScreen = firstFit || Math.Abs(Height - previousFitAtCurrentDpi) <= 2;
            fittedDpi = dpi;
            fittedWorkArea = workArea;

            int padding = Math.Min((int)Math.Round(10 * dpi / 96.0), (workArea.Height - 1) / 2);
            int available = workArea.Height - padding * 2;
            int minimum = Math.Min(available, (int)Math.Round(MinimumWindowHeight * dpi / 96.0));
            MinimumSize = new Size(MinimumSize.Width, minimum);
            int frameHeight = Height - ClientSize.Height;
            int preferred = (int)Math.Round(PreferredClientHeight * dpi / 96.0) + frameHeight;
            int target = Math.Clamp(followScreen ? preferred : Height, minimum, available);
            // Keep a manually chosen height when there is room for it on the new display.
            fittedWindowHeight = followScreen || target < Height ? target : 0;
            int top = firstFit && StartPosition == FormStartPosition.CenterScreen
                ? workArea.Top + (workArea.Height - target) / 2
                : Math.Clamp(Top, workArea.Top + padding, workArea.Bottom - padding - target);
            SetBounds(Left, top, Width, target, BoundsSpecified.Y | BoundsSpecified.Height);
        }

        [DllImport("dwmapi.dll", ExactSpelling = true)]
        private static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, ref int value, uint size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            const uint useImmersiveDarkMode = 20;
            int dark = 1;
            DwmSetWindowAttribute(Handle, useImmersiveDarkMode, ref dark, sizeof(int));
        }

        private static TableLayoutPanel CreateStack(Padding margin, Padding padding)
        {
            var panel = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Dock = DockStyle.Fill,
                Margin = margin,
                Padding = padding
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        private static TableLayoutPanel CreateSection()
        {
            var panel = CreateStack(Padding.Empty, new Padding(10, 7, 10, 7));
            panel.BackColor = Surface;
            return panel;
        }

        private static TableLayoutPanel CreateHeader()
        {
            var header = CreateGrid(2, Padding.Empty);
            header.ColumnStyles[0].Width = 100;
            header.ColumnStyles[1].SizeType = SizeType.AutoSize;
            return header;
        }

        private static TableLayoutPanel CreateGrid(int columns, Padding margin)
        {
            var grid = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = columns,
                RowCount = 1,
                Dock = DockStyle.Fill,
                Margin = margin
            };
            for (int index = 0; index < columns; index++)
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return grid;
        }

        private static void AddRow(TableLayoutPanel stack, Control item)
        {
            int row = stack.RowCount++;
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(item, 0, row);
        }

        private static Label CreateLabel(string text, float points, FontStyle weight, Color color)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                ForeColor = color,
                Font = new Font("Segoe UI", points, weight)
            };
        }

        private Label AddFanSensor(TableLayoutPanel grid, int column, TextId title, TextId detail, Color valueColor, out Label note)
        {
            var card = CreateStack(column == 0 ? new Padding(0, 0, 6, 0) : Padding.Empty, new Padding(8, 5, 8, 5));
            card.BackColor = Surface;
            AddRow(card, Localize(CreateLabel("", 9, FontStyle.Bold, TextColor), title));
            var reading = CreateLabel("—", 16, FontStyle.Bold, valueColor);
            note = CreateLabel("", 9, FontStyle.Regular, Muted);
            if (detail != TextId.None)
                Localize(note, detail);
            var metric = CreateGrid(2, Padding.Empty);
            metric.ColumnStyles[0].SizeType = SizeType.AutoSize;
            metric.ColumnStyles[1].Width = 100;
            reading.RightToLeft = RightToLeft.No;
            note.TextAlign = ContentAlignment.MiddleLeft;
            note.Margin = new Padding(4, 0, 0, 0);
            metric.Controls.Add(reading, 0, 0);
            metric.Controls.Add(note, 1, 0);
            AddRow(card, metric);
            grid.Controls.Add(card, column, 0);
            return reading;
        }

        private Label AddTemperatureSensor(TableLayoutPanel stack, out Label cpu, out Label gpu, out Label npu, out Label ram)
        {
            var card = CreateStack(Padding.Empty, new Padding(9, 5, 9, 5));
            card.BackColor = Surface;
            AddRow(card, Localize(CreateLabel("", 10, FontStyle.Bold, TextColor), TextId.Temperature));
            var metrics = CreateGrid(2, new Padding(0, 2, 0, 2));
            metrics.RowCount = 2;
            metrics.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            cpu = AddTemperatureMetric(metrics, "CPU", CpuTemperatureColor, 0, 0);
            gpu = AddTemperatureMetric(metrics, "GPU", GpuTemperatureColor, 1, 0);
            npu = AddTemperatureMetric(metrics, "NPU", NpuTemperatureColor, 0, 1);
            ram = AddTemperatureMetric(metrics, "RAM", Muted, 1, 1);
            AddRow(card, metrics);
            var peak = CreateLabel("", 9, FontStyle.Regular, Muted);
            AddRow(card, peak);
            AddRow(stack, card);
            return peak;
        }

        private static Label AddTemperatureMetric(TableLayoutPanel metrics, string name, Color color, int column, int row)
        {
            var metric = CreateGrid(2, new Padding(0, row == 0 ? 0 : 3, 3, 0));
            metric.ColumnStyles[0].SizeType = SizeType.AutoSize;
            metric.ColumnStyles[1].Width = 100;
            var caption = CreateLabel(name, 9, FontStyle.Bold, Muted);
            caption.TextAlign = ContentAlignment.MiddleLeft;
            caption.Margin = new Padding(0, 0, 6, 0);
            var value = CreateLabel("—", 15, FontStyle.Bold, color);
            value.RightToLeft = RightToLeft.No;
            metric.Controls.Add(caption, 0, 0);
            metric.Controls.Add(value, 1, 0);
            metrics.Controls.Add(metric, column, row);
            return value;
        }

        private static NumericUpDown AddPercentInput(TableLayoutPanel grid, int column, Color accent, int minimum, out Label label)
        {
            var field = CreateStack(column == 0 ? new Padding(0, 0, 10, 0) : Padding.Empty, Padding.Empty);
            label = CreateLabel("", 9, FontStyle.Bold, accent);
            label.Margin = new Padding(0, 0, 0, 2);
            AddRow(field, label);

            var controls = CreateHeader();
            var slider = new FanSlider(accent)
            {
                AutoSize = false,
                Height = 26,
                Dock = DockStyle.Fill,
                BackColor = Surface,
                TickStyle = TickStyle.None,
                Minimum = minimum,
                Maximum = FanSession.MaximumPercent,
                Value = 100,
                SmallChange = 1,
                LargeChange = 5,
                Margin = new Padding(0, 0, 6, 0)
            };
            var input = new NumericUpDown
            {
                BackColor = Background,
                ForeColor = TextColor,
                BorderStyle = BorderStyle.FixedSingle,
                Anchor = AnchorStyles.Right,
                Width = 59,
                Margin = Padding.Empty,
                TextAlign = HorizontalAlignment.Center,
                Font = new Font("Segoe UI", 10),
                Minimum = minimum,
                Maximum = FanSession.MaximumPercent,
                Value = 100
            };
            slider.ValueChanged += delegate { input.Value = slider.Value; };
            input.ValueChanged += delegate { slider.Value = (int)input.Value; };
            input.EnabledChanged += delegate { slider.Enabled = input.Enabled; };
            Label fieldLabel = label;
            fieldLabel.TextChanged += delegate { slider.AccessibleName = fieldLabel.Text; };
            controls.Controls.Add(slider, 0, 0);
            controls.Controls.Add(input, 1, 0);
            AddRow(field, controls);
            grid.Controls.Add(field, column, 0);
            return input;
        }

        private static FanButton AddButton(TableLayoutPanel grid, int index, string text, bool primary = false, int row = 0)
        {
            var button = new FanButton(text, primary)
            {
                Margin = new Padding(0, row == 0 ? 0 : 4, index == grid.ColumnCount - 1 ? 0 : 5, 0)
            };
            grid.Controls.Add(button, index, row);
            return button;
        }

        private sealed class FanSlider : TrackBar
        {
            private readonly Color accent;

            internal FanSlider(Color accent)
            {
                this.accent = accent;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                ValueChanged += delegate { Invalidate(); };
                GotFocus += delegate { Invalidate(); };
                LostFocus += delegate { Invalidate(); };
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float dpi = DeviceDpi / 96f;
                float start = 9 * dpi;
                float end = Width - start;
                float middle = Height / 2f;
                if (end <= start)
                    return;
                bool rtl = RightToLeft == RightToLeft.Yes && RightToLeftLayout;
                float left = rtl ? end : start;
                float fraction = (Value - Minimum) / (float)(Maximum - Minimum);
                float thumb = left + (rtl ? -1 : 1) * (end - start) * fraction;
                using var track = new Pen(Color.FromArgb(63, 79, 99), 4 * dpi)
                    { StartCap = LineCap.Round, EndCap = LineCap.Round };
                using var fill = new Pen(Enabled ? accent : Muted, 4 * dpi)
                    { StartCap = LineCap.Round, EndCap = LineCap.Round };
                e.Graphics.DrawLine(track, start, middle, end, middle);
                if (Value > Minimum)
                    e.Graphics.DrawLine(fill, left, middle, thumb, middle);
                using var knob = new SolidBrush(fill.Color);
                float radius = (Focused ? 6 : 5) * dpi;
                e.Graphics.FillEllipse(knob, thumb - radius, middle - radius, radius * 2, radius * 2);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -1, -1), accent, BackColor);
            }
        }

        private sealed class FanButton : Button
        {
            private bool selected;
            private bool hovered;
            private readonly bool primary;

            internal FanButton(string text, bool primary = false)
            {
                this.primary = primary;
                Text = text;
                Dock = DockStyle.Fill;
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                MinimumSize = new Size(0, 31);
                Padding = new Padding(9, 5, 9, 5);
                Font = new Font("Segoe UI", 10, FontStyle.Bold);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                UseVisualStyleBackColor = false;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            internal void SetSelected(bool value)
            {
                if (selected == value)
                    return;
                selected = value;
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                hovered = true;
                Invalidate();
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                hovered = false;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Color fill = Color.FromArgb(42, 57, 71);
                Color border = Color.FromArgb(75, 96, 109);
                Color foreground = TextColor;
                if (!Enabled)
                {
                    fill = Color.FromArgb(35, 46, 57);
                    border = Color.FromArgb(58, 77, 89);
                    foreground = Muted;
                }
                else if (primary)
                {
                    fill = hovered ? Color.FromArgb(165, 249, 228) : Accent;
                    border = fill;
                    foreground = Background;
                }
                else if (selected)
                {
                    fill = Color.FromArgb(41, 75, 68);
                    border = Accent;
                    foreground = Accent;
                }
                else if (hovered)
                {
                    fill = Color.FromArgb(55, 73, 86);
                    border = Muted;
                }

                e.Graphics.Clear(Parent.BackColor);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int diameter = Math.Max(2, (int)Math.Round(14 * DeviceDpi / 96.0));
                float right = Width - diameter - 1;
                float bottom = Height - diameter - 1;
                if (right < 0 || bottom < 0)
                    return;
                using (var path = new GraphicsPath())
                {
                    path.AddArc(0, 0, diameter, diameter, 180, 90);
                    path.AddArc(right, 0, diameter, diameter, 270, 90);
                    path.AddArc(right, bottom, diameter, diameter, 0, 90);
                    path.AddArc(0, bottom, diameter, diameter, 90, 90);
                    path.CloseFigure();
                    using var brush = new SolidBrush(fill);
                    e.Graphics.FillPath(brush, path);
                    using var pen = new Pen(border);
                    e.Graphics.DrawPath(pen, path);
                }
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                if (RightToLeft == RightToLeft.Yes)
                    flags |= TextFormatFlags.RightToLeft;
                var textBounds = Rectangle.Inflate(ClientRectangle, -6, 0);
                flags |= TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, flags).Width > textBounds.Width
                    ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine;
                TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, foreground, flags);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), foreground, fill);
            }
        }
    }
}
